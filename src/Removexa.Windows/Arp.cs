// "Apps & features" entries: traditional installers, MSI packages and portable Winget packages, from both registry
// views and for both scopes.

using System.Globalization;
using Microsoft.Win32;
using Removexa.Core;
using Removexa.Quarantine;

namespace Removexa.Windows;

public static class Arp
{
    public const string Uninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    private static readonly string[] Runtimes =
    [
        "Microsoft Visual C++", "Microsoft .NET", "Microsoft Windows Desktop Runtime", "Microsoft ASP.NET Core",
        "Microsoft Edge WebView2", "Windows SDK", "Microsoft Update Health Tools",
    ];

    /// <summary>The places that installers write to. HKCU has one view only.</summary>
    public static RegistryPath[] Locations() =>
    [
        new(Hive.LocalMachine, Uninstall, false),
        new(Hive.LocalMachine, Uninstall, true),
        new(Hive.CurrentUser, Uninstall, false),
    ];

    public static List<Application> List()
    {
        var apps = new List<Application>();
        foreach (var location in Locations())
        {
            // The key of a view is missing until something is installed there.
            using var key = RegistryStore.Open(location);
            if (key is null)
            {
                continue;
            }
            foreach (var name in key.GetSubKeyNames())
            {
                try
                {
                    using var entry = key.OpenSubKey(name);
                    if (entry is not null && Read(entry, name, location) is { } app)
                    {
                        apps.Add(app);
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException
                    or System.Security.SecurityException)
                {
                }
            }
        }
        return apps;
    }

    /// <summary>The registry path that an application was read from.</summary>
    public static RegistryPath? PathOf(Application app) => app.RegistryKey is { } key ? ParsePath(key) : null;

    internal static RegistryPath? ParsePath(string text)
    {
        var split = text.IndexOf('\\');
        if (split < 0)
        {
            return null;
        }
        Hive hive;
        switch (text[..split])
        {
            case "HKLM" or "HKEY_LOCAL_MACHINE":
                hive = Hive.LocalMachine;
                break;
            case "HKCU" or "HKEY_CURRENT_USER":
                hive = Hive.CurrentUser;
                break;
            default:
                return null;
        }
        var key = text[(split + 1)..];
        const string marker = @"SOFTWARE\WOW6432Node\";
        var wow64 = key.StartsWith(marker, StringComparison.OrdinalIgnoreCase);
        return new RegistryPath(hive, wow64 ? @"SOFTWARE\" + key[marker.Length..] : key, wow64);
    }

    /// <summary>The inverse of <see cref="ParsePath"/>, also what Chocolatey writes into its snapshots.</summary>
    internal static string PathText(RegistryPath path) =>
        path.Wow64 && path.Key.StartsWith(@"SOFTWARE\", StringComparison.Ordinal)
            ? $@"{RegistryPath.Prefix(path.Hive)}\SOFTWARE\WOW6432Node\{path.Key[@"SOFTWARE\".Length..]}"
            : $@"{RegistryPath.Prefix(path.Hive)}\{path.Key}";

    internal static Application? Read(RegistryKey entry, string name, RegistryPath location)
    {
        string? Text(string value) => entry.GetValue(value) is string text && text.Trim() is { Length: > 0 } trimmed
            ? trimmed
            : null;
        int? Number(string value) => entry.GetValue(value) as int?;

        if (Text("DisplayName") is not { } displayName)
        {
            return null;
        }
        var scope = location.Hive == Hive.LocalMachine ? Scope.System : Scope.User;
        var productCode = Number("WindowsInstaller") == 1 ? WinCommand.ProductCode(name) : null;
        var winget = Text("WinGetInstallerType")?.Equals("portable", StringComparison.OrdinalIgnoreCase) == true
            ? Text("WinGetPackageIdentifier")
            : null;

        PackageSource source;
        string packageId;
        UninstallMethod method;
        if (winget is not null)
        {
            (source, packageId, method) = (PackageSource.Winget, winget, new UninstallMethod.Winget(winget));
        }
        else if (productCode is not null)
        {
            (source, packageId, method) = (PackageSource.Msi, productCode, new UninstallMethod.Msi(productCode));
        }
        else
        {
            // Some installers register an MSI command without the MSI flag.
            method = Text("UninstallString") switch
            {
                null => new UninstallMethod.Unsupported("Its installer registered no uninstaller"),
                var line when WinCommand.MsiCommand(line) is { } code => new UninstallMethod.Msi(code),
                var line => new UninstallMethod.Registered(line, Text("QuietUninstallString")),
            };
            (source, packageId) = (PackageSource.Win32, name);
        }
        var app = new Application(source, scope, packageId, displayName)
        {
            Method = method,
            Version = Text("DisplayVersion"),
            Publisher = Text("Publisher"),
            Description = Text("Comments"),
            Icon = Text("DisplayIcon") ?? (Text("InstallLocation") is { } directory ? FirstProgram(directory) : null),
            InstalledAt = Text("InstallDate") is { } date ? ParseDate(date) : null,
            RegistryKey = PathText(location with { Key = $@"{location.Key}\{name}" }),
            Reliability = Reliability.Declared,
        };
        if (location.Wow64)
        {
            // The same key name can exist in both views for two different installations.
            app.Id = AppId.Create(source, scope, $"{app.PackageId}:x86");
        }
        // Documented in KiB. Some installers write nonsense, but there is no better value.
        if (Number("EstimatedSize") is > 0 and var kib)
        {
            app.Size = (long)(uint)kib * 1024;
        }
        if (Text("InstallLocation") is { } location_ && CleanPath(location_) is var path && Directory.Exists(path))
        {
            app.InstallPath = path;
        }
        if (app.Icon is { } icon && ProgramName(icon) is { } program)
        {
            app.Executables.Add(program);
        }
        var isUpdate = Text("ParentKeyName") is not null
            || Text("ReleaseType")?.Contains("Update", StringComparison.Ordinal) == true;
        if (Number("SystemComponent") == 1 || isUpdate || IsRuntime(app.Name))
        {
            app.Kind = AppKind.Component;
        }
        if (Number("NoRemove") == 1)
        {
            app.Protected = "Its installer does not allow removing it";
        }
        if (app.Name.Equals("Removexa", StringComparison.OrdinalIgnoreCase))
        {
            app.Protected = "Removexa cannot remove itself while it is running";
        }
        return app;
    }

    /// <summary>Redistributables that other applications need.</summary>
    internal static bool IsRuntime(string name) =>
        Runtimes.Any(start => name.StartsWith(start, StringComparison.Ordinal))
        && !name.Contains("SDK", StringComparison.Ordinal);

    internal static string CleanPath(string text)
    {
        text = WinCommand.Expand(text.Trim().Trim('"'));
        var trimmed = text.TrimEnd('\\', '/');
        // "C:" alone would mean the current directory of that drive.
        return trimmed.Length <= 2 ? text : trimmed;
    }

    /// <summary><c>YYYYMMDD</c>. Other formats depend on the locale of the installer and are not guessed.</summary>
    internal static long? ParseDate(string text) =>
        text.Length == 8 && text.All(char.IsAsciiDigit)
            ? Util.UnixFromDate(
                int.Parse(text[..4], CultureInfo.InvariantCulture),
                int.Parse(text[4..6], CultureInfo.InvariantCulture),
                int.Parse(text[6..], CultureInfo.InvariantCulture))
            : null;

    /// <summary><c>C:\App\app.exe,0</c> gives <c>app</c>; an uninstaller is not a name of the application.</summary>
    internal static string? ProgramName(string icon)
    {
        var comma = icon.LastIndexOf(',');
        var file = (comma < 0 ? icon : icon[..comma]).Trim('"');
        var name = file[(file.LastIndexOfAny(['\\', '/']) + 1)..];
        if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        var stem = name[..^4];
        var lower = stem.ToLowerInvariant();
        return stem.Length > 0
            && !lower.Contains("unins", StringComparison.Ordinal)
            && !lower.Contains("setup", StringComparison.Ordinal)
                ? stem
                : null;
    }

    /// <summary>An icon for entries that name a directory only, when that directory has exactly one program.</summary>
    private static string? FirstProgram(string directory)
    {
        try
        {
            var programs = Directory.EnumerateFiles(CleanPath(directory)).Where(path => ProgramName(path) is not null).Take(2).ToList();
            return programs.Count == 1 ? programs[0] : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
