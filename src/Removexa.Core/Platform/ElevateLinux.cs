// Starts the helper through Polkit. The packages install it, its policy and nothing else with root ownership; a
// portable copy has none, and then every privileged operation stays disabled.

using System.Diagnostics;
using System.Runtime.Versioning;
using Removexa.Core;

namespace Removexa.Platform;

[SupportedOSPlatform("linux")]
public sealed class PolkitHelper : IElevated
{
    public const string Helper = "/usr/lib/removexa/removexa-helper";
    public const string PolicyFile = "/usr/share/polkit-1/actions/io.github.igorbabayan.removexa.policy";

    /// <summary>Only root may be able to change the file.</summary>
    public static bool IsRootControlled(string path) =>
        Paths.Ancestors(path).All(part => Fs.TryStat(part) is { Uid: 0 } stat && (stat.Mode & 0b010_010) == 0);

    public string? Unavailable()
    {
        if (SystemRunner.FindSystemProgram("pkexec") is null)
        {
            return "Polkit (pkexec) is not installed, so administrator rights cannot be requested";
        }
        if (!File.Exists(Helper) || !File.Exists(PolicyFile))
        {
            return "The privileged helper is not installed. Install Removexa from its DEB or RPM package, or run "
                + "install.sh from the portable archive";
        }
        return IsRootControlled(Helper) ? null : $"{Helper} can be changed by other users, so it is not trusted";
    }

    public Reply Call(Request request, Action<HelperEvent> onEvent)
    {
        if (Unavailable() is { } reason)
        {
            throw new FailureException(Failure.Refused(reason));
        }
        var start = new ProcessStartInfo("/usr/bin/pkexec")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.ArgumentList.Add(Helper);
        Process process;
        try
        {
            process = Process.Start(start) ?? throw new IOException("no process was created");
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException)
        {
            throw new FailureException(FailureKind.Other, $"The helper could not be started: {error.Message}");
        }
        using (process)
        {
            // Nothing reads what pkexec and the helper print for people.
            process.ErrorDataReceived += static (_, _) => { };
            process.BeginErrorReadLine();
            // Writing fails when the user declines before the helper starts; the exit code tells more than that error.
            var sent = true;
            try
            {
                var input = process.StandardInput.BaseStream;
                Ipc.Write(input, new Envelope(Ipc.Protocol, request), CoreJson.Default.Envelope);
                input.Close();
            }
            catch (IOException)
            {
                sent = false;
            }
            Reply? reply = null;
            FailureException? failure = null;
            try
            {
                reply = Ipc.ReadReply(new MessageReader(process.StandardOutput.BaseStream), onEvent);
            }
            catch (FailureException error)
            {
                failure = error;
            }
            process.WaitForExit();
            if (reply is not null)
            {
                return reply;
            }
            // pkexec: 126 when the dialog was dismissed, 127 when the authorization failed.
            throw process.ExitCode is 126 or 127
                ? new FailureException(FailureKind.Denied)
                : !sent
                    ? new FailureException(FailureKind.Other, "The helper did not accept the request")
                    : failure!;
        }
    }
}
