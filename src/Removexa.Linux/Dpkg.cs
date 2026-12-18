// Debian, Ubuntu and derivatives. Reads `/var/lib/dpkg/status` and the file lists next to it.

using System.Globalization;
using Removexa.Core;
using Removexa.Platform;

namespace Removexa.Linux;

public static class Dpkg
{
    public static bool IsUsed(string root) => File.Exists(Path.Combine(root, "var/lib/dpkg/status"));

    public static NativePackages List(string root, DesktopIndex desktop, IconFinder icons, CancelToken cancel)
    {
        string status;
        try
        {
            status = File.ReadAllText(Path.Combine(root, "var/lib/dpkg/status"));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw PlatformException.Io("The dpkg database could not be read", error);
        }
        // `<package>.list` or `<package>:<architecture>.list`, with the time of the last installation or upgrade.
        var lists = new Dictionary<string, (string Path, long Time)>(StringComparer.Ordinal);
        try
        {
            foreach (var file in new DirectoryInfo(Path.Combine(root, "var/lib/dpkg/info")).EnumerateFiles("*.list"))
            {
                lists[file.Name[..^".list".Length]] =
                    (file.FullName, new DateTimeOffset(file.LastWriteTimeUtc).ToUnixTimeSeconds());
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
        var apps = new List<Application>();
        var owned = new HashSet<string>(StringComparer.Ordinal);
        foreach (var record in status.Split("\n\n"))
        {
            if (cancel.IsCancelled)
            {
                throw new PlatformException(PlatformErrorKind.Cancelled);
            }
            if (ParseRecord(record) is not { } app)
            {
                continue;
            }
            List<string> own = [];
            if (lists.TryGetValue(app.PackageId, out var files) || lists.TryGetValue(app.PackageId.Split(':')[0], out files))
            {
                app.InstalledAt = files.Time;
                try
                {
                    own = Packages.DesktopFiles(File.ReadAllBytes(files.Path), "/usr/share/applications/"u8, root);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                }
            }
            var entries = own.Select(desktop.System.GetValueOrDefault).OfType<DesktopEntry>().ToList();
            DesktopDescription.Describe(app, entries, icons);
            app.Kind = entries.Exists(entry => entry.Visible) ? AppKind.Application : AppKind.Component;
            Packages.Protect(app);
            owned.UnionWith(own);
            apps.Add(app);
        }
        return new NativePackages(apps, owned);
    }

    internal static Application? ParseRecord(string record)
    {
        var lines = record.Split('\n');
        string? Field(string name)
        {
            foreach (var line in lines)
            {
                if (line.StartsWith(name, StringComparison.Ordinal) && line.Length > name.Length && line[name.Length] == ':')
                {
                    var value = line[(name.Length + 1)..].Trim();
                    return value.Length > 0 ? value : null;
                }
            }
            return null;
        }

        // "deinstall ok config-files" is a removed package whose configuration was kept.
        if (Field("Status")?.EndsWith(" installed", StringComparison.Ordinal) != true || Field("Package") is not { } name)
        {
            return null;
        }
        // Two architectures of one library are two installations.
        var id = Field("Multi-Arch") == "same" && Field("Architecture") is { } architecture
            ? $"{name}:{architecture}"
            : name;
        var app = new Application(PackageSource.Apt, Scope.System, id, name)
        {
            Version = Field("Version"),
            Description = Field("Description"),
            Method = new UninstallMethod.Apt(id),
        };
        if (Field("Maintainer") is { } maintainer && maintainer.Split('<')[0].Trim() is { Length: > 0 } publisher)
        {
            app.Publisher = publisher;
        }
        // The control file format defines this value in KiB.
        if (long.TryParse(Field("Installed-Size"), NumberStyles.None, CultureInfo.InvariantCulture, out var kib))
        {
            app.Size = kib * 1024;
        }
        if (Field("Essential") == "yes" || Field("Protected") == "yes" || Field("Priority") == "required")
        {
            app.Protected = "Debian marks this package as essential";
        }
        return app;
    }

    /// <summary>Absolute paths of all files and directories of one package.</summary>
    public static List<string> Files(string root, string package)
    {
        string? Read(string file)
        {
            try
            {
                return File.ReadAllText(Path.Combine(root, $"var/lib/dpkg/info/{file}.list"));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        var text = Read(package) ?? Read(package.Split(':')[0]) ?? string.Empty;
        return text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(line => line != "/.").ToList();
    }
}
