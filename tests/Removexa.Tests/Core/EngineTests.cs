// Orchestration with mocks: nothing in here touches the real system.

namespace Removexa.Tests.Core;

public class EngineTests
{
    private sealed class Mock : IPlatform, IRecoveryGate, IVault, ISessionStore, ISessionObserver
    {
        public List<string> Calls { get; } = [];
        public HashSet<string> Installed { get; } = [];

        /// <summary>Exits with 0 but removes nothing.</summary>
        public string? Liar { get; init; }

        public string? Failing { get; init; }
        public string? Reboot { get; init; }
        public RecoveryException? RecoveryError { get; set; }
        public bool StoreFails { get; init; }
        public bool StopOnFailure { get; init; }
        public bool Reuse { get; init; }

        private void Record(string call)
        {
            lock (Calls)
            {
                Calls.Add(call);
            }
        }

        public Preview Analyze(Application app, CancelToken cancel) => new() { Removes = [app.PackageId] };

        public void CloseProcess(RunningProcess process)
        {
        }

        public UninstallReport Uninstall(UninstallRequest request, Action<string> output)
        {
            var id = request.App.PackageId;
            Record($"uninstall {id}");
            output("working");
            if (Failing == id)
            {
                throw new PlatformException(PlatformErrorKind.Locked, "db.lck");
            }
            if (Liar != id)
            {
                Installed.Remove(id);
            }
            return new UninstallReport(0, Reboot == id);
        }

        public bool IsInstalled(Application app) => Installed.Contains(app.PackageId);

        public void Discover(CancelToken cancel, Action<Discovered> report)
        {
        }

        public IReadOnlyList<Leftover> Scan(ScanRequest request, Action<ScanProgress> progress)
        {
            Record($"scan {request.App.PackageId}");
            var number = (uint)request.App.PackageId.Length * 10;
            // Both applications of a batch also report one shared location.
            return
            [
                Samples.Leftover(number, request.App.Id, Confidence.High),
                Samples.Leftover(999, request.App.Id, Confidence.Low),
            ];
        }

        public long? FreeSpace() => 1000;

        public IReadOnlyList<ProviderStatus> Statuses() => [];

        public RecoveryPoint Create(string description)
        {
            Record("recovery");
            if (RecoveryError is { } error)
            {
                RecoveryError = null;
                throw error;
            }
            return Point();
        }

        public void Quarantine(string session, Application app, IReadOnlyList<Leftover> items, Action<CleanupOutcome> done)
        {
            foreach (var item in items)
            {
                Record($"quarantine {app.PackageId} {item.Id}");
                done(new CleanupOutcome(item.Id, item.Size ?? 0, null));
            }
        }

        public void Save(Session session)
        {
            if (StoreFails)
            {
                throw PlatformException.Other("disk full");
            }
        }

        public void Changed(Session session)
        {
        }

        public FailureChoice Failed(Application app, string error)
        {
            Record($"ask {app.PackageId}");
            return StopOnFailure ? FailureChoice.Stop : FailureChoice.Skip;
        }

        public bool ReuseRecoveryPoint(RecoveryPoint existing) => Reuse;
    }

    private static RecoveryPoint Point() => new()
    {
        Reference = new RecoveryRef(RecoveryKind.Snapper, "7"),
        CreatedAt = 1,
        Coverage = ["/"],
    };

    private static Application App(string id)
    {
        var app = Samples.App(id);
        app.Method = new UninstallMethod.Snap(id);
        return app;
    }

    private static (Mock Mock, Engine Engine, Session Session) Run(Mock mock, params string[] ids)
    {
        mock.Installed.UnionWith(ids);
        var engine = new Engine(mock, mock, mock, mock);
        var cancel = new CancelToken();
        var session = engine.Prepare(ids.Select(App), mock, cancel);
        engine.Execute(session, new EngineOptions { ScanWorkers = 1 }, mock, cancel);
        return (mock, engine, session);
    }

    [Fact]
    public void One_recovery_point_comes_before_every_uninstall()
    {
        var (mock, _, session) = Run(new Mock(), "a", "bb");
        Assert.Equal(["recovery", "uninstall a", "uninstall bb", "scan a", "scan bb"], mock.Calls);
        Assert.Equal(Phase.AwaitingUserReview, session.Phase);
        Assert.Equal(2, session.RemovedCount);
        // The shared location is reported once and ids are unique.
        Assert.Equal(3, session.Leftovers().Count());
        Assert.Equal(3, session.Leftovers().Select(leftover => leftover.Id).Distinct().Count());
    }

    [Fact]
    public void A_failed_recovery_point_blocks_the_uninstall()
    {
        var (mock, _, session) = Run(new Mock { RecoveryError = new RecoveryException(RecoveryErrorKind.Denied) }, "a");
        Assert.Equal(["recovery"], mock.Calls);
        Assert.Equal(Phase.Failed, session.Phase);
        Assert.NotNull(session.Error);
    }

