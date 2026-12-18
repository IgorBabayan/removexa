// Running programs, and waiting for uninstallers that continue in a copy of themselves.

using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Removexa.Core;
using Removexa.Platform;

namespace Removexa.Windows;

/// <param name="Name">The file name of the program.</param>
public readonly record struct ProcessEntry(int Pid, int Parent, string Name);

public static partial class WinProcesses
{
    private const uint SnapProcess = 0x2;

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct ProcessEntry32
    {
        public uint Size;
        public uint Usage;
        public uint ProcessId;
        public nuint DefaultHeapId;
        public uint ModuleId;
        public uint Threads;
        public uint ParentProcessId;
        public int PriorityClassBase;
        public uint Flags;
        public fixed char ExeFile[260];
    }

    [LibraryImport("kernel32", SetLastError = true)]
    private static partial nint CreateToolhelp32Snapshot(uint flags, uint pid);

    [LibraryImport("kernel32", EntryPoint = "Process32FirstW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Process32First(nint snapshot, ref ProcessEntry32 entry);

    [LibraryImport("kernel32", EntryPoint = "Process32NextW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Process32Next(nint snapshot, ref ProcessEntry32 entry);

    [LibraryImport("kernel32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);

    /// <summary>Every process with its parent. Windows keeps the parent id after the parent ended.</summary>
    public static unsafe List<ProcessEntry> Snapshot()
    {
        var processes = new List<ProcessEntry>();
        var snapshot = CreateToolhelp32Snapshot(SnapProcess, 0);
        if (snapshot is 0 or -1)
        {
            return processes;
        }
        try
        {
            var entry = new ProcessEntry32 { Size = (uint)sizeof(ProcessEntry32) };
            for (var more = Process32First(snapshot, ref entry); more; more = Process32Next(snapshot, ref entry))
            {
                var name = new string(entry.ExeFile);
                processes.Add(new ProcessEntry((int)entry.ProcessId, (int)entry.ParentProcessId, name));
            }
        }
        finally
        {
            CloseHandle(snapshot);
        }
        return processes;
    }

    internal static bool IsBelow(string path, string directory)
    {
        var (file, parent) = (path.ToLowerInvariant(), directory.ToLowerInvariant().TrimEnd('\\'));
        return file.StartsWith(parent, StringComparison.Ordinal) && file.Length > parent.Length && file[parent.Length] == '\\';
    }

    /// <summary>Processes whose program file is inside the installation directory.</summary>
    public static List<RunningProcess> Find(string installPath) =>
        Snapshot()
            .Where(process => process.Pid != Environment.ProcessId
                && Win32.ProcessImage(process.Pid) is { } image
                && IsBelow(image, installPath))
            .Select(process => new RunningProcess(process.Pid, process.Name))
            .ToList();

    /// <summary>Closes the window of a process like a click on its close button, so it can still ask to save.</summary>
    public static void Close(RunningProcess process)
    {
        if (!Snapshot().Exists(entry => entry.Pid == process.Pid && entry.Name == process.Name))
        {
            return;
        }
        try
        {
            using var target = Process.GetProcessById(process.Pid);
            if (!target.CloseMainWindow())
            {
                throw PlatformException.Other($"{process.Name} has no window. Exit it from its tray icon");
            }
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception)
        {
            // It ended in between, which is what was asked for.
        }
    }

    /// <summary>
    /// Starts a program like the Explorer does, so its own manifest decides about administrator rights, and waits for
    /// it and for everything it started. Returns the exit code of the first process.
    /// </summary>
    public static int Run(string program, string arguments)
    {
        Process? process;
        try
        {
            process = Process.Start(new ProcessStartInfo(program)
            {
                UseShellExecute = true,
                Arguments = arguments,
                WorkingDirectory = Path.GetDirectoryName(program) ?? string.Empty,
            });
        }
        catch (Win32Exception error)
        {
            const int Cancelled = 1223;
            throw error.NativeErrorCode == Cancelled
                ? new PlatformException(PlatformErrorKind.Denied)
                : PlatformException.Other($"{program} could not be started: {error.Message}");
        }
        if (process is null)
        {
            throw PlatformException.Other("The uninstaller started without a process that could be watched");
        }
        using (process)
        {
            var family = new Family(process.Id);
            while (!process.WaitForExit(200))
            {
                family.Update(Snapshot());
            }
            var code = process.ExitCode;
            // NSIS and others copy themselves to a temporary directory, start the copy and exit at once.
            family.Update(Snapshot());
            foreach (var pid in family.WaitList())
            {
                Wait(pid, family);
            }
            return code;
        }
    }

    private static void Wait(int first, Family family)
    {
        var open = new Stack<int>();
        open.Push(first);
        while (open.TryPop(out var pid))
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                process.WaitForExit();
            }
            catch (ArgumentException)
            {
                // It is gone already.
            }
            catch (Exception error) when (error is InvalidOperationException or Win32Exception)
            {
                // Elevated processes refuse the handle; then their entry in the list is watched instead.
                while (Snapshot().Exists(entry => entry.Pid == pid))
                {
                    Thread.Sleep(300);
                }
            }
            var known = family.Members.ToHashSet();
            family.Update(Snapshot());
            foreach (var next in family.WaitList().Where(next => !known.Contains(next)))
            {
                open.Push(next);
            }
        }
    }

    /// <summary>The descendants of one process.</summary>
    internal sealed class Family(int root)
    {
        /// <summary>Uninstallers open a feedback page or the Explorer at the end; those stay open and are not part of the work.</summary>
        private static readonly HashSet<string> Ignored =
        [
            "explorer.exe", "chrome.exe", "msedge.exe", "firefox.exe", "iexplore.exe", "brave.exe", "opera.exe",
            "conhost.exe",
        ];

        private readonly Dictionary<int, string> _names = [];

        public HashSet<int> Members { get; } = [root];

        public void Update(IReadOnlyList<ProcessEntry> processes)
        {
            int before;
            do
            {
                before = Members.Count;
                foreach (var (pid, parent, name) in processes)
                {
                    if (pid != parent && Members.Contains(parent) && Members.Add(pid))
                    {
                        _names[pid] = name.ToLowerInvariant();
                    }
                }
            }
            while (Members.Count != before);
        }

        public List<int> WaitList() =>
            Members.Where(pid => pid != root && !(_names.TryGetValue(pid, out var name) && Ignored.Contains(name))).ToList();
    }
}
