// The running or last uninstall session, with progress and the leftover selection.

using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Threading.Channels;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Removexa.Core;

namespace Removexa.App.ViewModels;

public enum OperationEvent
{
    /// <summary>Ready for the confirmation dialog.</summary>
    Prepared,

    /// <summary>Leftovers wait for a decision.</summary>
    Review,
    Finished,
}

public enum StepState
{
    Pending,
    Active,
    Done,
    Failed,
}

/// <summary>One step of the progress line.</summary>
public sealed record StepItem(string Number, string Label, StepState State, bool Spinning, bool IsLast);

/// <summary>One application of the session, as the progress page shows it.</summary>
public sealed record OperationItem(
    string Name,
    string Letter,
    Avalonia.Media.Color Color,
    string? Detail,
    Tone DetailTone,
    Badge Status,
    bool Busy);

public sealed partial class OperationViewModel(MainViewModel main) : ObservableObject
{
    private const int OutputLines = 500;

    private static readonly string[] StepLabels = ["Prepare", "Recovery point", "Uninstall", "Scan", "Review", "Complete"];

    /// <summary>What the engine thread sends.</summary>
    private abstract record Report
    {
        public sealed record Changed(Session Session) : Report;

        public sealed record Line(string Text) : Report;

        public sealed record Scanned(AppId App, ScanProgress Progress) : Report;

        public sealed record Ask(DialogViewModel Dialog) : Report;
    }

    /// <summary>Copies what the engine reports and hands it to the interface. Questions block the engine thread.</summary>
    private sealed class Observer(OperationViewModel owner, ChannelWriter<Report> reports) : ISessionObserver
    {
        public void Changed(Session session) => reports.TryWrite(new Report.Changed(session.Clone()));

        public void Output(AppId app, string line) => reports.TryWrite(new Report.Line(line));

        public void Scanned(AppId app, ScanProgress progress) => reports.TryWrite(new Report.Scanned(app, progress));

        public FailureChoice Failed(Application app, string error)
        {
            var answer = new TaskCompletionSource<FailureChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
            owner._failure = answer;
            reports.TryWrite(new Report.Ask(new FailureQuestionDialog(owner._main, app.Name, error)));
            // Without an interface nobody can approve going on.
            return answer.Task.GetAwaiter().GetResult();
        }

        public bool ReuseRecoveryPoint(RecoveryPoint existing)
        {
            var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            owner._reuse = answer;
            reports.TryWrite(new Report.Ask(new ReuseQuestionDialog(owner._main, existing)));
            return answer.Task.GetAwaiter().GetResult();
        }
    }

    private readonly MainViewModel _main = main;
    private readonly Dictionary<AppId, ScanProgress> _progress = [];
    private volatile TaskCompletionSource<FailureChoice>? _failure;
    private volatile TaskCompletionSource<bool>? _reuse;
    private CancelToken _cancel = new();
    private long _started;

    public Session? Session { get; private set; }

    [ObservableProperty]
    public partial bool Running { get; private set; }

    [ObservableProperty]
    public partial bool ShowOutput { get; set; }

    /// <summary>A question of the engine that waits for its answer.</summary>
    [ObservableProperty]
    public partial DialogViewModel? Question { get; private set; }

    public ObservableCollection<string> Output { get; } = [];

    /// <summary>Approved leftovers.</summary>
    public HashSet<uint> Approved { get; private set; } = [];

    public bool Silent { get; set; }

    /// <summary>Raised when a part of the work is done, after the session was taken over.</summary>
    public event Action<OperationEvent>? Completed;

    /// <summary>Raised when the approved leftovers change, which is more often than the session does.</summary>
    public event Action? ApprovedChanged;

    public Phase Phase => Session?.Phase ?? Phase.Idle;

    public IEnumerable<Leftover> Leftovers() => Session?.Leftovers() ?? [];

    /// <summary>Known size of the approved items.</summary>
    public long ApprovedBytes => Leftovers().Where(leftover => Approved.Contains(leftover.Id)).Sum(leftover => leftover.Size ?? 0);

    public bool IsCancelling => Running && _cancel.IsCancelled;

    // ----- What the page shows -----

    public bool HasSession => Session is not null;

    public string Subtitle
    {
        get
        {
            if (Session is not { } session)
            {
                return string.Empty;
            }
            var text = session.Phase.Label();
            if (session.Items.Find(item => item.Status is ItemStatus.Uninstalling or ItemStatus.Scanning) is { } current)
            {
                text = $"{text}: {current.App.Name}";
            }
            var (position, total) = Position();
            if (total > 1 && Running)
            {
                text = $"{text} ({position.Text()} of {total.Text()})";
            }
            return Running
                ? $"{text} · {Ui.Elapsed((long)Stopwatch.GetElapsedTime(_started).TotalSeconds)}"
                : text;
        }
    }

