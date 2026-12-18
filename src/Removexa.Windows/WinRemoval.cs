// Runs the official removal of each source and maps the result.

using Removexa.Core;
using Removexa.Platform;
using Removexa.Quarantine;

namespace Removexa.Windows;

public static class WinRemoval
{
    private const int InstallUserExit = 1602;
    private const int InstallAlreadyRunning = 1618;
    private const int SuccessRebootInitiated = 1641;
    private const int SuccessRebootRequired = 3010;

    /// <summary>Exit codes that Windows Installer and most other installers share.</summary>
    public static UninstallReport Report(int? code) => code switch
    {
        InstallUserExit => throw new PlatformException(PlatformErrorKind.Cancelled),
        InstallAlreadyRunning => throw new PlatformException(PlatformErrorKind.Locked, "another installation is running"),
        _ => new UninstallReport(code, code is SuccessRebootRequired or SuccessRebootInitiated),
    };

    /// <summary>Runs as the user. Vendor uninstallers and Windows Installer ask for administrator rights on their own.</summary>
    public static UninstallReport Run(Application app, bool silent, Action<string> output)
    {
        switch (app.Method)
        {
            case UninstallMethod.Registered registered:
                {
                    var line = silent && registered.QuietCommand is { } quiet ? quiet : registered.Command;
                    CommandLine parsed;
                    try
                    {
                        parsed = WinCommand.Parse(line, File.Exists);
                    }
                    catch (FormatException error)
                    {
                        throw PlatformException.Other(error.Message);
                    }
                    output($"Running {parsed.Program} {parsed.Arguments}");
                    return Report(WinProcesses.Run(parsed.Program, parsed.Arguments));
                }
            case UninstallMethod.Msi msi:
                {
                    var code = WinCommand.ProductCode(msi.ProductCode)
                        ?? throw PlatformException.Other("The product code is not valid");
                    // Never restarts on its own. /passive is the documented mode that shows progress but asks nothing.
                    var arguments = $"/x {code} /norestart{(silent ? " /passive" : "")}";
                    output($"Running msiexec {arguments}");
                    return Report(WinProcesses.Run(Path.Combine(WinCommand.SystemDirectory(), "msiexec.exe"), arguments));
                }
            case UninstallMethod.Msix msix:
                output($"Removing package {msix.FullName}");
                Msix.Remove(msix.FullName);
                return new UninstallReport();
            case UninstallMethod.Winget winget:
                {
                    var program = Winget() ?? throw new PlatformException(PlatformErrorKind.Missing, "winget");
                    var start = Processes.Prepare(
                        program, ["uninstall", "--id", winget.Id, "--exact", "--disable-interactivity"]);
                    return Report(Processes.Stream(start, output));
                }
            case UninstallMethod.Scoop { Global: false } scoop:
                {
                    // <root>\apps\<name> is the installation; the shim lies in <root>\shims.
                    var root = app.InstallPath is { } install ? Path.GetDirectoryName(Path.GetDirectoryName(install)) : null;
                    var shim = root is null ? null : Path.Combine(root, @"shims\scoop.cmd");
                    if (shim is null || !File.Exists(shim))
                    {
                        throw new PlatformException(PlatformErrorKind.Missing, "scoop");
                    }
                    // A batch file is run by the command interpreter of Windows, with the name as a separate argument.
                    var start = Processes.Prepare(
                        Path.Combine(WinCommand.SystemDirectory(), "cmd.exe"), ["/d", "/c", shim, "uninstall", scoop.Name]);
                    return Report(Processes.Stream(start, output));
                }
            default:
                throw new PlatformException(PlatformErrorKind.Unsupported, app.Method.Summary());
        }
    }

    /// <summary>Runs in the helper, because Chocolatey needs an administrator.</summary>
    public static UninstallReport RunChocolatey(string id, Action<string> output)
    {
        var root = Chocolatey.Root() ?? throw new PlatformException(PlatformErrorKind.Missing, "Chocolatey");
        if (!Chocolatey.IsValidId(id) || !File.Exists(Path.Combine(root, "lib", id, $"{id}.nuspec")))
        {
            throw PlatformException.Other($"{id} is not an installed Chocolatey package");
        }
        // Without --remove-dependencies, so nothing else goes with it.
        var start = Processes.Prepare(
            Path.Combine(root, @"bin\choco.exe"), ["uninstall", id, "--yes", "--no-progress", "--no-color"]);
        return Report(Processes.Stream(start, output));
    }

    /// <summary>The app execution alias of the App Installer.</summary>
    private static string? Winget()
    {
        if (Environment.GetEnvironmentVariable("LOCALAPPDATA") is not { } local)
        {
            return null;
        }
        var path = Path.Combine(local, @"Microsoft\WindowsApps\winget.exe");
        // The alias is a reparse point, which only exists as a link.
        return Paths.Exists(path) ? path : null;
    }

    public static bool WingetIsInstalled()
    {
        if (Winget() is not { } path)
        {
            return false;
        }
        try
        {
            return Processes.Capture(Processes.Prepare(path, ["--version"]), TimeSpan.FromSeconds(10), new CancelToken()).Success;
        }
        catch (PlatformException)
        {
            return false;
        }
    }

    public static bool IsInstalled(Application app) => app.Method switch
    {
        UninstallMethod.Msix msix => Msix.IsInstalled(msix.FullName),
        UninstallMethod.Chocolatey chocolatey => Chocolatey.Root() is { } root
            && File.Exists(Path.Combine(root, "lib", chocolatey.Id, $"{chocolatey.Id}.nuspec")),
        UninstallMethod.Scoop => app.InstallPath is { } path && File.Exists(Path.Combine(path, @"current\manifest.json")),
        UninstallMethod.Unsupported unsupported => throw new PlatformException(PlatformErrorKind.Unsupported, unsupported.Reason),
        _ => Arp.PathOf(app) is { } path && RegistryStore.Exists(path),
    };
}
