using System.Diagnostics;

namespace Removexa.Tests.Platform;

public class CommandTests
{
    [LinuxFact]
    public void Arguments_are_never_interpreted()
    {
        var output = new SystemRunner().Query("printf", ["%s", "$(id); `id` && x"], new CancelToken());
        Assert.Equal("$(id); `id` && x", output.Stdout);
        Assert.True(output.Success);
    }

    [LinuxFact]
    public void Timeout_and_cancellation_stop_the_process()
    {
        var started = Stopwatch.StartNew();
        var runner = new SystemRunner { Timeout = TimeSpan.FromMilliseconds(50) };
        Assert.Throws<PlatformException>(() => runner.Query("sleep", ["5"], new CancelToken()));
        var cancel = new CancelToken();
        cancel.Cancel();
        var error = Assert.Throws<PlatformException>(() => new SystemRunner().Query("sleep", ["5"], cancel));
        Assert.Equal(PlatformErrorKind.Cancelled, error.Kind);
        Assert.True(started.Elapsed < TimeSpan.FromSeconds(3));
    }

    [LinuxFact]
    public void Streams_both_outputs_and_keeps_the_exit_code()
    {
        var lines = new List<string>();
        var start = Processes.Prepare("/bin/sh", ["-c", "echo one; echo two >&2; printf 'a\\rb\\n'; exit 3"]);
        var code = Processes.Stream(start, lines.Add);
        lines.Sort(StringComparer.Ordinal);
        Assert.Equal(3, code);
        Assert.Equal(["b", "one", "two"], lines);
    }

    [LinuxFact]
    public void Programs_are_only_taken_from_system_directories()
    {
        Assert.NotNull(SystemRunner.FindSystemProgram("sh"));
        Assert.Null(SystemRunner.FindSystemProgram("removexa-does-not-exist"));
        var error = Assert.Throws<PlatformException>(
            () => new SystemRunner().Query("removexa-does-not-exist", [], new CancelToken()));
        Assert.Equal(PlatformErrorKind.Missing, error.Kind);
    }

    [Fact]
    public void The_last_line_explains_an_error()
    {
        Assert.Equal("fatal", new CommandOutput(1, "out\n", "warning\nfatal\n\n").ErrorLine());
        Assert.Equal("out", new CommandOutput(1, "out\n", "").ErrorLine());
        Assert.Equal("exit code 7", new CommandOutput(7, "", "").ErrorLine());
    }

    [Fact]
    public void Recorded_answers_replace_programs_in_tests()
    {
        var runner = new FakeRunner().With("snap list x", 0, "one\ntwo\n");
        Assert.True(runner.Exists("snap"));
        Assert.False(runner.Exists("flatpak"));
        var lines = new List<string>();
        Assert.Equal(0, runner.Run("snap", ["list", "x"], lines.Add));
        Assert.Equal(["one", "two"], lines);
        Assert.Throws<PlatformException>(() => runner.Query("snap", ["remove", "x"], new CancelToken()));
        Assert.Equal(["snap list x", "snap remove x"], runner.Calls);
    }
}