    public IReadOnlyList<StepItem> Steps { get; private set; } = [];
    public IReadOnlyList<OperationItem> Items { get; private set; } = [];
    public Notice? Outcome { get; private set; }
    public Notice? RecoveryNotice { get; private set; }

    public bool CanCancel => Running
        && Phase is Phase.CreatingRecoveryPoint or Phase.Uninstalling or Phase.ScanningLeftovers;

    public string CancelLabel => IsCancelling ? "Stopping after this step" : "Stop";

    public bool CanStop => CanCancel && !IsCancelling;

    public bool Resumable => !Running && Phase is Phase.RebootRequired or Phase.Interrupted;

    public string ContinueLabel => Phase == Phase.RebootRequired ? "I restarted, continue" : "Continue";

    public bool Idle => !Running;

    public string OutputCount => Util.Plural(Output.Count, "line");

    /// <summary>The index of the current step; final phases stop where the work stopped.</summary>
    internal static int Step(Session session) => session.Phase switch
    {
        Phase.Idle or Phase.Preparing or Phase.AnalyzingApplications => 0,
        Phase.CreatingRecoveryPoint => 1,
        Phase.Uninstalling or Phase.RebootRequired or Phase.Interrupted => 2,
        Phase.ScanningLeftovers => 3,
        Phase.AwaitingUserReview or Phase.Quarantining or Phase.Cleaning => 4,
        Phase.Completed or Phase.PartiallyCompleted => 5,
        _ => session.Recovery is null ? 1 : 2,
    };

    /// <summary><c>(position, total)</c> of the batch.</summary>
    public (int Position, int Total) Position()
    {
        var items = Session?.Items ?? [];
        return (items.Count(item => item.Status is not (ItemStatus.Queued or ItemStatus.Preparing)), items.Count);
    }

    private void Rebuild()
    {
        if (Session is { } session)
        {
            var current = Step(session);
            var failed = session.Phase is Phase.Failed or Phase.Cancelled or Phase.Interrupted;
            var complete = session.Phase is Phase.Completed or Phase.PartiallyCompleted;
            Steps = StepLabels.Select((label, index) =>
            {
                var done = index < current || complete;
                var active = index == current && !complete;
                var state = active && failed ? StepState.Failed
                    : done ? StepState.Done
                    : active ? StepState.Active
                    : StepState.Pending;
                return new StepItem(
                    (index + 1).Text(), label, state, active && !failed && Running, index + 1 == StepLabels.Length);
            }).ToList();
            Items = session.Items.ConvertAll(Describe);
            Outcome = session.Phase switch
            {
                Phase.Completed => new Notice(IconKind.CircleCheck,
                    "Everything was removed. You can find the report in the history", Tone.Accent),
                Phase.PartiallyCompleted => new Notice(IconKind.TriangleAlert,
                    "Some parts were not removed. The details are below and in the history", Tone.Warning),
                Phase.RebootRequired => new Notice(IconKind.TriangleAlert,
                    "An uninstaller needs a restart to finish. Restart when it suits you, then continue here to scan for leftovers",
                    Tone.Warning),
                Phase.Cancelled => new Notice(IconKind.Info, "The operation was stopped", Tone.Warning),
                Phase.Interrupted => new Notice(IconKind.TriangleAlert, "The operation was interrupted", Tone.Warning),
                Phase.Failed => new Notice(IconKind.CircleAlert, session.Error ?? "No application was removed", Tone.Danger),
                _ => null,
            };
            RecoveryNotice = session.Recovery is { } point
                ? new Notice(
                    IconKind.ShieldCheck,
                    $"{point.Reference.Kind.Label()} recovery point {point.Reference.Id}"
                    + (point.Reused ? " (existing point, approved by you)" : string.Empty),
                    Tone.Accent)
                : null;
        }
        else
        {
            (Steps, Items, Outcome, RecoveryNotice) = ([], [], null, null);
        }
        OnPropertyChanged(string.Empty);
    }

