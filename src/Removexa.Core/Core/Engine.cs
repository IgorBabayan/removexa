// Runs a Session through its phases. The engine blocks its thread and must never run on the UI thread.

using System.Diagnostics;

namespace Removexa.Core;

public sealed record EngineOptions
{
    public bool Silent { get; init; }

    /// <summary>Applications scanned at the same time. Uninstallers always run one by one.</summary>
    public int ScanWorkers { get; init; } = 2;
}

public sealed class Engine(IPlatform platform, IRecoveryGate recovery, IVault vault, ISessionStore store)
{
    private const int OutputLines = 400;

    public IPlatform Platform { get; } = platform;
    public IRecoveryGate Recovery { get; } = recovery;
    public IVault Vault { get; } = vault;
    public ISessionStore Store { get; } = store;

    /// <summary>
    /// Phase 1. Changes nothing on the system; the result goes into the confirmation dialog. Applications that
    /// cannot be removed are marked as skipped and stay visible with the reason.
    /// </summary>
    public Session Prepare(IEnumerable<Application> apps, ISessionObserver observer, CancelToken cancel)
    {
        var session = new Session(apps);
        Enter(session, Phase.Preparing, observer);
        Enter(session, Phase.AnalyzingApplications, observer);
        foreach (var item in session.Items)
        {
            if (cancel.IsCancelled)
            {
                break;
            }
            item.Status = ItemStatus.Preparing;
            observer.Changed(session);
            try
            {
                if (item.App.RemovalBlocker() is { } reason)
                {
                    throw new PlatformException(PlatformErrorKind.Unsupported, reason);
                }
                item.Preview = Platform.Analyze(item.App, cancel);
                item.Status = ItemStatus.Queued;
            }
            catch (PlatformException error)
            {
                item.Status = ItemStatus.Skipped;
                item.Error = error.Message;
            }
        }
        session.FreeBefore = Platform.FreeSpace();
        if (cancel.IsCancelled)
        {
            Enter(session, Phase.Cancelled, observer);
        }
        else
        {
            observer.Changed(session);
        }
        return session;
    }

    /// <summary>Phases 2 to 4, after the user confirmed exactly this session.</summary>
    public void Execute(Session session, EngineOptions options, ISessionObserver observer, CancelToken cancel)
    {
        if (!session.Items.Exists(item => item.Status == ItemStatus.Queued))
        {
            Fail(session, "None of the selected applications can be removed", observer);
            return;
        }
        Enter(session, Phase.CreatingRecoveryPoint, observer);
        // Without a saved session nothing could be reconciled after a crash, so this one has to work.
        try
        {
            Store.Save(session);
        }
        catch (PlatformException error)
        {
            Fail(session, $"The session could not be saved: {error.Message}", observer);
            return;
        }
        try
        {
            session.Recovery = Recovery.Create(Describe(session.Items.ConvertAll(item => item.App.Name)));
        }
        catch (RecoveryException error) when (error is { Kind: RecoveryErrorKind.Throttled, Existing: { } existing }
            && observer.ReuseRecoveryPoint(existing))
        {
            session.Recovery = existing with { Reused = true };
        }
        catch (RecoveryException error)
        {
            Fail(session, error.Message, observer);
            return;
        }
        if (cancel.IsCancelled)
        {
            Enter(session, Phase.Cancelled, observer);
            return;
        }

        Enter(session, Phase.Uninstalling, observer);
        UninstallAll(session, options, observer, cancel);
        if (session.Items.Exists(item => item.Status == ItemStatus.RebootRequired))
        {
            session.FreeAfter = Platform.FreeSpace();
            Enter(session, Phase.RebootRequired, observer);
            return;
        }
        if (session.RemovedCount == 0)
        {
            Enter(session, cancel.IsCancelled ? Phase.Cancelled : Phase.Failed, observer);
            return;
        }
        Scan(session, options, observer, cancel);
    }

