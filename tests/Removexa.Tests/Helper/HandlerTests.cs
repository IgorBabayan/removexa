using Removexa.Helper;
using Removexa.Quarantine;

namespace Removexa.Tests.Helper;

public sealed class HandlerTests : IDisposable
{
    private sealed class Provider : IRecoveryProvider
    {
        public ProviderStatus Status() => new()
        {
            Kind = RecoveryKind.Snapper,
            Installed = true,
            Ready = true,
            NeedsElevation = true,
        };

        public RecoveryPoint Create(string description) => new()
        {
            Reference = new RecoveryRef(RecoveryKind.Snapper, "7"),
            Description = description,
            CreatedAt = 1,
        };

        public IReadOnlyList<RecoveryPoint> List() => [Create("x")];
    }

    private sealed class Backend(List<string> calls) : IBackend
    {
        public bool Accepts(UninstallMethod method) => method is UninstallMethod.Apt;

        public UninstallReport Remove(UninstallMethod method, IReadOnlyList<string> confirmed, Action<string> line)
        {
            calls.Add(method.Summary());
            line("Removing");
            return new UninstallReport(0);
        }

        public string? Owner(string path) => path.EndsWith("owned", StringComparison.Ordinal) ? "other" : null;
    }

    private readonly TempDir _temp = new();
    private readonly List<string> _calls = [];
    private readonly Handler _handler;

    public HandlerTests()
    {
        var store = new Store(_temp.Path("var/lib/removexa/quarantine"), _temp.Dirs(home: "root"), system: true);
        _handler = new Handler(new HelperSystem([new Provider()], store, new Backend(_calls)));
    }

    public void Dispose() => _temp.Dispose();

    private static Request Remove(UninstallMethod method, string point) =>
        new Request.RemovePackage(method, ["vlc"], new RecoveryRef(RecoveryKind.Snapper, point));

    private FailureKind Kind(Request request) =>
        Assert.Throws<FailureException>(() => _handler.Handle(request, _ => { })).Failure.Kind;

    [Fact]
    public void Removal_needs_an_existing_recovery_point()
    {
        Assert.Equal(FailureKind.Unverified, Kind(Remove(new UninstallMethod.Apt("vlc"), "6")));
        Assert.Empty(_calls);
        var output = new List<HelperEvent>();
        var reply = _handler.Handle(Remove(new UninstallMethod.Apt("vlc"), "7"), output.Add);
        Assert.Equal(new Reply.Uninstalled(0, false), reply);
        Assert.Single(_calls);
        Assert.Equal("Removing", Assert.IsType<HelperEvent.Output>(Assert.Single(output)).Line);
    }

    [Fact]
    public void Foreign_methods_and_odd_descriptions_are_refused()
    {
        Assert.Equal(FailureKind.Refused, Kind(Remove(new UninstallMethod.Registered("evil.exe", null), "7")));
        Assert.All(
            new[] { "--delete", "a\nb", new string('x', 601) },
            description => Assert.Equal(FailureKind.Refused, Kind(new Request.CreateRecoveryPoint(RecoveryKind.Snapper, description))));
        Assert.Equal(FailureKind.Refused, Kind(new Request.ListRecoveryPoints(RecoveryKind.SystemRestore)));
        var point = Assert.IsType<Reply.Point>(_handler.Handle(new Request.CreateRecoveryPoint(RecoveryKind.Snapper, "before"), _ => { }));
        Assert.Equal("before", point.Value.Description);
        Assert.Single(Assert.IsType<Reply.Points>(_handler.Handle(new Request.ListRecoveryPoints(RecoveryKind.Snapper), _ => { })).Values);
    }

    [LinuxFact]
    public void Quarantine_checks_every_item_on_its_own()
    {
        var app = AppId.Create(PackageSource.Apt, Scope.System, "vlc");
        Leftover Item(uint id, string path) =>
            Samples.PathLeftover(id, _temp.Dir(path), needsElevation: true) with { App = app, Category = Category.Data };

        Leftover[] items =
        [
            Item(1, "opt/vlc"),
            Item(2, "opt/owned"),
            Item(3, "usr/lib/vlc"),
            Item(4, "etc/pam.d/vlc"),
            Item(5, "root/.ssh/vlc"),
        ];
        var results = new List<bool>();
        var entries = new List<QuarantineEntry?>();
        _handler.Handle(new Request.Quarantine("1-a", app, "VLC", items), message =>
        {
            if (message is HelperEvent.Item item)
            {
                results.Add(item.Outcome.Succeeded);
                entries.Add(item.Entry);
            }
        });
        Assert.Equal([true, false, false, false, false], results);
        Assert.True(entries[0] is { System: true, AppName: "VLC" });
        Assert.False(Directory.Exists(_temp.Path("opt/vlc")));
        Assert.True(Directory.Exists(_temp.Path("root/.ssh/vlc")));

        _handler.Handle(new Request.Restore("1-a", 1, false), _ => { });
        Assert.True(Directory.Exists(_temp.Path("opt/vlc")));
        Assert.Equal(FailureKind.Refused, Kind(new Request.Purge("../../etc", 1)));
    }

    [Fact]
    public void Only_pipes_that_removexa_made_are_accepted()
    {
        Assert.Equal("removexa-12-1700000000-00ab12cd", WindowsSystem.PipeName(["--pipe", @"\\.\pipe\removexa-12-1700000000-00ab12cd"]));
        Assert.Null(WindowsSystem.PipeName(["--pipe", @"\\.\pipe\other-12"]));
        Assert.Null(WindowsSystem.PipeName(["--pipe", @"\\.\pipe\removexa-..\x"]));
        Assert.Null(WindowsSystem.PipeName(["--pipe", @"\\server\pipe\removexa-12"]));
        Assert.Null(WindowsSystem.PipeName(["--pipe"]));
        Assert.Null(WindowsSystem.PipeName([]));
        Assert.Null(WindowsSystem.PipeName(["--pipe", @"\\.\pipe\removexa-12", "extra"]));
    }
}
