using System.Globalization;
using Removexa.Core;
using Removexa.Platform;

namespace Removexa.Linux;

public static class Flatpak
{
    /// <summary><c>f</c> turns off the shortening of long values.</summary>
    internal const string Columns =
        "--columns=application:f,name:f,version:f,branch:f,installation:f,size:f,options:f,description:f";

    public static List<Application> List(Dirs dirs, IRunner runner, IconFinder icons, CancelToken cancel)
    {
        var output = runner.Query("flatpak", ["list", Columns], cancel);
        if (!output.Success)
        {
            throw PlatformException.Other(output.ErrorLine());
        }
        return output.Stdout.Split('\n').Select(line => ParseLine(line, dirs, icons)).OfType<Application>().ToList();
    }

    internal static Application? ParseLine(string line, Dirs dirs, IconFinder icons)
    {
        var fields = line.Split('\t');
        string? Field(int index) => index < fields.Length && fields[index].Trim() is { Length: > 0 } value ? value : null;

        if (Field(0) is not { } id || !id.Contains('.') || Field(3) is not { } branch || Field(4) is not { } installation)
        {
            return null;
        }
        var system = installation != "user";
        var scope = system ? Scope.System : Scope.User;
        var app = new Application(PackageSource.Flatpak, scope, id, Field(1) ?? id)
        {
            Version = Field(2),
            Size = Field(5) is { } size ? ParseSize(size) : null,
            Description = Field(7),
            Kind = (Field(6) ?? string.Empty).Split(',').Contains("runtime") ? AppKind.Component : AppKind.Application,
            Icon = icons.Find(id),
            Method = new UninstallMethod.Flatpak(id, branch, system),
            // The Flatpak system helper asks for authorization on its own.
            NeedsElevation = system,
        };
        // Two branches of one application are two installations.
        if (branch != "stable")
        {
            app.Id = AppId.Create(PackageSource.Flatpak, scope, $"{id}//{branch}");
        }
        var root = system ? Path.Combine(dirs.SystemRoot, "var/lib/flatpak") : Path.Combine(dirs.Data, "flatpak");
        if (Path.Combine(root, "app", id) is var install && Directory.Exists(install))
        {
            app.InstallPath = install;
        }
        if (Path.Combine(root, $"exports/share/applications/{id}.desktop") is var entry && Paths.Exists(entry))
        {
            app.DesktopEntries.Add(entry);
        }
        return app;
    }

    /// <summary><c>1.2 GB</c> with a normal or a non-breaking space.</summary>
    internal static long? ParseSize(string text)
    {
        var split = text.IndexOfAny([' ', '\u00a0', '\u202f']);
        if (split < 0)
        {
            return null;
        }
        double? factor = text[(split + 1)..].Trim() switch
        {
            "bytes" or "B" => 1,
            "kB" or "KB" => 1e3,
            "MB" => 1e6,
            "GB" => 1e9,
            _ => null,
        };
        return factor is { } scale
            && double.TryParse(text[..split], NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? (long)(value * scale)
            : null;
    }
}
