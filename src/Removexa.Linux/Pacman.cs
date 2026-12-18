// Arch Linux and derivatives. Reads `/var/lib/pacman/local` directly, which is a documented, stable text format and
// much faster than one `pacman -Qi` over everything.

using System.Globalization;
using Removexa.Core;

namespace Removexa.Linux;

/// <summary>The applications of a native package database, and the desktop entries that some package owns.</summary>
public sealed record NativePackages(List<Application> Apps, HashSet<string> OwnedEntries);

public static class Pacman
{
    public static string Database(string root) => Path.Combine(root, "var/lib/pacman/local");

    public static bool IsUsed(string root) => File.Exists(Path.Combine(Database(root), "ALPM_DB_VERSION"));

    public static NativePackages List(string root, DesktopIndex desktop, IconFinder icons, CancelToken cancel)
    {
        string[] packages;
        try
        {
            packages = Directory.GetDirectories(Database(root));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw PlatformException.Io("The pacman database could not be read", error);
        }
        // The file lists are the large part. They are read in parallel and only searched, never split into lines.
        var apps = new List<Application>(packages.Length);
        var owned = new HashSet<string>(StringComparer.Ordinal);
        Parallel.ForEach(
            packages,
            new ParallelOptions { MaxDegreeOfParallelism = Math.Min(Environment.ProcessorCount, 8) },
            () => (Apps: new List<Application>(), Owned: new List<string>()),
            (directory, loop, local) =>
            {
                if (cancel.IsCancelled)
                {
                    loop.Stop();
                    return local;
                }
                if (TryRead(Path.Combine(directory, "desc")) is not { } desc || ParseDesc(desc) is not { } app)
                {
                    Log.Warn($"unreadable pacman record {directory}");
                    return local;
                }
                var files = TryReadBytes(Path.Combine(directory, "files"));
                var own = Packages.DesktopFiles(files, "usr/share/applications/"u8, root);
                var entries = own.Select(desktop.System.GetValueOrDefault).OfType<DesktopEntry>().ToList();
                DesktopDescription.Describe(app, entries, icons);
                app.Kind = entries.Exists(entry => entry.Visible) ? AppKind.Application : AppKind.Component;
                Packages.Protect(app);
                local.Apps.Add(app);
                local.Owned.AddRange(own);
                return local;
            },
            local =>
            {
                lock (apps)
                {
                    apps.AddRange(local.Apps);
                    owned.UnionWith(local.Owned);
                }
            });
        if (cancel.IsCancelled)
        {
            throw new PlatformException(PlatformErrorKind.Cancelled);
        }
        return new NativePackages(apps, owned);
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

    private static byte[] TryReadBytes(string path)
    {
        try
        {
            return File.ReadAllBytes(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    internal static Application? ParseDesc(string text)
    {
        var lines = text.Split('\n');
        string? Field(string name)
        {
            var index = Array.IndexOf(lines, name);
            return index >= 0 && index + 1 < lines.Length && lines[index + 1].Length > 0 ? lines[index + 1] : null;
        }

        static long? Number(string? value) =>
            long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : null;

        if (Field("%NAME%") is not { } name)
        {
            return null;
        }
        return new Application(PackageSource.Pacman, Scope.System, name, name)
        {
            Version = Field("%VERSION%"),
            Description = Field("%DESC%"),
            Size = Number(Field("%SIZE%")),
            InstalledAt = Number(Field("%INSTALLDATE%")),
            Method = new UninstallMethod.Pacman(name),
        };
    }

    /// <summary>Absolute paths of all files and directories of one package; directories end with <c>/</c>.</summary>
    public static List<string> Files(string root, string package)
    {
        if (Find(root, package) is not { } directory || TryRead(Path.Combine(directory, "files")) is not { } text)
        {
            return [];
        }
        return text.Split('\n')
            .SkipWhile(line => line != "%FILES%")
            .Skip(1)
            .TakeWhile(line => line.Length > 0)
            .Select(line => "/" + line)
            .ToList();
    }

    /// <summary>The database directory <c>&lt;name&gt;-&lt;version&gt;-&lt;release&gt;</c> of an installed package.</summary>
    public static string? Find(string root, string package)
    {
        try
        {
            return Directory.EnumerateDirectories(Database(root)).FirstOrDefault(path =>
            {
                // The name is what is left when the last two dashes and what follows them are cut off.
                var name = Path.GetFileName(path);
                var release = name.LastIndexOf('-');
                var version = release > 0 ? name.LastIndexOf('-', release - 1) : -1;
                return version > 0 && name.AsSpan(0, version).SequenceEqual(package);
            });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
