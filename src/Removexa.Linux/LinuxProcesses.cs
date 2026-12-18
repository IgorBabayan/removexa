// Running programs of one application, from `/proc`.

using System.Globalization;
using System.Runtime.InteropServices;
using Removexa.Core;
using Removexa.Platform;

namespace Removexa.Linux;

public static partial class LinuxProcesses
{
    private const int Terminate = 15;

    [LibraryImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static partial int Kill(int pid, int signal);

    /// <summary>The file that a process runs; <c>null</c> for processes of other users, which are not ours to close.</summary>
    private static string? Executable(int pid)
    {
        try
        {
            return new FileInfo($"/proc/{pid.Text()}/exe").LinkTarget;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <param name="files">The paths that the package owns. Processes are matched by their executable file, never by name.</param>
    public static List<RunningProcess> Find(Application app, IReadOnlySet<string> files)
    {
        var found = new List<RunningProcess>();
        IEnumerable<string> entries;
        try
        {
            entries = Directory.EnumerateDirectories("/proc");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return found;
        }
        foreach (var directory in entries)
        {
            if (!int.TryParse(Path.GetFileName(directory), NumberStyles.None, CultureInfo.InvariantCulture, out var pid)
                || pid == Environment.ProcessId
                || Executable(pid) is not { } exe)
            {
                continue;
            }
            var belongs = app.Method switch
            {
                UninstallMethod.Snap snap => Paths.StartsWith(exe, Path.Combine("/snap", snap.Name)),
                UninstallMethod.Flatpak flatpak => TryRead(Path.Combine(directory, "root/.flatpak-info")) is { } info
                    && info.Split('\n').Contains($"name={flatpak.App}"),
                UninstallMethod.AppImage image => TryRead(Path.Combine(directory, "environ")) is { } environment
                    && environment.Split('\0').Contains($"APPIMAGE={image.Path}"),
                _ => files.Contains(exe),
            };
            if (belongs)
            {
                found.Add(new RunningProcess(pid, Path.GetFileName(exe)));
            }
        }
        return found;
    }

    private static string? TryRead(string path)
    {
        try
        {
            return File.ReadAllText(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Sends SIGTERM, which lets the program save its state. The name is compared again, because the number may
    /// belong to another process by now.
    /// </summary>
    public static void Close(RunningProcess process)
    {
        if (process.Pid <= 0 || Executable(process.Pid) is not { } exe || Path.GetFileName(exe) != process.Name)
        {
            return;
        }
        if (Kill(process.Pid, Terminate) != 0)
        {
            throw PlatformException.Io(
                $"{process.Name} could not be closed",
                new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError()));
        }
    }
}
