using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Removexa.Core;
using Removexa.Platform;

namespace Removexa.App.ViewModels;

public sealed class QuarantineRow(QuarantineViewModel owner, QuarantineEntry entry, bool selected, bool idle, long now, int retention)
{
    public QuarantineEntry Entry { get; } = entry;
    public string Origin { get; } = entry.Origin.ToString();
    public string App { get; } = entry.AppName;
    public string Size { get; } = Util.FormatSize(entry.Size);
    public string Stored { get; } = $"Stored {Ui.LocalTime(entry.StoredAt)}";
    public string Left { get; } = QuarantineViewModel.DaysLeft(entry.StoredAt, now, retention);
    public bool Expired { get; } = QuarantineViewModel.Days(entry.StoredAt, now, retention) <= 0;
    public bool System { get; } = entry.System;
    public bool Selected { get; } = selected;
    public bool Idle { get; } = idle;

    public IRelayCommand Toggle { get; } = new RelayCommand(() => owner.Toggle(entry));
    public IAsyncRelayCommand Restore { get; } = new AsyncRelayCommand(() => owner.RestoreAsync([entry], overwrite: false));
    public IRelayCommand Purge { get; } = new RelayCommand(() => owner.AskPurge([entry]));
    public IRelayCommand OpenBackup { get; } = new RelayCommand(() => owner.OpenBackup(entry));
}

public sealed partial class QuarantineViewModel(MainViewModel main) : ObservableObject
{
    private readonly HashSet<(string Session, uint Item)> _selected = [];

    public IReadOnlyList<QuarantineEntry> Entries { get; private set; } = [];
    public IReadOnlyList<QuarantineRow> Rows { get; private set; } = [];
    public bool Busy { get; private set; }
    public long? FreeSpace { get; private set; }

    private int Retention => main.Settings.Current.RetentionDays;

    internal static long Days(long storedAt, long now, int retention) =>
        (long)Math.Ceiling((storedAt + retention * QuarantineManagerDays.Seconds - now) / (double)QuarantineManagerDays.Seconds);

    /// <summary><c>12 days left</c></summary>
    public static string DaysLeft(long storedAt, long now, int retention) => Days(storedAt, now, retention) switch
    {
        <= 0 => "Expired",
        1 => "1 day left",
        var days => $"{days.Text()} days left",
    };

    public async Task RefreshAsync()
    {
        var quarantine = main.Services.Quarantine;
        (Entries, FreeSpace) = await Task
            .Run(() => ((IReadOnlyList<QuarantineEntry>)quarantine.List(), Disk.FreeSpace(quarantine.Store.Root)))
            .ConfigureAwait(true);
        _selected.RemoveWhere(key => !Entries.Any(entry => (entry.Session, entry.Item) == key));
        Rebuild();
    }

    private void Rebuild()
    {
        var now = Util.UnixNow();
        Rows = Entries
            .Select(entry => new QuarantineRow(this, entry, _selected.Contains((entry.Session, entry.Item)), !Busy, now, Retention))
            .ToList();
        OnPropertyChanged(string.Empty);
    }

    internal void Toggle(QuarantineEntry entry)
    {
        var key = (entry.Session, entry.Item);
        if (!_selected.Remove(key))
        {
            _selected.Add(key);
        }
        Rebuild();
    }

    public List<QuarantineEntry> SelectedEntries() =>
        Entries.Where(entry => _selected.Contains((entry.Session, entry.Item))).ToList();

    internal void OpenBackup(QuarantineEntry entry)
    {
        if (entry.Backup.Length > 0)
        {
            main.Services.Shell.Reveal(entry.Backup);
        }
    }

    /// <summary>Runs one change after the other and stops at the first failure.</summary>
    private async Task<(int Done, QuarantineEntry? Entry, Failure? Failure)> ChangeAsync(
        IReadOnlyList<QuarantineEntry> entries, Action<QuarantineEntry> action)
    {
        Busy = true;
        Rebuild();
        var result = await Task.Run(() =>
        {
            var done = 0;
            foreach (var entry in entries)
            {
                try
                {
                    action(entry);
                    done++;
                }
                catch (FailureException error)
                {
                    return (done, entry, error.Failure);
                }
            }
            return (done, (QuarantineEntry?)null, (Failure?)null);
        }).ConfigureAwait(true);
        Busy = false;
        await RefreshAsync().ConfigureAwait(true);
        return result;
    }

