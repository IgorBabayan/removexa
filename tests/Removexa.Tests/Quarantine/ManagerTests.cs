using Removexa.Quarantine;
using Removexa.Recovery;

namespace Removexa.Tests.Quarantine;

public class ManagerTests
{
    /// <summary>Accepts only the first item and then dies.</summary>
    private sealed class Helper : IElevated
    {
        public string? Unavailable() => null;

        public Reply Call(Request request, Action<HelperEvent> onEvent)
        {
            if (request is not Request.Quarantine quarantine)
            {
                return new Reply.Finished();
            }
            var item = quarantine.Items[0];
            var entry = new QuarantineEntry
            {
                Session = quarantine.Session,
                Item = item.Id,
                App = quarantine.App,
                AppName = quarantine.AppName,
                Origin = item.Location,
                Size = 5,
                StoredAt = 1,
                System = true,
                Backup = "/var/lib/removexa",
            };
            onEvent(new HelperEvent.Item(new CleanupOutcome(item.Id, 5, null), entry));
            throw new FailureException(FailureKind.Other, "connection lost");
        }
    }

    [LinuxFact]
    public void Nested_and_system_items_and_expiry()
    {
        using var temp = new TempDir();
        var dirs = temp.Dirs(home: "", systemRoot: "root");
        var parent = temp.Dir(".config/x");
        temp.Write(".config/x/Cache/f", "123");
        temp.Write(".config/x/f", "12345");
        var store = new Store(temp.Path(".local/share/removexa/quarantine"), dirs, system: false);
        var quarantine = new QuarantineManager(store, new Helper());
        var app = new Application(PackageSource.Snap, Scope.User, "x", "X");
        Leftover[] items =
        [
            Samples.PathLeftover(1, parent),
            Samples.PathLeftover(2, Path.Combine(parent, "Cache")),
            Samples.PathLeftover(3, "/opt/x", needsElevation: true),
            Samples.PathLeftover(4, "/opt/y", needsElevation: true),
        ];
        var outcomes = new List<CleanupOutcome>();
        quarantine.Quarantine("1-a", app, items, outcomes.Add);
        outcomes.Sort((a, b) => a.Leftover.CompareTo(b.Leftover));
        // The parent does not count what was stored on its own.
        Assert.Equal([5, 3, 5, 0], outcomes.Select(outcome => outcome.Size));
        Assert.All(outcomes.Take(3), outcome => Assert.Null(outcome.Error));
        Assert.Equal("connection lost", outcomes[3].Error);
        Assert.Equal(3, quarantine.List().Count);

        Assert.Equal(0, quarantine.Expire(30));
        Assert.Equal(3, quarantine.List().Count);
        var system = quarantine.List().Single(entry => entry.System);
        quarantine.Purge(system);
        Assert.Equal(2, quarantine.List().Count);

        // Everything of the user is older than a retention of zero days once a second has passed.
        Thread.Sleep(1100);
        Assert.Equal(8, quarantine.Expire(0));
        Assert.Empty(quarantine.List());
    }
}

public class RecoveryServiceTests
{
    private sealed class Provider(RecoveryKind kind, bool ready, long free) : IRecoveryProvider
    {
        public ProviderStatus Status() => new()
        {
            Kind = kind,
            Installed = true,
            Ready = ready,
            Detail = "detail",
            NeedsElevation = true,
            FreeSpace = free,
        };

        public RecoveryPoint Create(string description) =>
            throw new InvalidOperationException("the unprivileged side never creates points itself");

        public IReadOnlyList<RecoveryPoint> List() => [];
    }

    private sealed class Helper(string? unavailable, bool lying = false) : IElevated
    {
        public string? Unavailable() => unavailable;

        public Reply Call(Request request, Action<HelperEvent> onEvent) => request switch
        {
            Request.CreateRecoveryPoint create when !lying => new Reply.Point(new RecoveryPoint
            {
                Reference = new RecoveryRef(create.Recovery, "5"),
                Description = create.Description,
                CreatedAt = 1,
            }),
            Request.ListRecoveryPoints => throw new FailureException(FailureKind.Denied),
            _ => new Reply.Finished(),
        };
    }

    private static RecoveryErrorKind Kind(Action action) => Assert.Throws<RecoveryException>(action).Kind;

    [Fact]
    public void Uses_the_first_ready_or_exactly_the_preferred_provider()
    {
        var recovery = new RecoveryService(
            [new Provider(RecoveryKind.Snapper, false, long.MaxValue), new Provider(RecoveryKind.Timeshift, true, long.MaxValue)],
            new Helper(null));
        Assert.Equal(RecoveryKind.Timeshift, recovery.Create("x").Reference.Kind);
        recovery.Prefer(RecoveryKind.Snapper);
        Assert.Equal(RecoveryErrorKind.NotConfigured, Kind(() => recovery.Create("x")));
        recovery.Prefer(null);
        Assert.Equal(RecoveryKind.Timeshift, recovery.Choose(recovery.Statuses())!.Kind);
    }

    [Fact]
    public void Missing_helper_and_full_disk_block()
    {
        var portable = new RecoveryService([new Provider(RecoveryKind.Btrfs, true, long.MaxValue)], new Helper("portable"));
        Assert.Contains("portable", Assert.Throws<RecoveryException>(() => portable.Create("x")).Message);
        Assert.False(portable.Statuses()[0].Ready);
        var full = new RecoveryService([new Provider(RecoveryKind.Btrfs, true, 5)], new Helper(null));
        Assert.Equal(RecoveryErrorKind.NoSpace, Kind(() => full.Create("x")));
    }

    [Fact]
    public void A_helper_that_names_no_point_is_not_believed_and_refusals_keep_their_meaning()
    {
        var recovery = new RecoveryService([new Provider(RecoveryKind.Btrfs, true, long.MaxValue)], new Helper(null, lying: true));
        Assert.Equal(RecoveryErrorKind.Unverified, Kind(() => recovery.Create("x")));
        Assert.Equal(RecoveryErrorKind.Denied, Kind(() => recovery.List(RecoveryKind.Btrfs)));
    }
}