    [Fact]
    public void An_existing_point_is_used_only_with_approval()
    {
        static RecoveryException Throttled() => new(RecoveryErrorKind.Throttled, existing: Point());
        var (_, _, refused) = Run(new Mock { RecoveryError = Throttled() }, "a");
        Assert.Equal(Phase.Failed, refused.Phase);
        var (_, _, approved) = Run(new Mock { RecoveryError = Throttled(), Reuse = true }, "a");
        Assert.Equal(Phase.AwaitingUserReview, approved.Phase);
        Assert.True(approved.Recovery!.Reused);
    }

    [Fact]
    public void Nothing_runs_when_the_session_cannot_be_saved()
    {
        var (mock, _, session) = Run(new Mock { StoreFails = true }, "a");
        Assert.Empty(mock.Calls);
        Assert.Equal(Phase.Failed, session.Phase);
    }

    [Fact]
    public void Exit_code_zero_is_not_proof_of_removal()
    {
        var (mock, _, session) = Run(new Mock { Liar = "a" }, "a");
        Assert.Equal(Phase.Failed, session.Phase);
        Assert.Equal(ItemStatus.Failed, session.Items[0].Status);
        Assert.DoesNotContain(mock.Calls, call => call.StartsWith("scan", StringComparison.Ordinal));
    }

    [Fact]
    public void Failure_can_skip_or_stop_the_batch()
    {
        var (mock, _, session) = Run(new Mock { Failing = "a" }, "a", "bb");
        Assert.Contains("uninstall bb", mock.Calls);
        Assert.Equal(1, session.RemovedCount);

        (mock, _, session) = Run(new Mock { Failing = "a", StopOnFailure = true }, "a", "bb");
        Assert.DoesNotContain("uninstall bb", mock.Calls);
        Assert.Equal(ItemStatus.Skipped, session.Items[1].Status);
        Assert.Equal(Phase.Failed, session.Phase);
    }

    [Fact]
    public void Only_approved_leftovers_are_removed()
    {
        var (mock, engine, session) = Run(new Mock(), "a", "bb");
        var approved = session.Leftovers().Where(l => l.IsRecommended).Select(l => l.Id).Take(1).ToHashSet();
        engine.Clean(session, approved, mock);
        Assert.Single(mock.Calls, call => call.StartsWith("quarantine", StringComparison.Ordinal));
        Assert.Equal((1, 2), session.LeftoverCounts());
        Assert.Equal(Phase.Completed, session.Phase);
    }

    [Fact]
    public void Keeping_everything_completes_without_touching_the_vault()
    {
        var (mock, engine, session) = Run(new Mock(), "a");
        engine.Clean(session, new HashSet<uint>(), mock);
        Assert.DoesNotContain(mock.Calls, call => call.StartsWith("quarantine", StringComparison.Ordinal));
        Assert.Equal(Phase.Completed, session.Phase);
    }

    [Fact]
    public void A_failed_uninstall_keeps_its_leftovers_even_when_approved()
    {
        var (mock, engine, session) = Run(new Mock(), "a", "bb");
        session.Items[0].Removed = false;
        engine.Clean(session, session.Leftovers().Select(l => l.Id).ToHashSet(), mock);
        Assert.DoesNotContain(mock.Calls, call => call.StartsWith("quarantine a", StringComparison.Ordinal));
        Assert.Equal(Phase.PartiallyCompleted, session.Phase);
    }

    [Fact]
    public void A_restart_keeps_the_session_for_a_later_scan()
    {
        var (mock, engine, session) = Run(new Mock { Reboot = "a" }, "a");
        Assert.Equal(Phase.RebootRequired, session.Phase);
        Assert.DoesNotContain(mock.Calls, call => call.StartsWith("scan", StringComparison.Ordinal));
        session.Reconcile(_ => false);
        engine.Scan(session, new EngineOptions(), mock, new CancelToken());
        Assert.Equal(Phase.AwaitingUserReview, session.Phase);
    }

    [Fact]
    public void Protected_and_unsupported_applications_never_reach_the_uninstaller()
    {
        var mock = new Mock();
        var engine = new Engine(mock, mock, mock, mock);
        var guarded = App("kernel");
        guarded.Protected = "Required by the operating system";
        var unknown = Samples.App("x", PackageSource.Manual, Scope.User);
        var cancel = new CancelToken();
        var session = engine.Prepare([guarded, unknown], mock, cancel);
        Assert.All(session.Items, item => Assert.True(item.Status == ItemStatus.Skipped && item.Error is not null));
        engine.Execute(session, new EngineOptions(), mock, cancel);
        Assert.Empty(mock.Calls);
        Assert.Equal(Phase.Failed, session.Phase);
    }

    [Fact]
    public void Scans_run_on_several_threads_and_keep_every_result()
    {
        var mock = new Mock();
        var ids = Enumerable.Range(0, 12).Select(i => new string('a', i + 1)).ToArray();
        mock.Installed.UnionWith(ids);
        var engine = new Engine(mock, mock, mock, mock);
        var session = engine.Prepare(ids.Select(App), mock, new CancelToken());
        engine.Execute(session, new EngineOptions { ScanWorkers = 4 }, mock, new CancelToken());
        Assert.Equal(Phase.AwaitingUserReview, session.Phase);
        // One own leftover each, plus the location that all of them share.
        Assert.Equal(13, session.Leftovers().Count());
        Assert.All(session.Items, item => Assert.Equal(ItemStatus.AwaitingReview, item.Status));
    }
}