    public async Task RestoreAsync(IReadOnlyList<QuarantineEntry> entries, bool overwrite)
    {
        var quarantine = main.Services.Quarantine;
        var (done, entry, failure) = await ChangeAsync(entries, item => quarantine.Restore(item, overwrite)).ConfigureAwait(true);
        if (failure is null)
        {
            main.ShowToast(Tone.Accent, $"{done.Text()} restored to the original location");
        }
        else if (failure.Kind == FailureKind.Conflict && entry is not null)
        {
            main.OpenDialog(new ConfirmDialog(
                main,
                "Replace the existing item?",
                $"{failure.Text}. Restoring replaces what is there now with the version from quarantine.",
                "Replace",
                () => main.Track(RestoreAsync([entry], overwrite: true))));
        }
        else
        {
            main.ShowToast(Tone.Danger, failure.ToString());
        }
        main.Track(main.Inventory.RefreshAsync());
    }

    internal void AskPurge(IReadOnlyList<QuarantineEntry> entries)
    {
        if (entries.Count == 0)
        {
            return;
        }
        main.OpenDialog(new ConfirmDialog(
            main,
            "Delete from quarantine?",
            $"{Util.Plural(entries.Count, "item")} ({Util.FormatSize(entries.Sum(entry => entry.Size))}) will be deleted for good and cannot be restored afterwards.",
            "Delete for good",
            () => main.Track(PurgeAsync(entries))));
    }

    public async Task PurgeAsync(IReadOnlyList<QuarantineEntry> entries)
    {
        var quarantine = main.Services.Quarantine;
        var (done, _, failure) = await ChangeAsync(entries, quarantine.Purge).ConfigureAwait(true);
        if (failure is null)
        {
            main.ShowToast(Tone.Accent, $"{done.Text()} deleted for good");
        }
        else
        {
            main.ShowToast(Tone.Danger, failure.ToString());
        }
    }

    // ----- What the page shows -----

    public bool IsEmpty => Entries.Count == 0;

    public string Subtitle =>
        $"Removed leftovers are kept for {Retention.Text()} days. Restoring them does not reinstall an application";

    public IReadOnlyList<Stat> Stats =>
    [
        new Stat(IconKind.Archive, Entries.Count.Text(), "Quarantined items"),
        new Stat(IconKind.HardDrive, Util.FormatSize(Entries.Sum(entry => entry.Size)), "Used by backups"),
        new Stat(IconKind.HardDrive, FreeSpace is { } free ? Util.FormatSize(free) : "Unknown", "Free on this volume"),
    ];

    private List<QuarantineEntry> ExpiredEntries()
    {
        var now = Util.UnixNow();
        return Entries.Where(entry => Days(entry.StoredAt, now, Retention) <= 0).ToList();
    }

    /// <summary>Expired items of the system are not deleted at startup, because that needs administrator rights.</summary>
    public string? ExpiredText => ExpiredEntries().Count is > 0 and var count
        ? $"{Util.Plural(count, "expired item")} need administrator rights to be deleted"
        : null;

    public bool Idle => !Busy;
    public bool HasSelection => _selected.Count > 0 && !Busy;
    public string RestoreLabel => $"Restore selected ({_selected.Count.Text()})";
    public string PurgeLabel => $"Delete selected ({_selected.Count.Text()})";
    public string Location => $"Stored in {main.Services.Quarantine.Store.Root}";

    [RelayCommand]
    private Task RestoreSelected() => RestoreAsync(SelectedEntries(), overwrite: false);

    [RelayCommand]
    private void PurgeSelected() => AskPurge(SelectedEntries());

    [RelayCommand]
    private void PurgeExpired() => AskPurge(ExpiredEntries());
}

internal static class QuarantineManagerDays
{
    public const long Seconds = Quarantine.QuarantineManager.SecondsPerDay;
}
