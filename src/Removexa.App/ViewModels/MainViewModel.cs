// Where the user is, plus dialogs and short messages above every page, and the reactions between the parts.

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Removexa.Core;

namespace Removexa.App.ViewModels;

public sealed record Toast(Tone Tone, string Text)
{
    public IconKind Icon => Tone == Tone.Danger ? IconKind.CircleAlert : IconKind.CircleCheck;
}

public sealed record NavEntry(AppPage Page, IconKind Icon, string Label, string? Count, bool Active, IRelayCommand Go);

public sealed partial class MainViewModel : ObservableObject
{
    private readonly List<Task> _background = [];
    private int _toastNumber;

    public MainViewModel(Services services)
    {
        Services = services;
        Operation = new OperationViewModel(this);
        Inventory = new InventoryViewModel(this);
        Recovery = new RecoveryViewModel(this);
        Settings = new SettingsViewModel(this);
        History = new HistoryViewModel(this);
        Quarantine = new QuarantineViewModel(this);
        Applications = new ApplicationsViewModel(this);
        Leftovers = new LeftoversViewModel(this);
        Operation.Completed += OperationCompleted;
        Operation.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName is nameof(OperationViewModel.Question) or null or "")
            {
                OnPropertyChanged(nameof(Dialog));
            }
            OnPropertyChanged(nameof(Running));
            OnPropertyChanged(nameof(RunningText));
            OnPropertyChanged(nameof(Navigation));
        };
        Recovery.Changed += () => OnPropertyChanged(nameof(Protection));
        Quarantine.PropertyChanged += (_, _) => OnPropertyChanged(nameof(Navigation));
        Settings.Apply();
    }

    public Services Services { get; }
    public OperationViewModel Operation { get; }
    public InventoryViewModel Inventory { get; }
    public RecoveryViewModel Recovery { get; }
    public SettingsViewModel Settings { get; }
    public HistoryViewModel History { get; }
    public QuarantineViewModel Quarantine { get; }
    public ApplicationsViewModel Applications { get; }
    public LeftoversViewModel Leftovers { get; }

    public AppPage Page { get; private set; } = AppPage.Applications;

    /// <summary>The view model of the page that is shown.</summary>
    public object Current => Page switch
    {
        AppPage.Operation => Operation,
        AppPage.Leftovers => Leftovers,
        AppPage.History => History,
        AppPage.Recovery => Recovery,
        AppPage.Quarantine => Quarantine,
        AppPage.Settings => Settings,
        _ => Applications,
    };

    private DialogViewModel? _dialog;

    /// <summary>A question of the running engine goes before everything else.</summary>
    public DialogViewModel? Dialog => Operation.Question ?? _dialog;

    [ObservableProperty]
    public partial Toast? Toast { get; private set; }

    public string Version => $"v{Services.Version}";

    // ----- Navigation -----

    public void Go(AppPage page)
    {
        if (Page != page)
        {
            Page = page;
            OnPropertyChanged(nameof(Page));
            OnPropertyChanged(nameof(Current));
            OnPropertyChanged(nameof(Navigation));
        }
    }

    [RelayCommand]
    private void Show(string page) => Go(Enum.Parse<AppPage>(page));

    public IReadOnlyList<NavEntry> Navigation
    {
        get
        {
            NavEntry Entry(AppPage page, IconKind icon, string label, int count = 0) => new(
                page, icon, label, count > 0 ? count.Text() : null,
                Page == page || (page == AppPage.Applications && Page == AppPage.Operation),
                new RelayCommand(() => Go(page)));
            var open = Operation.Phase == Phase.AwaitingUserReview ? Operation.Leftovers().Count() : 0;
            return
            [
                Entry(AppPage.Applications, IconKind.LayoutGrid, "Applications"),
                Entry(AppPage.Leftovers, IconKind.ScanSearch, "Leftovers", open),
                Entry(AppPage.History, IconKind.History, "History"),
                Entry(AppPage.Recovery, IconKind.ShieldCheck, "Recovery"),
                Entry(AppPage.Quarantine, IconKind.Archive, "Quarantine", Quarantine.Entries.Count),
                Entry(AppPage.Settings, IconKind.Settings, "Settings"),
            ];
        }
    }

    public void OpenDialog(DialogViewModel dialog)
    {
        _dialog = dialog;
        OnPropertyChanged(nameof(Dialog));
    }

    public void CloseDialog()
    {
        _dialog = null;
        OnPropertyChanged(nameof(Dialog));
    }

    /// <summary>What a dialog shows has changed, such as a program that was closed.</summary>
    internal void RefreshDialog()
    {
        if (_dialog is UninstallDialog && Operation.Session is { } session)
        {
            OpenDialog(new UninstallDialog(this, session));
        }
    }

    /// <summary>Escape: closes what is above the page. Returns whether there was something.</summary>
    public bool Dismiss()
    {
        if (Dialog is { } dialog)
        {
            if (dialog.CanDismiss)
            {
                dialog.Cancel();
            }
            return true;
        }
        if (Toast is not null)
        {
            Toast = null;
            return true;
        }
        if (Page == AppPage.Applications && Applications.SearchText.Length > 0)
        {
            Applications.SearchText = string.Empty;
            return true;
        }
        return false;
    }

    public void ShowToast(Tone tone, string text)
    {
        Toast = new Toast(tone, text);
        var number = ++_toastNumber;
        _ = HideToastAsync(number, tone == Tone.Danger ? 9 : 4);
    }

    private async Task HideToastAsync(int number, int seconds)
    {
        await Task.Delay(TimeSpan.FromSeconds(seconds)).ConfigureAwait(true);
        if (number == _toastNumber)
        {
            Toast = null;
        }
    }

    [RelayCommand]
    private void CloseToast() => Toast = null;

    // ----- Status bar -----

    public Notice Protection => (Recovery.Statuses.Count > 0, Recovery.IsReady) switch
    {
        (false, _) => new Notice(IconKind.ShieldCheck, "Checking recovery protection", Tone.Muted),
        (true, true) => new Notice(IconKind.ShieldCheck, "Protected mode", Tone.Accent),
        _ => new Notice(IconKind.ShieldAlert, "Removals are blocked: no recovery provider", Tone.Warning),
    };

    public bool Running => Operation.Running && Operation.Session is not null;

    public string RunningText => Operation.Subtitle;

    [RelayCommand]
    private void ShowOperation() => Go(AppPage.Operation);

    [RelayCommand]
    private void ShowRecovery() => Go(AppPage.Recovery);

    /// <summary>What closing the window would interrupt, if anything.</summary>
    public string? CloseWarning => Operation.Running && Operation.Phase is not (Phase.Idle or Phase.Preparing or Phase.AnalyzingApplications)
        ? "An operation is still running. Closing now could leave an application half removed"
        : null;

    // ----- Background work -----

    /// <summary>Remembers work that nobody waits for, so that <see cref="SettleAsync"/> can.</summary>
    public void Track(Task task)
    {
        lock (_background)
        {
            _background.RemoveAll(other => other.IsCompleted);
            _background.Add(Observe(task));
        }
    }

    private static async Task Observe(Task task)
    {
        try
        {
            await task.ConfigureAwait(true);
        }
        catch (Exception error) when (error is IOException or PlatformException or Microsoft.Data.Sqlite.SqliteException)
        {
            Log.Error($"background work failed: {error.Message}");
        }
    }

    /// <summary>Completes when no background work is left.</summary>
    public async Task SettleAsync()
    {
        while (true)
        {
            Task[] pending;
            lock (_background)
            {
                pending = _background.Where(task => !task.IsCompleted).ToArray();
            }
            if (pending.Length == 0)
            {
                return;
            }
            await Task.WhenAll(pending).ConfigureAwait(true);
        }
    }

    public void Start()
    {
        Track(Inventory.StartAsync());
        Track(Recovery.RefreshAsync());
        Track(HousekeepingAsync());
        if (Settings.Current.CheckUpdates)
        {
            Track(Settings.CheckUpdatesAsync(quiet: true));
        }
    }

    /// <summary>Sessions that a crash or restart interrupted, then expired quarantine items.</summary>
    private async Task HousekeepingAsync()
    {
        var (storage, platform, quarantine, retention) =
            (Services.Storage, Services.Engine.Platform, Services.Quarantine, Settings.Current.RetentionDays);
        var freed = await Task.Run(() =>
        {
            foreach (var session in storage.Sessions(50))
            {
                var changed = session.Reconcile(app =>
                {
                    try
                    {
                        return platform.IsInstalled(app);
                    }
                    catch (PlatformException)
                    {
                        return null;
                    }
                });
                if (changed)
                {
                    try
                    {
                        storage.Save(session);
                    }
                    catch (Microsoft.Data.Sqlite.SqliteException error)
                    {
                        Log.Error($"an interrupted session could not be updated: {error.Message}");
                    }
                }
            }
            return quarantine.Expire(retention);
        }).ConfigureAwait(true);
        await History.RefreshAsync().ConfigureAwait(true);
        await Quarantine.RefreshAsync().ConfigureAwait(true);
        Applications.Refreshed();
        if (freed > 0)
        {
            ShowToast(Tone.Accent, $"Expired quarantine items were deleted: {Util.FormatSize(freed)}");
        }
    }

    private void AfterChange()
    {
        Track(Inventory.RefreshAsync());
        Track(RefreshListsAsync());
    }

    private async Task RefreshListsAsync()
    {
        await History.RefreshAsync().ConfigureAwait(true);
        await Quarantine.RefreshAsync().ConfigureAwait(true);
        Applications.Refreshed();
    }

    private void OperationCompleted(OperationEvent result)
    {
        switch (result)
        {
            case OperationEvent.Prepared when Operation.Session is { } session:
                OpenDialog(new UninstallDialog(this, session));
                break;
            case OperationEvent.Review:
                Go(AppPage.Leftovers);
                AfterChange();
                break;
            case OperationEvent.Finished:
                // Stopped before anything happened: nothing is worth a report.
                if (Operation is { Phase: Phase.Cancelled, Session.Recovery: null })
                {
                    Operation.Discard();
                    Go(AppPage.Applications);
                }
                AfterChange();
                break;
        }
    }

    /// <summary>Analyzes the selected applications and then asks for confirmation.</summary>
    public Task UninstallSelectedAsync()
    {
        var apps = Applications.SelectedApps().ConvertAll(app => app.Clone());
        if (Operation.Running || Operation.Phase == Phase.AwaitingUserReview)
        {
            ShowToast(Tone.Danger, "Finish the current operation first. Its leftovers still wait for your review");
            return Task.CompletedTask;
        }
        if (apps.Count == 0)
        {
            return Task.CompletedTask;
        }
        if (apps.TrueForAll(app => !app.IsRemovable))
        {
            ShowToast(Tone.Danger, apps[0].RemovalBlocker() ?? string.Empty);
            return Task.CompletedTask;
        }
        return Operation.PrepareAsync(apps);
    }

    public void ConfirmUninstall()
    {
        CloseDialog();
        Go(AppPage.Operation);
        Track(Operation.ExecuteAsync());
    }

    [RelayCommand]
    private Task Refresh() => Page switch
    {
        AppPage.History => History.RefreshAsync(),
        AppPage.Recovery => Recovery.RefreshAsync(),
        AppPage.Quarantine => Quarantine.RefreshAsync(),
        _ => Inventory.RefreshAsync(),
    };
}
