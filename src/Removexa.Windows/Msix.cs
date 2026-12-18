// Microsoft Store and other MSIX/AppX packages of the current user.

using System.Runtime.InteropServices;
using Removexa.Core;

namespace Removexa.Windows;

public static partial class Msix
{
    private const string ListScript =
        "Get-AppxPackage | ForEach-Object { ($_.Name, $_.PackageFamilyName, $_.PackageFullName, $_.Version, "
        + "$_.InstallLocation, $_.IsFramework, $_.IsResourcePackage, $_.IsBundle, $_.SignatureKind) -join \"`t\" }";

    private static readonly string[] Scales = ["scale-200", "scale-150", "scale-125", "scale-100", "scale-400"];

    [LibraryImport("shlwapi", EntryPoint = "SHLoadIndirectString", StringMarshalling = StringMarshalling.Utf16)]
    private static unsafe partial int LoadIndirectString(string source, char* buffer, uint size, nint reserved);

    private static PlatformException Failed(string text) =>
        PlatformException.Other($"The Windows package manager failed: {text}");

    public static List<Application> List()
    {
        var output = PowerShell.Run(ListScript, TimeSpan.FromSeconds(60));
        if (!output.Success)
        {
            throw Failed(output.ErrorLine());
        }
        return output.Stdout.Split('\n')
            .Select(line => ParseLine(line.TrimEnd('\r'), ReadManifest, Resolve))
            .OfType<Application>()
            .ToList();
    }

    private static string? ReadManifest(string installLocation)
    {
        try
        {
            return File.ReadAllText(Path.Combine(installLocation, "AppxManifest.xml"));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary><c>Name, PackageFamilyName, PackageFullName, Version, InstallLocation, IsFramework, IsResourcePackage, IsBundle, SignatureKind</c></summary>
    /// <param name="resolve">Turns <c>ms-resource:</c> texts of a manifest into words; <c>null</c> when it cannot.</param>
    internal static Application? ParseLine(
        string line, Func<string, string?> manifest, Func<string, string, string, string?> resolve)
    {
        var fields = line.Split('\t');
        if (fields.Length < 9 || fields[0].Length == 0 || fields[1].Length == 0 || fields[2].Length == 0)
        {
            return null;
        }
        var (name, family, fullName, location) = (fields[0], fields[1], fields[2], fields[4]);
        static bool Flag(string value) => value.Equals("True", StringComparison.OrdinalIgnoreCase);
        var xml = location.Length > 0 ? manifest(location) : null;
        string? Property(string element)
        {
            if (xml is null || Chocolatey.Element(xml, element) is not { } value)
            {
                return null;
            }
            return value.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase)
                ? resolve(fullName, name, value)
                : value;
        }

        var app = new Application(PackageSource.Msix, Scope.User, family, Property("DisplayName") ?? name)
        {
            Version = fields[3].Length > 0 ? fields[3] : null,
            Publisher = Property("PublisherDisplayName"),
            Description = Property("Description"),
            InstallPath = location.Length > 0 ? location : null,
            NeedsElevation = false,
            Method = new UninstallMethod.Msix(fullName),
        };
        if (location.Length > 0)
        {
            // Windows creates this directory when it installs the package, and a new one for every version.
            try
            {
                var created = Directory.GetCreationTimeUtc(location);
                if (created.Year > 1980)
                {
                    app.InstalledAt = new DateTimeOffset(created).ToUnixTimeSeconds();
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
            }
            if (xml is not null && Chocolatey.Element(xml, "Logo") is { } logo)
            {
                app.Icon = LogoFile(Path.Combine(location, logo.Replace('/', '\\')));
            }
        }
        var isSystem = fields[8].Equals("System", StringComparison.OrdinalIgnoreCase);
        if (Flag(fields[5]) || Flag(fields[6]) || Flag(fields[7]) || isSystem)
        {
            app.Kind = AppKind.Component;
        }
        if (isSystem)
        {
            app.Protected = "It is a part of Windows";
        }
        return app;
    }

    /// <summary>The words behind <c>ms-resource:Name</c> of a package, as the Start menu shows them.</summary>
    private static unsafe string? Resolve(string fullName, string name, string resource)
    {
        var key = resource["ms-resource:".Length..];
        string[] candidates = key.StartsWith("//", StringComparison.Ordinal)
            ? [$"ms-resource:{key}"]
            : key.StartsWith('/')
                ? [$"ms-resource://{name}{key}"]
                : key.Contains('/')
                    ? [$"ms-resource://{name}/{key}"]
                    : [$"ms-resource://{name}/resources/{key}", $"ms-resource://{name}/{key}"];
        var buffer = stackalloc char[512];
        foreach (var candidate in candidates)
        {
            if (LoadIndirectString($"@{{{fullName}?{candidate}}}", buffer, 512, 0) == 0
                && new string(buffer) is { Length: > 0 } text)
            {
                return text;
            }
        }
        return null;
    }

    /// <summary>Manifests name a logo without its scale: <c>Logo.png</c> stands for <c>Logo.scale-200.png</c>.</summary>
    internal static string? LogoFile(string path)
    {
        if (File.Exists(path))
        {
            return path;
        }
        var (directory, stem, extension) =
            (Path.GetDirectoryName(path) ?? string.Empty, Path.GetFileNameWithoutExtension(path), Path.GetExtension(path));
        return Scales.Select(scale => Path.Combine(directory, $"{stem}.{scale}{extension}")).FirstOrDefault(File.Exists);
    }

    public static void Remove(string fullName)
    {
        var output = PowerShell.Run(
            "Remove-AppxPackage -Package $env:REMOVEXA_PACKAGE", TimeSpan.FromMinutes(10), ("REMOVEXA_PACKAGE", fullName));
        if (!output.Success)
        {
            throw PlatformException.Other(output.ErrorLine());
        }
    }

    public static bool IsInstalled(string fullName)
    {
        var output = PowerShell.Run(
            "(Get-AppxPackage | Where-Object { $_.PackageFullName -eq $env:REMOVEXA_PACKAGE } | Measure-Object).Count",
            TimeSpan.FromSeconds(60),
            ("REMOVEXA_PACKAGE", fullName));
        return output.Success ? output.Stdout.Trim() != "0" : throw Failed(output.ErrorLine());
    }
}