    private OperationItem Describe(SessionItem item)
    {
        string? detail;
        if (item.Status == ItemStatus.Scanning)
        {
            detail = _progress.TryGetValue(item.App.Id, out var progress)
                ? $"{progress.Visited.Text()} places checked, {progress.Found.Text()} found"
                : null;
        }
        else if (item.Status == ItemStatus.Uninstalling)
        {
            detail = "Waiting for the native uninstaller";
        }
        else if (item.Error is not null)
        {
            detail = item.Error;
        }
        else if (item.Removed)
        {
            detail = item.Leftovers.Count == 0
                ? $"Removed in {Ui.Elapsed(item.DurationMs / 1000)}"
                : $"{Util.Plural(item.Leftovers.Count, "leftover")}, {Util.FormatSize(item.Leftovers.Sum(leftover => leftover.Size ?? 0))}";
        }
        else
        {
            detail = item.App.Version;
        }
        var tone = Ui.StatusTone(item.Status);
        return new OperationItem(
            item.App.Name,
            Ui.Letter(item.App.Name),
            Ui.AvatarColor(item.App.Name),
            detail,
            item.Error is null ? Tone.Muted : tone,
            new Badge(item.Status.Label(), tone),
            item.Status is ItemStatus.Preparing or ItemStatus.Uninstalling or ItemStatus.Scanning or ItemStatus.Cleaning);
    }

    // ----- Running the engine -----

    private async Task RunAsync(Func<ISessionObserver, CancelToken, Session> job)
    {
        var cancel = new CancelToken();
        _cancel = cancel;
        Running = true;
        Question = null;
        _started = Stopwatch.GetTimestamp();
        var reports = Channel.CreateUnbounded<Report>(new UnboundedChannelOptions { SingleReader = true });
        var work = Task.Run(() =>
        {
            try
            {
                return job(new Observer(this, reports.Writer), cancel);
            }
            finally
            {
                reports.Writer.TryComplete();
            }
        });
        Rebuild();
        _ = TickAsync();
        // Everything that arrived in the meantime is applied at once, so a fast engine costs one update.
        while (await reports.Reader.WaitToReadAsync().ConfigureAwait(true))
        {
            while (reports.Reader.TryRead(out var report))
            {
                Apply(report);
            }
            TrimOutput();
            Rebuild();
        }
        Session session;
        try
        {
            session = await work.ConfigureAwait(true);
        }
        catch (Exception error)
        {
            // Whatever it was, the interface must not stay in "running" forever. The session that the engine saved last
            // is in the history, where the operation can be continued.
            Log.Error($"the operation ended unexpectedly: {error}");
            Running = false;
            Question = null;
            Rebuild();
            _main.ShowToast(Tone.Danger, error.Message);
            return;
        }
        Finished(session);
    }

    /// <summary>The elapsed time in the subtitle moves once a second while the engine works.</summary>
    private async Task TickAsync()
    {
        while (Running)
        {
            await Task.Delay(1000).ConfigureAwait(true);
            OnPropertyChanged(nameof(Subtitle));
        }
    }

    private void Apply(Report report)
    {
        switch (report)
        {
            case Report.Changed changed:
                Session = changed.Session;
                break;
            case Report.Line line:
                Output.Add(line.Text);
                break;
            case Report.Scanned scanned:
                _progress[scanned.App] = scanned.Progress;
                break;
            case Report.Ask ask:
                Question = ask.Dialog;
                break;
        }
    }

    private void TrimOutput()
    {
        while (Output.Count > OutputLines)
        {
            Output.RemoveAt(0);
        }
    }

    private void Finished(Session session)
    {
        Running = false;
        Question = null;
        var result = session.Phase switch
        {
            Phase.AnalyzingApplications => OperationEvent.Prepared,
            Phase.AwaitingUserReview => OperationEvent.Review,
            _ => OperationEvent.Finished,
        };
        if (session.Phase == Phase.AwaitingUserReview)
        {
            Approved = session.Leftovers().Where(leftover => leftover.IsRecommended).Select(leftover => leftover.Id).ToHashSet();
        }
        Session = session;
        Rebuild();
        ApprovedChanged?.Invoke();
        Completed?.Invoke(result);
    }

    private void Reset(bool silent)
    {
        Session = null;
        Output.Clear();
        _progress.Clear();
        Approved = [];
        Silent = silent;
        Question = null;
    }

    private EngineOptions Options() => new()
    {
        Silent = Silent,
        ScanWorkers = _main.Settings.Current.ScanWorkers,
    };

    /// <summary>Phase 1: analyzes the applications. Nothing on the system changes.</summary>
    public Task PrepareAsync(IReadOnlyList<Application> apps)
    {
        if (Running || apps.Count == 0)
        {
            return Task.CompletedTask;
        }
        Reset(_main.Settings.Current.Silent);
        var engine = _main.Services.Engine;
        return RunAsync((observer, cancel) => engine.Prepare(apps, observer, cancel));
    }

