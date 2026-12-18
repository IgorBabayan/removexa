using Removexa.Core;
using Removexa.Platform;

namespace Removexa.Windows;

/// <summary>
/// Runs a fixed script in the Windows PowerShell that is part of every Windows. Values that come from outside are
/// passed as environment variables and never become part of the script text.
/// </summary>
public static class PowerShell
{
    public static string Program() => Path.Combine(WinCommand.SystemDirectory(), @"WindowsPowerShell\v1.0\powershell.exe");

    public static CommandOutput Run(string script, TimeSpan timeout, params (string Name, string Value)[] variables)
    {
        var start = Processes.Prepare(
            Program(),
            ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command",
                "[Console]::OutputEncoding = [Text.Encoding]::UTF8; $ErrorActionPreference = 'Stop'; " + script]);
        foreach (var (name, value) in variables)
        {
            start.Environment[name] = value;
        }
        return Processes.Capture(start, timeout, new CancelToken());
    }
}
