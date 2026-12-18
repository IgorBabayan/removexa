using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Removexa.Core;

namespace Removexa.App.ViewModels;

public sealed record PointRow(string Id, string Description, string Date, string? Reused);

public sealed class ProviderCard(RecoveryViewModel owner, ProviderStatus status, bool inUse, bool loading, bool busy,
    IReadOnlyList<RecoveryPoint>? points, string? error)
{
    public string Name { get; } = status.Kind.Label();
    public string Detail { get; } = status.Detail;

    public Badge State { get; } = (status.Ready, inUse) switch
    {
        (true, true) => new Badge("In use", Tone.Accent),
        (true, false) => new Badge("Ready", Tone.Text),
        (false, _) when status.Installed => new Badge("Needs setup", Tone.Warning),
        _ => new Badge("Not installed", Tone.Muted),
    };

    public IReadOnlyList<Fact> Facts { get; } =
    [
        .. status.Coverage.Count > 0 ? new[] { new Fact("Covers", string.Join(", ", status.Coverage)) } : [],
        new Fact("Free space", status.FreeSpace is { } free ? Util.FormatSize(free) : "Unknown"),
        new Fact("Rights", status.NeedsElevation ? "Administrator" : "Current user"),
    ];

    public IReadOnlyList<string> Limitations { get; } = status.Limitations;

    public IReadOnlyList<string> Steps { get; } = status.RestoreSteps.Select((step, i) => $"{(i + 1).Text()}. {step}").ToList();

    public bool HasSteps => Steps.Count > 0;
    public bool CanList { get; } = status.Ready && !busy;
    public string ListLabel { get; } = loading ? "Reading…" : "Show recovery points";
    public bool CanOpen { get; } = status.Kind is RecoveryKind.SystemRestore or RecoveryKind.Timeshift;

    public IReadOnlyList<PointRow>? Points { get; } = points?.Select(point => new PointRow(
        point.Reference.Id, point.Description, Ui.LocalTime(point.CreatedAt), point.Reused ? "Reused" : null)).ToList();

    public bool NoPoints => Points is { Count: 0 };
    public string? Error { get; } = error;

    public IAsyncRelayCommand List { get; } = new AsyncRelayCommand(() => owner.LoadPointsAsync(status.Kind));
    public IAsyncRelayCommand Copy { get; } = new AsyncRelayCommand(() => owner.CopyStepsAsync(status));
    public IRelayCommand Open { get; } = new RelayCommand(() => owner.OpenSystemRestore(status));
}

public sealed partial class RecoveryViewModel(MainViewModel main) : ObservableObject
{
    private readonly Dictionary<RecoveryKind, (IReadOnlyList<RecoveryPoint>? Points, string? Error)> _points = [];
    private RecoveryKind? _loading;

    public IReadOnlyList<ProviderStatus> Statuses { get; private set; } = [];

    public IReadOnlyList<ProviderCard> Cards { get; private set; } = [];

    public bool IsReady => Statuses.Any(status => status.Ready);

    public Notice? Blocked => Statuses.Count > 0 && !IsReady
        ? new Notice(IconKind.ShieldAlert,
            "Removals are blocked until one of these providers is set up. Removexa does not install or configure them for you",
            Tone.Warning)
        : null;

    public event Action? Changed;

    [RelayCommand]
    public async Task RefreshAsync()
    {
        var recovery = main.Services.Recovery;
        Statuses = await Task.Run(recovery.Statuses).ConfigureAwait(true);
        Rebuild();
    }

    public async Task LoadPointsAsync(RecoveryKind kind)
    {
        if (_loading is not null)
        {
            return;
        }
        _loading = kind;
        Rebuild();
        var recovery = main.Services.Recovery;
        try
        {
            _points[kind] = (await Task.Run(() => recovery.List(kind)).ConfigureAwait(true), null);
        }
        catch (RecoveryException error)
        {
            _points[kind] = (null, error.Message);
        }
        _loading = null;
        Rebuild();
    }

    internal Task CopyStepsAsync(ProviderStatus status)
    {
        main.ShowToast(Tone.Accent, "The steps were copied");
        return main.Services.Shell.Copy(string.Join('\n', status.RestoreSteps.Select((step, i) => $"{(i + 1).Text()}. {step}")));
    }

    /// <summary>The program of the system that performs a restore, if it has a window of its own.</summary>
    internal static string? RestoreProgram(RecoveryKind kind)
    {
        if (kind == RecoveryKind.SystemRestore && OperatingSystem.IsWindows())
        {
            var program = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "rstrui.exe");
            return File.Exists(program) ? program : null;
        }
        return kind == RecoveryKind.Timeshift ? Platform.SystemRunner.FindSystemProgram("timeshift-launcher") : null;
    }

    /// <summary>Restoring changes the whole system, so the user confirms before the tool opens.</summary>
    internal void OpenSystemRestore(ProviderStatus status) => main.OpenDialog(new ConfirmDialog(
        main,
        "Open system restore?",
        $"This opens {status.Kind.Label()}, which can take the whole system back to an earlier state. Everything installed "
        + "or changed since then is undone, not only this application. Personal files and separate partitions are usually "
        + "not part of it.",
        "Open",
        () =>
        {
            if (RestoreProgram(status.Kind) is not { } program)
            {
                main.ShowToast(Tone.Danger, "There is no program for this. Follow the written steps instead");
                return;
            }
            try
            {
                main.Services.Shell.Start(program);
            }
            catch (IOException error)
            {
                main.ShowToast(Tone.Danger, $"It could not be opened: {error.Message}");
            }
        }));

    private void Rebuild()
    {
        var chosen = main.Services.Recovery.Choose(Statuses)?.Kind;
        Cards = Statuses.Select(status =>
        {
            var (points, error) = _points.GetValueOrDefault(status.Kind);
            return new ProviderCard(this, status, status.Kind == chosen, _loading == status.Kind, _loading is not null, points, error);
        }).ToList();
        OnPropertyChanged(string.Empty);
        Changed?.Invoke();
    }

    /// <summary>The preferred provider changed in the settings.</summary>
    public void PreferenceChanged() => Rebuild();
}
