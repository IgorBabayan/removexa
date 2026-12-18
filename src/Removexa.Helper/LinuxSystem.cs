// Started by pkexec, which has already authorized the user and cleaned the environment.

using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Removexa.Core;
using Removexa.Linux;
using Removexa.Platform;
using Removexa.Quarantine;

namespace Removexa.Helper;

[SupportedOSPlatform("linux")]
internal static partial class LinuxSystem
{
    private const string Quarantine = "/var/lib/removexa/quarantine";

    [LibraryImport("libc", EntryPoint = "umask")]
    private static partial uint SetMask(uint mask);

    /// <summary>The connection to the application. Throws <see cref="InvalidOperationException"/> with the reason when there is none.</summary>
    public static (Stream Input, Stream Output) Connect(string[] arguments)
    {
        if (!Environment.IsPrivilegedProcess)
        {
            throw new InvalidOperationException("this program is started by Removexa and needs administrator rights");
        }
        if (arguments.Length > 0)
        {
            throw new InvalidOperationException("no arguments are accepted");
        }
        // Package scripts create files with this mask. The quarantine directory itself is closed for everybody else.
        SetMask(0b010_010);
        return (Console.OpenStandardInput(), Console.OpenStandardOutput());
    }

    public static HelperSystem Create()
    {
        var dirs = new Dirs
        {
            Home = "/root",
            Config = "/root/.config",
            Data = "/root/.local/share",
            Cache = "/root/.cache",
            State = "/root/.local/state",
            SystemRoot = "/",
            ProgramData = "/var/lib",
        };
        var runner = new SystemRunner { Timeout = TimeSpan.FromSeconds(600) };
        return new HelperSystem(
            LinuxRecovery.Providers("/", runner),
            new Store(Quarantine, dirs, system: true),
            new Packages(runner));
    }

    private sealed class Packages(IRunner runner) : IBackend
    {
        public bool Accepts(UninstallMethod method) => method is UninstallMethod.Pacman or UninstallMethod.Apt
            or UninstallMethod.Dnf or UninstallMethod.Zypper or UninstallMethod.Snap;

        public UninstallReport Remove(UninstallMethod method, IReadOnlyList<string> confirmed, Action<string> line) =>
            new(Removal.Execute("/", runner, method, confirmed, line));

        public string? Owner(string path) => Removal.Owner("/", runner, path);
    }
}
