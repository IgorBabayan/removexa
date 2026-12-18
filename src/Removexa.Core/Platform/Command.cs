// Subprocesses without a shell. Arguments are always separate values, programs come from trusted directories only,
// and output is read in the C locale because it is parsed.

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using Removexa.Core;

namespace Removexa.Platform;

public sealed record CommandOutput(int? Code, string Stdout, string Stderr)
{
    public static readonly CommandOutput Empty = new(null, string.Empty, string.Empty);

    public bool Success => Code == 0;

    /// <summary>The most useful line of an error message.</summary>
    public string ErrorLine()
    {
        static string? Last(string text) =>
            text.Split('\n').Select(line => line.Trim()).LastOrDefault(line => line.Length > 0);

        return Last(Stderr) ?? Last(Stdout) ?? (Code is { } code ? $"exit code {code.Text()}" : "stopped by a signal");
    }
}

/// <summary>Runs system programs. Tests replace it with recorded output.</summary>
public interface IRunner
{
    bool Exists(string program);

    /// <summary>For queries: short, quiet and cancellable.</summary>
    CommandOutput Query(string program, IReadOnlyList<string> arguments, CancelToken cancel);

    /// <summary>For changes: streams every line and is never interrupted.</summary>
    int? Run(string program, IReadOnlyList<string> arguments, Action<string> line);
}

public sealed class SystemRunner : IRunner
{
    private static readonly string[] Trusted = ["/usr/bin", "/usr/sbin", "/bin", "/sbin"];

    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Finds a system program. <c>$PATH</c> is ignored on purpose: the user can change it, and the helper runs as root.</summary>
    public static string? FindSystemProgram(string name) =>
        Trusted.Select(directory => Path.Combine(directory, name)).FirstOrDefault(File.Exists);

    private static ProcessStartInfo Command(string program, IReadOnlyList<string> arguments)
    {
        var path = FindSystemProgram(program) ?? throw new PlatformException(PlatformErrorKind.Missing, program);
        var start = Processes.Prepare(path, arguments);
        start.Environment["LC_ALL"] = "C";
        start.Environment["LANG"] = "C";
        start.Environment["DEBIAN_FRONTEND"] = "noninteractive";
        return start;
    }

    public bool Exists(string program) => FindSystemProgram(program) is not null;

    public CommandOutput Query(string program, IReadOnlyList<string> arguments, CancelToken cancel) =>
        Processes.Capture(Command(program, arguments), Timeout, cancel);

    public int? Run(string program, IReadOnlyList<string> arguments, Action<string> line) =>
        Processes.Stream(Command(program, arguments), line);
}

public static class Processes
{
    /// <summary>A start without a shell and without a console window.</summary>
    public static ProcessStartInfo Prepare(string program, IEnumerable<string> arguments)
    {
        var start = new ProcessStartInfo(program)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }
        return start;
    }

    private static Process Start(ProcessStartInfo start)
    {
        try
        {
            var process = Process.Start(start) ?? throw new IOException("no process was created");
            // Programs that ask a question get the end of the input instead of waiting forever.
            process.StandardInput.Close();
            return process;
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException
            or InvalidOperationException)
        {
            throw PlatformException.Io("Could not start a program", error);
        }
    }

    /// <summary>Collects the output; stops the process on timeout or cancellation.</summary>
    public static CommandOutput Capture(ProcessStartInfo start, TimeSpan timeout, CancelToken cancel)
    {
        using var process = Start(start);
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        var deadline = Stopwatch.GetTimestamp() + (long)(timeout.TotalSeconds * Stopwatch.Frequency);
        var pause = 1;
        while (!process.WaitForExit(pause))
        {
            if (cancel.IsCancelled || Stopwatch.GetTimestamp() > deadline)
            {
                try
                {
                    process.Kill();
                    process.WaitForExit();
                }
                catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                }
                throw cancel.IsCancelled
                    ? new PlatformException(PlatformErrorKind.Cancelled)
                    : PlatformException.Other("A system program did not answer in time");
            }
            pause = Math.Min(pause * 2, 25);
        }
        // The exit is known; this only waits for the end of both streams.
        process.WaitForExit();
        return new CommandOutput(process.ExitCode, stdout.GetAwaiter().GetResult(), stderr.GetAwaiter().GetResult());
    }

    /// <summary>Passes on every line of both streams and waits for the process to end on its own.</summary>
    public static int? Stream(ProcessStartInfo start, Action<string> line)
    {
        using var process = Start(start);
        using var lines = new BlockingCollection<string>();
        var readers = new[] { process.StandardOutput, process.StandardError }
            .Select(stream => Task.Run(() => Forward(stream, lines)))
            .ToArray();
        _ = Task.WhenAll(readers).ContinueWith(_ => lines.CompleteAdding(), TaskScheduler.Default);
        foreach (var text in lines.GetConsumingEnumerable())
        {
            line(text);
        }
        process.WaitForExit();
        return process.ExitCode;
    }

    private static void Forward(StreamReader stream, BlockingCollection<string> lines)
    {
        var buffer = new char[4096];
        var current = new StringBuilder();
        void Emit()
        {
            // Progress bars redraw one line with carriage returns; only the last state matters.
            var text = current.ToString().TrimEnd();
            current.Clear();
            var start = text.LastIndexOf('\r');
            text = start >= 0 ? text[(start + 1)..] : text;
            if (text.Length > 0)
            {
                lines.Add(text);
            }
        }

        try
        {
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                foreach (var c in buffer.AsSpan(0, read))
                {
                    if (c == '\n')
                    {
                        Emit();
                    }
                    else
                    {
                        current.Append(c);
                    }
                }
            }
            Emit();
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException or InvalidOperationException)
        {
        }
    }
}

/// <summary>Recorded output for tests, keyed by the whole command line.</summary>
public sealed class FakeRunner : IRunner
{
    public Dictionary<string, CommandOutput> Answers { get; } = [];

    public List<string> Calls { get; } = [];

    public FakeRunner With(string command, int code, string stdout, string stderr = "")
    {
        Answers[command] = new CommandOutput(code, stdout, stderr);
        return this;
    }

    private CommandOutput Answer(string program, IReadOnlyList<string> arguments)
    {
        var line = string.Join(' ', arguments.Prepend(program));
        lock (Calls)
        {
            Calls.Add(line);
        }
        return Answers.TryGetValue(line, out var answer)
            ? answer
            : throw PlatformException.Other($"unexpected command: {line}");
    }

    public bool Exists(string program) => Answers.Keys.Any(line => line.Split(' ')[0] == program);

    public CommandOutput Query(string program, IReadOnlyList<string> arguments, CancelToken cancel) =>
        Answer(program, arguments);

    public int? Run(string program, IReadOnlyList<string> arguments, Action<string> line)
    {
        var output = Answer(program, arguments);
        foreach (var text in output.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            line(text);
        }
        return output.Code;
    }
}