    private void UninstallAll(Session session, EngineOptions options, ISessionObserver observer, CancelToken cancel)
    {
        if (session.Recovery?.Reference is not { } recovery)
        {
            return;
        }
        var stopped = false;
        for (var i = 0; i < session.Items.Count; i++)
        {
            var item = session.Items[i];
            if (item.Status != ItemStatus.Queued)
            {
                continue;
            }
            // Never in the middle of a removal: a package manager that is killed leaves a broken system.
            if (stopped || cancel.IsCancelled)
            {
                item.Status = ItemStatus.Skipped;
                item.Error = "The batch was stopped before this application";
                continue;
            }
            item.Status = ItemStatus.Uninstalling;
            Save(session, observer);

            var started = Stopwatch.GetTimestamp();
            var output = new List<string>();
            var request = new UninstallRequest
            {
                App = item.App,
                Recovery = recovery,
                Confirmed = item.Preview.Removes,
                Silent = options.Silent,
            };
            UninstallReport? report = null;
            string? error = null;
            try
            {
                report = Platform.Uninstall(request, line =>
                {
                    if (output.Count == OutputLines)
                    {
                        output.RemoveAt(0);
                    }
                    output.Add(line);
                    observer.Output(item.App.Id, line);
                });
            }
            catch (PlatformException failure)
            {
                error = failure.Message;
            }
            item.DurationMs = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            item.Output = output;

            bool? installed = null;
            string? unverified = null;
            try
            {
                installed = Platform.IsInstalled(item.App);
            }
            catch (PlatformException failure)
            {
                unverified = failure.Message;
            }
            item.Removed = installed == false;
            if (report is not null)
            {
                item.ExitCode = report.ExitCode;
                if (report.RebootRequired)
                {
                    item.Status = ItemStatus.RebootRequired;
                }
                else if (item.Removed)
                {
                    item.Status = ItemStatus.Uninstalled;
                }
                else if (unverified is not null)
                {
                    error = $"The removal could not be verified: {unverified}";
                }
                else
                {
                    error = report.ExitCode is null or 0
                        ? "The uninstaller finished, but the application is still installed"
                        : $"The uninstaller failed with exit code {report.ExitCode.Value.Text()}";
                }
            }
            else
            {
                item.Removed = false;
            }
            if (error is not null)
            {
                Log.Warn($"uninstall failed: {item.App.Id}: {error}");
                item.Status = ItemStatus.Failed;
                item.Error = error;
                Save(session, observer);
                var more = session.Items.Skip(i + 1).Any(other => other.Status == ItemStatus.Queued);
                stopped = more && observer.Failed(item.App, error) == FailureChoice.Stop;
            }
            Save(session, observer);
        }
    }

    /// <summary>Phase 4, also the entry point for resuming after a restart or an interruption. Reads only.</summary>
    public void Scan(Session session, EngineOptions options, ISessionObserver observer, CancelToken cancel)
    {
        Enter(session, Phase.ScanningLeftovers, observer);
        var others = Platform.Installed(cancel);
        var pending = session.Items.Where(item => item.Removed).ToList();
        foreach (var item in pending)
        {
            item.Status = ItemStatus.Scanning;
        }
        observer.Changed(session);

        var next = -1;
        var gate = new object();
        void Work()
        {
            while (Interlocked.Increment(ref next) is var index && index < pending.Count)
            {
                var item = pending[index];
                var request = new ScanRequest
                {
                    App = item.App,
                    Traces = item.Preview.Traces,
                    Others = others,
                    Cancel = cancel,
                };
                var found = Platform.Scan(request, progress => observer.Scanned(item.App.Id, progress));
                lock (gate)
                {
                    item.Leftovers = [.. found];
                    item.Status = ItemStatus.AwaitingReview;
                    observer.Changed(session);
                }
            }
        }
        var workers = Math.Min(Math.Clamp(options.ScanWorkers, 1, 8), pending.Count);
        var threads = new List<Thread>();
        for (var i = 1; i < workers; i++)
        {
            var thread = new Thread(Work) { IsBackground = true, Name = "removexa-scan" };
            thread.Start();
            threads.Add(thread);
        }
        if (workers > 0)
        {
            Work();
        }
        threads.ForEach(thread => thread.Join());

        // Two applications of a batch can point at the same place. The stronger claim keeps it.
        var all = new List<(SessionItem Item, Leftover Leftover)>();
        foreach (var item in session.Items)
        {
            all.AddRange(item.Leftovers.Select(leftover => (item, leftover)));
            item.Leftovers = [];
        }
        var seen = new HashSet<Location>();
        uint id = 0;
        foreach (var (item, leftover) in all.OrderByDescending(pair => pair.Leftover.Confidence))
        {
            if (seen.Add(leftover.Location))
            {
                item.Leftovers.Add(leftover with { Id = id++ });
            }
        }
        session.FreeAfter = Platform.FreeSpace();
        if (id == 0)
        {
            Finish(session, observer);
        }
        else
        {
            Enter(session, Phase.AwaitingUserReview, observer);
        }
    }

