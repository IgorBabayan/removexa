using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Removexa.Core;
using Removexa.Scanner;
using Removexa.Storage;

namespace Removexa.App.ViewModels;

public enum UpdateStage
{
    Idle,
    Checking,
    Latest,
    Available,
    Downloading,
    Downloaded,
    Failed,
}

public sealed record DirectoryRow(string Path, IRelayCommand Remove);

public sealed record ProviderChoice(string Label, RecoveryKind? Kind, bool Active, IRelayCommand Choose);

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private Update? _update;
    private string? _downloaded;
    private string? _updateError;

    public SettingsViewModel(MainViewModel main)
    {
        _main = main;
        Current = main.Services.Storage.Settings();
        main.Recovery.Changed += () => OnPropertyChanged(string.Empty);
    }

    public Settings Current { get; private set; }

    public UpdateStage Stage { get; private set; }

    /// <summary>Raised after the settings changed and were applied.</summary>
    public event Action? Changed;

    public void Change(Func<Settings, Settings> change)
    {
        var changed = change(Current).Clamped();
        if (changed.SameAs(Current))
        {
            return;
        }
        Current = changed;
        Apply();
        try
        {
            _main.Services.Storage.SaveSettings(Current);
        }
        catch (Microsoft.Data.Sqlite.SqliteException error)
        {
            _main.ShowToast(Tone.Danger, error.Message);
        }
        OnPropertyChanged(string.Empty);
        Changed?.Invoke();
    }

    /// <summary>Hands the settings to the parts that work with them.</summary>
    public void Apply()
    {
        var services = _main.Services;
        services.ScanOptions.Value = new ScanOptions
        {
            Extended = Current.ExtendedScan,
            Extra = Current.ExtraDirs,
            Excluded = Current.ExcludedDirs,
            DetectPersonal = Current.DetectPersonal,
            MaxEntries = Current.MaxScanEntries,
            Workers = Current.ScanWorkers,
        };
        services.Recovery.Prefer(Current.Recovery);
        services.SetVerbose(Current.VerboseLog);
        services.Icons.SetCapacity(Current.IconCache);
        _main.Recovery.PreferenceChanged();
    }

    public string Subtitle => $"Removexa {_main.Services.Version}";

    // ----- Appearance -----

    public int ThemeIndex
    {
        get => (int)Current.Theme;
        set => Change(settings => settings with { Theme = (ThemeChoice)Math.Max(0, value) });
    }

    public int AccentIndex
    {
        get => (int)Current.Accent;
        set => Change(settings => settings with { Accent = (Accent)Math.Max(0, value) });
    }

    public int DensityIndex
    {
        get => (int)Current.Density;
        set => Change(settings => settings with { Density = (Density)Math.Max(0, value) });
    }

    public bool Animations
    {
        get => Current.Animations;
        set => Change(settings => settings with { Animations = value });
    }

    // ----- Performance -----

    public string Workers => Current.ScanWorkers.Text();
    public string Entries => $"{(Current.MaxScanEntries / 1000).Text()}k";
    public string Icons => Current.IconCache.Text();
    public string RetentionText => $"{Current.RetentionDays.Text()} days";

    [RelayCommand]
    private void StepWorkers(string delta) =>
        Change(settings => settings with { ScanWorkers = settings.ScanWorkers + int.Parse(delta, CultureInfo.InvariantCulture) });

    [RelayCommand]
    private void StepEntries(string delta) => Change(settings => settings with
    {
        MaxScanEntries = settings.MaxScanEntries + 100_000L * int.Parse(delta, CultureInfo.InvariantCulture),
    });

    [RelayCommand]
    private void StepIcons(string delta) =>
        Change(settings => settings with { IconCache = delta == "1" ? settings.IconCache * 2 : settings.IconCache / 2 });

    [RelayCommand]
    private void StepRetention(string delta) => Change(settings => settings with
    {
        RetentionDays = settings.RetentionDays + int.Parse(delta, CultureInfo.InvariantCulture),
    });

    public bool CacheInventory
    {
        get => Current.CacheInventory;
        set => Change(settings => settings with { CacheInventory = value });
    }

    [RelayCommand]
    private void ClearCache()
    {
        try
        {
            _main.Services.Storage.ClearCache();
            _main.ShowToast(Tone.Accent, "The inventory cache was cleared");
        }
        catch (Microsoft.Data.Sqlite.SqliteException error)
        {
            _main.ShowToast(Tone.Danger, error.Message);
        }
    }

    // ----- Recovery -----

    public IReadOnlyList<ProviderChoice> Providers
    {
        get
        {
            var kinds = _main.Recovery.Statuses.Select(status => (RecoveryKind?)status.Kind).Prepend(null);
            return kinds.Select(kind => new ProviderChoice(
                kind?.Label() ?? "Automatic",
                kind,
                Current.Recovery == kind,
                new RelayCommand(() => Change(settings => settings with { Recovery = kind })))).ToList();
        }
    }

    public string ProviderText
    {
        get
        {
            if (_main.Services.Recovery.Choose(_main.Recovery.Statuses) is not { } status)
            {
                return "The selected provider is not ready, so removals are blocked";
            }
            var free = status.FreeSpace is { } bytes ? Util.FormatSize(bytes) : "unknown";
            return $"{status.Kind.Label()} is used. Free space: {free}. This protection cannot be turned off";
        }
    }

    public string QuarantineLocation => Current.QuarantineDir ?? _main.Services.Quarantine.Store.Root;

    public bool HasCustomLocation => Current.QuarantineDir is not null;

    [RelayCommand]
    private void DefaultLocation()
    {
        Change(settings => settings with { QuarantineDir = null });
        _main.ShowToast(Tone.Accent, "The default location is used from the next start");
    }

    [RelayCommand]
    private async Task ChangeLocation()
    {
        if (await _main.Services.Shell.PickFolders("Folder for the quarantine", multiple: false).ConfigureAwait(true) is [var folder])
        {
            Change(settings => settings with { QuarantineDir = Path.Combine(folder, "Removexa Quarantine") });
            _main.ShowToast(Tone.Accent, "Used from the next start. Items that are stored already stay where they are");
        }
    }

    // ----- Scanning -----

    public int ScanModeIndex
    {
        get => Current.ExtendedScan ? 1 : 0;
        set => Change(settings => settings with { ExtendedScan = value == 1 });
    }

    public bool DetectPersonal
    {
        get => Current.DetectPersonal;
        set => Change(settings => settings with { DetectPersonal = value });
    }

    public bool Silent
    {
        get => Current.Silent;
        set => Change(settings => settings with { Silent = value });
    }

    public IReadOnlyList<DirectoryRow> ExtraDirs => Current.ExtraDirs.Select(path => new DirectoryRow(path, new RelayCommand(
        () => Change(settings => settings with { ExtraDirs = [.. settings.ExtraDirs.Where(other => other != path)] })))).ToList();

    public IReadOnlyList<DirectoryRow> ExcludedDirs => Current.ExcludedDirs.Select(path => new DirectoryRow(path, new RelayCommand(
        () => Change(settings => settings with { ExcludedDirs = [.. settings.ExcludedDirs.Where(other => other != path)] })))).ToList();

    [RelayCommand]
    private async Task AddExtra()
    {
        var folders = await _main.Services.Shell.PickFolders("Additional folders", multiple: true).ConfigureAwait(true);
        Change(settings => settings with { ExtraDirs = [.. settings.ExtraDirs.Concat(folders).Distinct(StringComparer.Ordinal)] });
    }

    [RelayCommand]
    private async Task AddExcluded()
    {
        var folders = await _main.Services.Shell.PickFolders("Excluded folders", multiple: true).ConfigureAwait(true);
        Change(settings => settings with { ExcludedDirs = [.. settings.ExcludedDirs.Concat(folders).Distinct(StringComparer.Ordinal)] });
    }

    // ----- General -----

    public bool CheckUpdates
    {
        get => Current.CheckUpdates;
        set => Change(settings => settings with { CheckUpdates = value });
    }

    public bool VerboseLog
    {
        get => Current.VerboseLog;
        set => Change(settings => settings with { VerboseLog = value });
    }

    public string UpdateText => Stage switch
    {
        UpdateStage.Checking => "Asking GitHub for the latest release",
        UpdateStage.Latest => $"Version {_main.Services.Version} is the latest",
        UpdateStage.Available => $"Version {_update?.Version} is available",
        UpdateStage.Downloading => $"Downloading {_update?.Version} and checking its signature",
        UpdateStage.Downloaded => "Downloaded, and its signature is valid. Close Removexa and install it",
        UpdateStage.Failed => _updateError ?? "The check failed",
        _ => $"This is version {_main.Services.Version}",
    };

    public bool UpdateBusy => Stage is UpdateStage.Checking or UpdateStage.Downloading;
    public bool CanCheck => Stage is UpdateStage.Idle or UpdateStage.Latest or UpdateStage.Failed;
    public string CheckLabel => Stage switch
    {
        UpdateStage.Idle => "Check now",
        UpdateStage.Failed => "Try again",
        _ => "Check again",
    };

    public bool UpdateAvailable => Stage == UpdateStage.Available;
    public bool UpdateDownloaded => Stage == UpdateStage.Downloaded;

    private void SetStage(UpdateStage stage)
    {
        Stage = stage;
        OnPropertyChanged(string.Empty);
    }

    /// <param name="quiet">At startup only a newer version is worth a message.</param>
    public async Task CheckUpdatesAsync(bool quiet)
    {
        if (UpdateBusy)
        {
            return;
        }
        SetStage(UpdateStage.Checking);
        var updater = _main.Services.Updater;
        try
        {
            _update = await Task.Run(updater.Check).ConfigureAwait(true);
        }
        catch (UpdateException error)
        {
            _updateError = error.Message;
            SetStage(UpdateStage.Failed);
            return;
        }
        SetStage(_update is null ? UpdateStage.Latest : UpdateStage.Available);
        if (_update is { } update && quiet)
        {
            _main.ShowToast(Tone.Accent, $"Removexa {update.Version} is available. See Settings");
        }
    }

    [RelayCommand]
    private Task CheckNow() => CheckUpdatesAsync(quiet: false);

    [RelayCommand]
    public async Task DownloadAsync()
    {
        if (Stage != UpdateStage.Available || _update is not { } update)
        {
            return;
        }
        SetStage(UpdateStage.Downloading);
        var updater = _main.Services.Updater;
        try
        {
            _downloaded = await Task.Run(() => updater.Download(update)).ConfigureAwait(true);
            SetStage(UpdateStage.Downloaded);
        }
        catch (UpdateException error)
        {
            _updateError = error.Message;
            SetStage(UpdateStage.Failed);
        }
    }

    [RelayCommand]
    private void ReleasePage()
    {
        if (_update is { } update)
        {
            _main.Services.Shell.OpenUrl(update.Page);
        }
    }

    [RelayCommand]
    private void ShowDownload()
    {
        if (_downloaded is { } file)
        {
            _main.Services.Shell.Reveal(file);
        }
    }

    [RelayCommand]
    private void OpenLogs() => _main.Services.Shell.Reveal(_main.Services.Logs);

    [RelayCommand]
    private async Task Export()
    {
        if (await _main.Services.Shell.PickSaveFile("removexa-diagnostics.txt").ConfigureAwait(true) is not { } target)
        {
            return;
        }
        var (report, logs, home) = (Diagnostics(), _main.Services.Logs, _main.Services.Dirs.Home);
        try
        {
            await Task.Run(() => File.WriteAllText(target, Complete(report, logs, home))).ConfigureAwait(true);
            _main.ShowToast(Tone.Accent, "The diagnostic report was saved");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _main.ShowToast(Tone.Danger, $"The report could not be saved: {error.Message}");
        }
    }

    internal string Diagnostics()
    {
        var services = _main.Services;
        var report = new StringBuilder();
        report.Append(CultureInfo.InvariantCulture, $"Removexa {services.Version}\nSystem: {services.Host}\n");
        report.Append("\nPackage sources:\n");
        foreach (var group in _main.Inventory.Apps.GroupBy(app => app.Source).OrderBy(group => group.Key.Label(), StringComparer.Ordinal))
        {
            report.Append(CultureInfo.InvariantCulture, $"  {group.Key.Label()}: {group.Count()}\n");
        }
        foreach (var (source, error) in _main.Inventory.Problems)
        {
            report.Append(CultureInfo.InvariantCulture, $"  {source} failed: {error}\n");
        }
        report.Append("\nRecovery providers:\n");
        foreach (var status in _main.Recovery.Statuses)
        {
            report.Append(CultureInfo.InvariantCulture, $"  {status.Kind.Label()}: ready = {status.Ready}. {status.Detail}\n");
        }
        report.Append(CultureInfo.InvariantCulture, $"\nSettings: {Current}\n");
        report.Append(CultureInfo.InvariantCulture, $"Additional folders: {string.Join(", ", Current.ExtraDirs)}\n");
        report.Append(CultureInfo.InvariantCulture, $"Excluded folders: {string.Join(", ", Current.ExcludedDirs)}\n");
        return report.ToString();
    }

    /// <summary>Adds the end of the log and replaces the home directory, which contains the name of the user.</summary>
    internal static string Complete(string report, string logs, string home)
    {
        var text = new StringBuilder(report);
        string[] lines;
        try
        {
            lines = File.ReadAllLines(Path.Combine(logs, "removexa.log"));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            lines = [];
        }
        text.Append("\nLog:\n");
        foreach (var line in lines.TakeLast(400))
        {
            text.Append(line).Append('\n');
        }
        return home.Length > 1 ? text.Replace(home, "~").ToString() : text.ToString();
    }
}