    public Task ExecuteAsync()
    {
        if (Running || Session is not { Phase: Phase.AnalyzingApplications } prepared)
        {
            return Task.CompletedTask;
        }
        var (engine, options, session) = (_main.Services.Engine, Options(), prepared.Clone());
        return RunAsync((observer, cancel) =>
        {
            engine.Execute(session, options, observer, cancel);
            return session;
        });
    }

    /// <summary>Removes the approved leftovers, or keeps all of them when none is approved.</summary>
    public Task CleanAsync(IReadOnlySet<uint> approved)
    {
        if (Running || Session is not { Phase: Phase.AwaitingUserReview } reviewed)
        {
            return Task.CompletedTask;
        }
        var (engine, session) = (_main.Services.Engine, reviewed.Clone());
        return RunAsync((observer, _) =>
        {
            engine.Clean(session, approved, observer);
            return session;
        });
    }

    /// <summary>Continues a session from the history: asks the live inventory first, then scans or goes back to the review.</summary>
    public Task ResumeAsync(Session stored)
    {
        if (Running || !stored.Phase.IsResumable())
        {
            return Task.CompletedTask;
        }
        Reset(silent: false);
        var (engine, options, session) = (_main.Services.Engine, Options(), stored.Clone());
        return RunAsync((observer, cancel) =>
        {
            if (session.Phase != Phase.AwaitingUserReview)
            {
                session.Reconcile(app =>
                {
                    try
                    {
                        return engine.Platform.IsInstalled(app);
                    }
                    catch (PlatformException)
                    {
                        return null;
                    }
                });
                engine.Scan(session, options, observer, cancel);
            }
            return session;
        });
    }

    [RelayCommand]
    public void Cancel()
    {
        _cancel.Cancel();
        OnPropertyChanged(string.Empty);
    }

    [RelayCommand]
    private Task Resume() => Session is { } session ? ResumeAsync(session) : Task.CompletedTask;

    [RelayCommand]
    private void ToggleOutput() => ShowOutput = !ShowOutput;

    public void AnswerFailure(FailureChoice choice)
    {
        Question = null;
        Interlocked.Exchange(ref _failure, null)?.TrySetResult(choice);
    }

    public void AnswerReuse(bool reuse)
    {
        Question = null;
        Interlocked.Exchange(ref _reuse, null)?.TrySetResult(reuse);
    }

    /// <summary>Asks a running program of an application to close, and takes it off the list when it did.</summary>
    public async Task CloseProcessAsync(RunningProcess process)
    {
        var platform = _main.Services.Engine.Platform;
        try
        {
            await Task.Run(() => platform.CloseProcess(process)).ConfigureAwait(true);
        }
        catch (PlatformException error)
        {
            _main.ShowToast(Tone.Danger, error.Message);
            return;
        }
        if (Session is { } session)
        {
            foreach (var item in session.Items)
            {
                item.Preview = item.Preview with { Processes = [.. item.Preview.Processes.Where(other => other != process)] };
            }
            _main.RefreshDialog();
        }
    }

    public void Discard()
    {
        if (!Running)
        {
            Session = null;
            Rebuild();
        }
    }

    /// <summary>
    /// Selecting a directory includes what is listed separately inside it, because that goes with it. Deselecting
    /// something inside keeps the directory too.
    /// </summary>
    public void Toggle(uint id)
    {
        if (Leftovers().FirstOrDefault(leftover => leftover.Id == id) is not { ReportOnly: null } target)
        {
            return;
        }
        var on = !Approved.Contains(id);
        bool Related(Leftover other) => (target.Location, other.Location) is (Location.OnDisk a, Location.OnDisk b)
            && a.Path != b.Path
            && (on ? Platform.Paths.StartsWith(b.Path, a.Path) : Platform.Paths.StartsWith(a.Path, b.Path));
        var ids = Leftovers().Where(other => other.ReportOnly is null && Related(other)).Select(other => other.Id).Append(id);
        foreach (var related in ids.ToList())
        {
            if (on)
            {
                Approved.Add(related);
            }
            else
            {
                Approved.Remove(related);
            }
        }
        ApprovedChanged?.Invoke();
    }

    public void Approve(IEnumerable<uint> ids)
    {
        Approved = [.. ids];
        ApprovedChanged?.Invoke();
    }

    public HashSet<uint> Recommended() =>
        Leftovers().Where(leftover => leftover.IsRecommended).Select(leftover => leftover.Id).ToHashSet();
}
