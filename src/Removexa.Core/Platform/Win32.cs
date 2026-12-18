// The few Windows functions that have no .NET counterpart and that more than one project needs.

using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Removexa.Platform;

[SupportedOSPlatform("windows")]
public static partial class Win32
{
    private const uint ProcessQueryLimitedInformation = 0x1000;

    [LibraryImport("kernel32", SetLastError = true)]
    private static partial SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int pid);

    [LibraryImport("kernel32", EntryPoint = "QueryFullProcessImageNameW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, char* name, ref uint size);

    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out int pid);

    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out int pid);

    /// <summary>The full path of the program of a process; <c>null</c> when it is gone or not ours to ask.</summary>
    public static unsafe string? ProcessImage(int pid)
    {
        using var process = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (process.IsInvalid)
        {
            return null;
        }
        var buffer = stackalloc char[1024];
        uint size = 1024;
        return QueryFullProcessImageName(process, 0, buffer, ref size) ? new string(buffer, 0, (int)size) : null;
    }

    /// <summary>The process on the other end of a pipe that this process serves.</summary>
    public static int? PipeClient(SafePipeHandle pipe) => GetNamedPipeClientProcessId(pipe, out var pid) ? pid : null;

    /// <summary>The process that serves a pipe that this process connected to.</summary>
    public static int? PipeServer(SafePipeHandle pipe) => GetNamedPipeServerProcessId(pipe, out var pid) ? pid : null;
}
