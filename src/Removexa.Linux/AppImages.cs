// AppImages and applications without a package: found through desktop entries and the configured directories only.

using Removexa.Core;
using Removexa.Platform;
using Removexa.Quarantine;

namespace Removexa.Linux;

public static class AppImages
{
    /// <summary>Directories that AppImage tools use by default.</summary>
    public static IEnumerable<string> DefaultDirectories(Dirs dirs) =>
        new[] { "Applications", "AppImages", ".local/bin", ".local/share/AppImages" }
            .Select(directory => Path.Combine(dirs.Home, directory));

    /// <param name="owned">Desktop entries that some package owns; <c>null</c> when a package database did not answer.</param>
    public static List<Application> List(
        Dirs dirs, IReadOnlyList<string> extra, DesktopIndex desktop, IconFinder icons, IReadOnlySet<string>? owned)
    {
        var images = new Dictionary<string, List<DesktopEntry>>(StringComparer.Ordinal);
        foreach (var directory in DefaultDirectories(dirs).Concat(extra))
        {
            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(directory).ToList();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            foreach (var path in files)
            {
                if (Paths.Extension(path) == "appimage" && Store.IsAppImage(path))
                {
                    images.TryAdd(path, []);
                }
            }
        }
        var manual = new List<DesktopEntry>();
        // Without the package database nobody can tell whether a system entry is unowned.
        var unowned = desktop.System.Values.Where(entry => owned is not null && !owned.Contains(entry.Path));
        foreach (var entry in desktop.User.Values.Concat(unowned))
        {
            if (entry.Program() is not { } program)
            {
                continue;
            }
            if (program.StartsWith('/') && Store.IsAppImage(program))
            {
                if (!images.TryGetValue(program, out var entries))
                {
                    images[program] = entries = [];
                }
                entries.Add(entry);
            }
            else if (entry.Visible
                && !entry.Exec.Any(argument => argument.Contains("flatpak", StringComparison.Ordinal)
                    || argument.Contains("://", StringComparison.Ordinal)))
            {
                manual.Add(entry);
            }
        }
        return images.Select(image => Image(dirs, icons, image.Key, image.Value))
            .Concat(manual.Select(entry => Unmanaged(dirs, icons, entry)))
            .ToList();
    }

    private static Application Image(Dirs dirs, IconFinder icons, string path, List<DesktopEntry> entries)
    {
        var inHome = Paths.StartsWith(path, dirs.Home);
        var app = new Application(
            PackageSource.AppImage, inHome ? Scope.User : Scope.System, path, Path.GetFileNameWithoutExtension(path));
        DesktopDescription.Describe(app, entries, icons);
        app.Size = Fs.TryStat(path)?.Size;
        app.InstallPath = path;
        app.Executables.Clear();
        app.Reliability = Reliability.Inferred;
        app.NeedsElevation = !inHome;
        app.Method = inHome
            ? new UninstallMethod.AppImage(path, entries.FirstOrDefault()?.Path)
            : new UninstallMethod.Unsupported("This AppImage is outside your home directory");
        return app;
    }

    private static Application Unmanaged(Dirs dirs, IconFinder icons, DesktopEntry entry)
    {
        var scope = Paths.StartsWith(entry.Path, dirs.Home) ? Scope.User : Scope.System;
        var app = new Application(PackageSource.Manual, scope, entry.Path, entry.Name);
        DesktopDescription.Describe(app, [entry], icons);
        app.Reliability = Reliability.Inferred;
        app.Method = new UninstallMethod.Unsupported(
            "No package manager knows it, so there is no trusted way to remove it. Use the instructions of its vendor");
        return app;
    }
}
