// Started through UAC with the name of the pipe of the application. Talks only to the Removexa that is installed in
// the same protected directory.

using System.IO.Pipes;
using System.Runtime.Versioning;
using Removexa.Core;
using Removexa.Platform;
using Removexa.Quarantine;
using Removexa.Windows;

namespace Removexa.Helper;

[SupportedOSPlatform("windows")]
internal static class WindowsSystem
{
    private static string Directory() => AppContext.BaseDirectory.TrimEnd('\\');

    /// <summary>The name of the pipe without its prefix, when it is one that Removexa makes.</summary>
    internal static string? PipeName(string[] arguments)
    {
        if (arguments is not ["--pipe", var name] || !name.StartsWith(UacHelper.PipePrefix + UacHelper.PipeName, StringComparison.Ordinal))
        {
            return null;
        }
        var rest = name[(UacHelper.PipePrefix.Length + UacHelper.PipeName.Length)..];
        return rest.Length > 0 && rest.All(c => char.IsAsciiHexDigit(c) || c == '-')
            ? name[UacHelper.PipePrefix.Length..]
            : null;
    }

    /// <summary>The connection to the application. Throws <see cref="InvalidOperationException"/> with the reason when there is none.</summary>
    public static (Stream Input, Stream Output) Connect(string[] arguments)
    {
        if (!Environment.IsPrivilegedProcess)
        {
            throw new InvalidOperationException("this program is started by Removexa and needs administrator rights");
        }
        var name = PipeName(arguments) ?? throw new InvalidOperationException("unexpected arguments");
        var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.None);
        try
        {
            pipe.Connect(TimeSpan.FromSeconds(10));
            var server = Win32.PipeServer(pipe.SafePipeHandle) is { } pid ? Win32.ProcessImage(pid) : null;
            if (server is null)
            {
                throw new InvalidOperationException("the application could not be identified");
            }
            if (!string.Equals(server, Path.Combine(Directory(), "removexa.exe"), StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"{server} is not the installed Removexa");
            }
            return (pipe, pipe);
        }
        catch (Exception error) when (error is IOException or TimeoutException or UnauthorizedAccessException)
        {
            pipe.Dispose();
            throw new InvalidOperationException(error.Message);
        }
        catch
        {
            pipe.Dispose();
            throw;
        }
    }

    public static HelperSystem Create()
    {
        var dirs = Dirs.Detect() ?? new Dirs
        {
            Home = string.Empty,
            Config = string.Empty,
            Data = string.Empty,
            Cache = string.Empty,
            State = string.Empty,
            SystemRoot = @"C:\",
            ProgramData = string.Empty,
        };
        // Next to the program, where only administrators can write. ProgramData would let every user prepare directories.
        return new HelperSystem(
            [new SystemRestore(dirs)],
            new Store(Path.Combine(Directory(), "Quarantine"), dirs, system: true),
            new Installers());
    }

    private sealed class Installers : IBackend
    {
        public bool Accepts(UninstallMethod method) => method is UninstallMethod.Chocolatey;

        public UninstallReport Remove(UninstallMethod method, IReadOnlyList<string> confirmed, Action<string> line) =>
            method switch
            {
                UninstallMethod.Chocolatey chocolatey when confirmed is [var only] && only == chocolatey.Id =>
                    WinRemoval.RunChocolatey(chocolatey.Id, line),
                UninstallMethod.Chocolatey chocolatey => throw new PlatformException(PlatformErrorKind.PlanChanged, chocolatey.Id),
                _ => throw new PlatformException(PlatformErrorKind.Unsupported, method.Summary()),
            };

        /// <summary>An installation directory belongs to the application that registered it, as long as that is installed.</summary>
        public string? Owner(string path) => Arp.List()
            .FirstOrDefault(app => app.InstallPath is { } directory
                && (Paths.StartsWith(directory, path) || Paths.StartsWith(path, directory)))
            ?.Name;
    }
}
