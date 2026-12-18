using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Removexa.Core;

namespace Removexa.App.ViewModels;

public sealed record HistoryItem(string Name, string Status, Tone Tone, string? Error);

public sealed class HistoryRow(HistoryViewModel owner, Session session, bool expanded, bool canResume)
{
    public string Title { get; } = string.Join(", ", session.Items.Select(item => item.App.Name));
    public string Date { get; } = Ui.LocalTime(session.StartedAt);
    public Badge Phase { get; } = new(session.Phase.Label(), session.Phase switch
    {
        Core.Phase.Completed => Tone.Accent,
        Core.Phase.Failed => Tone.Danger,
        _ => Tone.Warning,
    });

    public string Summary { get; } =
        $"{session.RemovedCount.Text()} of {session.Items.Count.Text()} removed · "
        + $"{session.LeftoverCounts().Removed.Text()} leftovers removed, {session.LeftoverCounts().Kept.Text()} kept";

    public bool Expanded { get; } = expanded;
    public IconKind Chevron => Expanded ? IconKind.ChevronDown : IconKind.ChevronRight;
    public bool CanResume { get; } = canResume && session.Phase.IsResumable();

    public IReadOnlyList<Fact> Facts { get; } = expanded ? HistoryViewModel.Facts(session) : [];

    public IReadOnlyList<HistoryItem> Items { get; } = expanded
        ? session.Items.ConvertAll(item => new HistoryItem(
            item.App.Name,
            item.Status.Label() + (item.ExitCode is { } code ? $", exit code {code.Text()}" : string.Empty),
            Ui.StatusTone(item.Status),
            item.Error))
        : [];

    /// <summary>Leftovers that could not be moved to quarantine, with the reason.</summary>
    public IReadOnlyList<string> Failures { get; } = expanded
        ? session.Cleanup.Where(outcome => !outcome.Succeeded)
            .Select(outcome => $"{session.Leftovers().FirstOrDefault(leftover => leftover.Id == outcome.Leftover)?.Location}: {outcome.Error}")
            .ToList()
        : [];

    public string? Error { get; } = expanded ? session.Error : null;

    public IRelayCommand Toggle { get; } = new RelayCommand(() => owner.Toggle(session.Id));
    public IAsyncRelayCommand Resume { get; } = new AsyncRelayCommand(() => owner.ResumeAsync(session));
}

public sealed partial class HistoryViewModel(MainViewModel main) : ObservableObject
{
    private string? _expanded;

    public IReadOnlyList<Session> Sessions { get; private set; } = [];

    public IReadOnlyList<HistoryRow> Rows { get; private set; } = [];

    public bool IsEmpty => Sessions.Count == 0;

    public bool CanClear => Sessions.Any(session => session.Phase.IsFinal());

    public Session? Resumable() => Sessions.FirstOrDefault(session => session.Phase.IsResumable());

    public async Task RefreshAsync()
    {
        var storage = main.Services.Storage;
        Sessions = await Task.Run(() => storage.Sessions(200)).ConfigureAwait(true);
        Rebuild();
    }

    private void Rebuild()
    {
        var idle = !main.Operation.Running;
        Rows = Sessions.Select(session => new HistoryRow(this, session, session.Id == _expanded, idle)).ToList();
        OnPropertyChanged(string.Empty);
    }

    internal void Toggle(string id)
    {
        _expanded = _expanded == id ? null : id;
        Rebuild();
    }

    internal Task ResumeAsync(Session session)
    {
        main.Go(AppPage.Operation);
        return main.Operation.ResumeAsync(session);
    }

    internal static List<Fact> Facts(Session session)
    {
        var recovery = session.Recovery is { } point
            ? $"{point.Reference.Kind.Label()} {point.Reference.Id}{(point.Reused ? ", an existing point that you approved" : string.Empty)}"
            : "None was created";
        var facts = new List<Fact>
        {
            new("Recovery", recovery),
            new("Freed now", $"{(session.FreedBytes is { } freed ? Ui.SignedSize(freed) : "Unknown")} (measured on the system volume)"),
            new("Freed later", $"{Util.FormatSize(session.QuarantinedBytes)} (estimate, when quarantined items expire)"),
        };
        if (session.FinishedAt is { } finished)
        {
            facts.Add(new Fact("Duration", Ui.Elapsed(Math.Max(0, finished - session.StartedAt))));
        }
        return facts;
    }

    [RelayCommand]
    private void Clear() => main.OpenDialog(new ConfirmDialog(
        main,
        "Clear the history?",
        "Finished sessions are removed from the history. Quarantined items and recovery points stay.",
        "Clear history",
        () => main.Track(ClearAsync())));

    public async Task ClearAsync()
    {
        var storage = main.Services.Storage;
        try
        {
            await Task.Run(storage.DeleteFinishedSessions).ConfigureAwait(true);
        }
        catch (Microsoft.Data.Sqlite.SqliteException error)
        {
            main.ShowToast(Tone.Danger, error.Message);
        }
        await RefreshAsync().ConfigureAwait(true);
    }
}
