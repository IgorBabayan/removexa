// Starts the helper through UAC. An elevated process cannot inherit our standard streams, so both sides talk over a
// named pipe that only accepts the process we started.

using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.Versioning;
using Removexa.Core;

namespace Removexa.Platform;

[SupportedOSPlatform("windows")]
public sealed class UacHelper : IElevated
{
    public const string PipePrefix = @"\\.\pipe\";
    public const string PipeName = "removexa-";

    private readonly string _helper;

    /// <summary>Directories that only administrators can change.</summary>
    private readonly IReadOnlyList<string> _protected;

    /// <summary>The helper lies next to the running program.</summary>
    public UacHelper(IReadOnlyList<string> programFiles)
    {
        _helper = Path.Combine(AppContext.BaseDirectory, "removexa-helper.exe");
        _protected = programFiles;
    }

    public string? Unavailable()
    {
        if (!File.Exists(_helper))
        {
            return "The privileged helper is missing. Reinstall Removexa";
        }
        // Anywhere else, any program of this user could replace the helper and wait for your UAC approval.
        return _protected.Any(directory => Paths.StartsWith(_helper, directory))
            ? null
            : "This is a portable copy outside Program Files, so its helper cannot be trusted with administrator "
                + "rights. Use the installer to enable removals";
    }

    public Reply Call(Request request, Action<HelperEvent> onEvent)
    {
        if (Unavailable() is { } reason)
        {
            throw new FailureException(Failure.Refused(reason));
        }
        static FailureException Failed(Exception error) =>
            new(FailureKind.Other, $"The helper could not be started: {error.Message}");

        var name = $"{PipeName}{Environment.ProcessId.Text()}-{Util.NewId()}";
        NamedPipeServerStream pipe;
        try
        {
            pipe = new NamedPipeServerStream(
                name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 1 << 16, 1 << 16);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw Failed(error);
        }
        using (pipe)
        {
            var start = new ProcessStartInfo(_helper)
            {
                UseShellExecute = true,
                Verb = "runas",
                Arguments = $"--pipe {PipePrefix}{name}",
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            Process process;
            try
            {
                process = Process.Start(start) ?? throw new IOException("no process was created");
            }
            catch (Win32Exception error)
            {
                const int Cancelled = 1223;
                throw error.NativeErrorCode == Cancelled ? new FailureException(FailureKind.Denied) : Failed(error);
            }
            catch (IOException error)
            {
                throw Failed(error);
            }
            using (process)
            {
                // Should the helper die before it connects, the wait for it ends too.
                using var gone = new CancellationTokenSource();
                var connected = pipe.WaitForConnectionAsync(gone.Token);
                var exited = process.WaitForExitAsync();
                if (Task.WhenAny(connected, exited).GetAwaiter().GetResult() != connected)
                {
                    gone.Cancel();
                }
                try
                {
                    connected.GetAwaiter().GetResult();
                }
                catch (Exception error) when (error is OperationCanceledException or IOException)
                {
                    throw new FailureException(FailureKind.Other, "The helper ended before it was ready");
                }
                if (Win32.PipeClient(pipe.SafePipeHandle) != process.Id)
                {
                    throw new FailureException(FailureKind.Other, "The helper ended before it was ready");
                }
                try
                {
                    Ipc.Write(pipe, new Envelope(Ipc.Protocol, request), CoreJson.Default.Envelope);
                }
                catch (IOException error)
                {
                    throw new FailureException(FailureKind.Other, $"The connection to the helper failed: {error.Message}");
                }
                return Ipc.ReadReply(new MessageReader(pipe), onEvent);
            }
        }
    }
}
