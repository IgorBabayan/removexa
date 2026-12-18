using System.Text;

namespace Removexa.Tests.Platform;

public class IpcTests
{
    private static MessageReader Reader(string text, int limit = 16 * 1024 * 1024) =>
        new(new MemoryStream(Encoding.UTF8.GetBytes(text)), limit);

    [Fact]
    public void Messages_round_trip()
    {
        var buffer = new MemoryStream();
        Ipc.Write(buffer, new Envelope(Ipc.Protocol, new Request.ListRecoveryPoints(RecoveryKind.Snapper)), CoreJson.Default.Envelope);
        Ipc.Write(buffer, new Envelope(Ipc.Protocol, new Request.Purge("1-a", 4)), CoreJson.Default.Envelope);
        buffer.Position = 0;
        var reader = new MessageReader(buffer);
        var first = reader.Read(CoreJson.Default.Envelope)!;
        Assert.Equal(Ipc.Protocol, first.Protocol);
        Assert.Equal(new Request.ListRecoveryPoints(RecoveryKind.Snapper), first.Request);
        Assert.Equal(new Request.Purge("1-a", 4), reader.Read(CoreJson.Default.Envelope)!.Request);
        Assert.Null(reader.Read(CoreJson.Default.Envelope));
    }

    [Fact]
    public void Every_request_keeps_its_content()
    {
        var app = AppId.Create(PackageSource.Apt, Scope.System, "vlc");
        Request[] requests =
        [
            new Request.CreateRecoveryPoint(RecoveryKind.Timeshift, "before"),
            new Request.RemovePackage(new UninstallMethod.Apt("vlc"), ["vlc", "vlc-data"], new RecoveryRef(RecoveryKind.Snapper, "7")),
            new Request.Restore("1-a", 2, true),
        ];
        foreach (var request in requests)
        {
            var buffer = new MemoryStream();
            Ipc.Write(buffer, new Envelope(Ipc.Protocol, request), CoreJson.Default.Envelope);
            buffer.Position = 0;
            var read = new MessageReader(buffer).Read(CoreJson.Default.Envelope)!.Request;
            if (request is Request.RemovePackage sent)
            {
                var received = Assert.IsType<Request.RemovePackage>(read);
                Assert.Equal(sent.Method, received.Method);
                Assert.Equal(sent.Confirmed, received.Confirmed);
                Assert.Equal(sent.Recovery, received.Recovery);
            }
            else
            {
                Assert.Equal(request, read);
            }
        }
        var quarantine = new MemoryStream();
        var item = Samples.Leftover(5, app, Confidence.High) with { Stamp = new Stamp(1, 2, true) };
        Ipc.Write(quarantine, new Envelope(Ipc.Protocol, new Request.Quarantine("1-a", app, "VLC", [item])), CoreJson.Default.Envelope);
        quarantine.Position = 0;
        var back = Assert.IsType<Request.Quarantine>(new MessageReader(quarantine).Read(CoreJson.Default.Envelope)!.Request);
        Assert.Equal(item.Location, back.Items[0].Location);
        Assert.Equal(item.Stamp, back.Items[0].Stamp);
        Assert.Equal(app, back.App);
    }

    [Fact]
    public void Unknown_requests_do_not_parse()
    {
        var text = """{"protocol":1,"request":{"kind":"shell","command":"rm -rf /"}}""";
        Assert.Throws<IOException>(() => Reader(text).Read(CoreJson.Default.Envelope));
        Assert.Throws<IOException>(() => Reader("""{"protocol":1,"request":{"command":"x"}}""").Read(CoreJson.Default.Envelope));
        Assert.Throws<IOException>(() => Reader("not json\n").Read(CoreJson.Default.Envelope));
    }

    [Fact]
    public void Oversized_messages_are_an_error_not_an_allocation()
    {
        var line = "\"" + new string('x', 5000) + "\"";
        Assert.Throws<IOException>(() => Reader(line, limit: 1000).Read(CoreJson.Default.Envelope));
    }

    [Fact]
    public void A_helper_that_dies_is_an_error()
    {
        var failure = Assert.Throws<FailureException>(() => Ipc.ReadReply(Reader(string.Empty), _ => { }));
        Assert.Equal(FailureKind.Other, failure.Failure.Kind);
    }

    [Fact]
    public void Events_arrive_before_the_answer_and_failures_keep_their_meaning()
    {
        var buffer = new MemoryStream();
        Ipc.Write(buffer, new HelperEvent.Output("Removing vlc"), CoreJson.Default.HelperEvent);
        Ipc.Write(buffer, new HelperEvent.Item(new CleanupOutcome(1, 5, null), null), CoreJson.Default.HelperEvent);
        Ipc.Write(buffer, new HelperEvent.Done(new Reply.Uninstalled(0, true), null), CoreJson.Default.HelperEvent);
        Ipc.Write(buffer, new HelperEvent.Done(null, new Failure(FailureKind.Locked, "db.lck")), CoreJson.Default.HelperEvent);
        buffer.Position = 0;
        var reader = new MessageReader(buffer);
        var events = new List<HelperEvent>();
        var report = Ipc.ReadReply(reader, events.Add).IntoReport();
        Assert.Equal(new UninstallReport(0, true), report);
        Assert.Equal(2, events.Count);
        Assert.Equal("Removing vlc", Assert.IsType<HelperEvent.Output>(events[0]).Line);

        var failure = Assert.Throws<FailureException>(() => Ipc.ReadReply(reader, events.Add));
        Assert.Equal(PlatformErrorKind.Locked, failure.Failure.ToPlatform().Kind);
        Assert.Equal("The package manager is busy: db.lck", failure.Message);
    }

    [Fact]
    public void Errors_translate_in_both_directions()
    {
        var existing = new RecoveryPoint { Reference = new RecoveryRef(RecoveryKind.SystemRestore, "9") };
        var throttled = Failure.From(new RecoveryException(RecoveryErrorKind.Throttled, existing: existing));
        Assert.Equal(existing, throttled.ToRecovery().Existing);
        Assert.Equal(RecoveryErrorKind.Denied, new Failure(FailureKind.Denied).ToRecovery().Kind);
        Assert.Equal(PlatformErrorKind.PlanChanged, Failure.From(new PlatformException(PlatformErrorKind.PlanChanged, "x")).ToPlatform().Kind);
        Assert.Equal("The helper refused the request: no", Failure.Refused("no").ToPlatform().Message);
    }

    [LinuxFact]
    public void Files_that_others_can_change_are_not_trusted()
    {
        using var temp = new TempDir();
        // The temporary directory is world-writable.
        Assert.False(PolkitHelper.IsRootControlled(temp.Write("helper", "")));
        Assert.True(!File.Exists("/usr/bin/env") || PolkitHelper.IsRootControlled(Dirs.Canonical("/usr/bin/env")));
    }
}
