using Removexa.Core;
using Removexa.Platform;

namespace Removexa.Linux;

public static class Snap
{
    private static readonly string[] SystemNotes = ["base", "core", "snapd", "kernel", "gadget"];

    public static List<Application> List(string root, IRunner runner, CancelToken cancel)
    {
        var output = runner.Query("snap", ["list", "--unicode=never", "--color=never"], cancel);
        if (!output.Success)
        {
            throw PlatformException.Other(output.ErrorLine());
        }
        return output.Stdout.Split('\n').Skip(1).Select(line => ParseLine(line, root)).OfType<Application>().ToList();
    }

    /// <summary><c>Name Version Rev Tracking Publisher Notes</c></summary>
    internal static Application? ParseLine(string line, string root)
    {
        var fields = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length < 5)
        {
            return null;
        }
        var (name, version, revision, publisher) = (fields[0], fields[1], fields[2], fields[4]);
        var notes = fields.Length > 5 ? fields[5] : string.Empty;
        var app = new Application(PackageSource.Snap, Scope.System, name, name)
        {
            Version = version,
            Publisher = publisher.TrimEnd('*'),
            Method = new UninstallMethod.Snap(name),
        };
        var image = new FileInfo(Path.Combine(root, $"var/lib/snapd/snaps/{name}_{revision}.snap"));
        if (image.Exists)
        {
            app.Size = image.Length;
        }
        if (Path.Combine(root, "snap", name) is var install && Directory.Exists(install))
        {
            app.InstallPath = install;
        }
        var meta = Path.Combine(root, $"snap/{name}/current/meta");
        var gui = Path.Combine(meta, "gui");
        var hasWindow = Directory.Exists(gui) && Directory.EnumerateFiles(gui, "*.desktop").Any();
        if (notes.Split(',').Any(SystemNotes.Contains))
        {
            app.Kind = AppKind.Component;
            app.Protected = "Other snaps need this package";
        }
        else if (Directory.Exists(meta) && !hasWindow)
        {
            app.Kind = AppKind.Component;
        }
        app.Icon = new[] { "icon.png", "icon.svg" }.Select(file => Path.Combine(gui, file)).FirstOrDefault(File.Exists);
        return app;
    }
}