    /// <summary>Phase 6. Removes exactly the approved ids; every other leftover stays.</summary>
    public void Clean(Session session, IReadOnlySet<uint> approved, ISessionObserver observer)
    {
        if (approved.Count == 0)
        {
            Finish(session, observer);
            return;
        }
        Enter(session, Phase.Quarantining, observer);
        foreach (var item in session.Items)
        {
            // A failed uninstall still needs its files.
            if (!item.Removed)
            {
                continue;
            }
            var items = item.Leftovers
                .Where(leftover => approved.Contains(leftover.Id) && leftover.ReportOnly is null)
                .ToList();
            if (items.Count == 0)
            {
                continue;
            }
            item.Status = ItemStatus.Cleaning;
            observer.Changed(session);
            Vault.Quarantine(session.Id, item.App, items, outcome =>
            {
                session.Cleanup.Add(outcome);
                observer.Changed(session);
            });
            Save(session, observer);
        }
        Enter(session, Phase.Cleaning, observer);
        session.FreeAfter = Platform.FreeSpace();
        Finish(session, observer);
    }

    private void Finish(Session session, ISessionObserver observer)
    {
        foreach (var item in session.Items.Where(item => item.Removed))
        {
            item.Status = ItemStatus.Completed;
        }
        var outcome = session.Outcome();
        // `Failed` is for sessions that removed nothing; those never get this far except through a resume.
        Enter(session, session.Phase.CanBecome(outcome) ? outcome : Phase.PartiallyCompleted, observer);
    }

    private void Fail(Session session, string error, ISessionObserver observer)
    {
        Log.Error($"session {session.Id} failed: {error}");
        session.Error = error;
        Enter(session, Phase.Failed, observer);
    }

    private void Enter(Session session, Phase phase, ISessionObserver observer)
    {
        try
        {
            session.Advance(phase);
        }
        catch (InvalidTransitionException error)
        {
            Log.Error($"refused a state transition: {error.Message}");
            return;
        }
        Log.Info($"session {session.Id}: {phase.Label()}");
        // Before the recovery point nothing happened that would be worth keeping.
        if ((phase is not (Phase.Preparing or Phase.AnalyzingApplications) && session.Recovery is not null)
            || phase == Phase.Failed)
        {
            Save(session, observer);
        }
        else
        {
            observer.Changed(session);
        }
    }

    private void Save(Session session, ISessionObserver observer)
    {
        try
        {
            Store.Save(session);
        }
        catch (PlatformException error)
        {
            Log.Error($"the session could not be saved: {error.Message}");
        }
        observer.Changed(session);
    }

    private static string Describe(IReadOnlyList<string> names)
    {
        var text = names.Count switch
        {
            0 => "Removexa",
            1 => $"Removexa: before removing {names[0]}",
            _ => $"Removexa: before removing {names[0]} and {(names.Count - 1).Text()} more",
        };
        // Snapshot tools show one line, and Windows stores at most 256 characters.
        text = string.Concat(text.Where(c => !char.IsControl(c)));
        return text.Length > 120 ? string.Concat(text.AsSpan(0, 119), "…") : text;
    }
}
