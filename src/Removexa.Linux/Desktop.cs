// Desktop entries and icons, as the freedesktop.org specifications define them.

using System.Text;
using Removexa.Core;
using Removexa.Platform;

namespace Removexa.Linux;

public sealed record DesktopEntry
{
    public required string Path { get; init; }
    public string Name { get; init; } = string.Empty;
    public string? Comment { get; init; }
    public string? Icon { get; init; }

    /// <summary>The command line, split into arguments, without field codes.</summary>
    public IReadOnlyList<string> Exec { get; init; } = [];

    /// <summary>Shown in menus.</summary>
    public bool Visible { get; init; } = true;

    public static DesktopEntry? Parse(string path, string text)
    {
        var (name, comment, icon, visible) = (string.Empty, (string?)null, (string?)null, true);
        IReadOnlyList<string> exec = [];
        var inside = false;
        var isApplication = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.AsSpan().Trim();
            if (line.StartsWith("["))
            {
                if (inside)
                {
                    break;
                }
                inside = line.SequenceEqual("[Desktop Entry]");
                continue;
            }
            var split = line.IndexOf('=');
            if (!inside || split < 0)
            {
                continue;
            }
            var value = line[(split + 1)..].Trim().ToString();
            switch (line[..split].Trim())
            {
                case "Type":
                    isApplication = value == "Application";
                    break;
                case "Name":
                    name = value;
                    break;
                case "Comment":
                    comment = value.Length > 0 ? value : null;
                    break;
                case "Icon":
                    icon = value.Length > 0 ? value : null;
                    break;
                case "Exec":
                    exec = SplitExec(value);
                    break;
                case "NoDisplay" or "Hidden" when value == "true":
                    visible = false;
                    break;
            }
        }
        return isApplication && name.Length > 0
            ? new DesktopEntry { Path = path, Name = name, Comment = comment, Icon = icon, Exec = exec, Visible = visible }
            : null;
    }

    /// <summary>The program it starts, without wrappers such as <c>env A=b</c>.</summary>
    public string? Program()
    {
        var index = 0;
        if (Exec.Count > 0 && FileName(Exec[0]) == "env")
        {
            index = 1;
            while (index < Exec.Count && (Exec[index].Contains('=') || Exec[index].StartsWith('-')))
            {
                index++;
            }
        }
        return index < Exec.Count ? Exec[index] : null;
    }

    public static string FileName(string path) => path[(path.LastIndexOf('/') + 1)..];

    private static List<string> SplitExec(string value)
    {
        var parts = new List<string>();
        var current = new StringBuilder();
        var (quoted, started) = (false, false);
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (c == '"')
            {
                quoted = !quoted;
                started = true;
            }
            else if (c == '\\')
            {
                // Quoted arguments escape these; the string value itself escapes the backslash once more.
                var next = i + 1 < value.Length ? value[++i] : '\\';
                current.Append(next == 's' ? ' ' : next);
                started = true;
            }
            else if (char.IsWhiteSpace(c) && !quoted)
            {
                if (started)
                {
                    parts.Add(current.ToString());
                    current.Clear();
                }
                started = false;
            }
            else
            {
                current.Append(c);
                started = true;
            }
        }
        if (started)
        {
            parts.Add(current.ToString());
        }
        parts.RemoveAll(part => part.Length == 2 && part[0] == '%');
        return parts;
    }
}

/// <summary>Every entry of the system and the user, by path.</summary>
public sealed class DesktopIndex
{
    public Dictionary<string, DesktopEntry> System { get; init; } = [];
    public Dictionary<string, DesktopEntry> User { get; init; } = [];

    public static DesktopIndex Load(Dirs dirs) => new()
    {
        System = Read(
            Path.Combine(dirs.SystemRoot, "usr/share/applications"),
            Path.Combine(dirs.SystemRoot, "usr/local/share/applications")),
        User = Read(Path.Combine(dirs.Data, "applications")),
    };

    private static Dictionary<string, DesktopEntry> Read(params string[] directories)
    {
        var entries = new Dictionary<string, DesktopEntry>(StringComparer.Ordinal);
        // Subdirectories become part of the entry id ("kde4/x.desktop"); one level is all that is used in practice.
        var stack = new Stack<(string Directory, int Depth)>(directories.Select(directory => (directory, 0)));
        while (stack.TryPop(out var next))
        {
            try
            {
                foreach (var file in new DirectoryInfo(next.Directory).EnumerateFileSystemInfos())
                {
                    if (file.Name.EndsWith(".desktop", StringComparison.Ordinal))
                    {
                        if (TryRead(file.FullName) is { } text && DesktopEntry.Parse(file.FullName, text) is { } entry)
                        {
                            entries[file.FullName] = entry;
                        }
                    }
                    else if (next.Depth == 0
                        && (file.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == FileAttributes.Directory)
                    {
                        stack.Push((file.FullName, 1));
                    }
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
            }
        }
        return entries;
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
}

/// <summary>Resolves icon names to files without loading them.</summary>
public sealed class IconFinder
{
    /// <summary>Prefers sizes that stay sharp at 32 points on a high-density screen.</summary>
    private static readonly (string Size, string Extension)[] Sizes =
    [
        ("64x64", "png"), ("scalable", "svg"), ("128x128", "png"), ("96x96", "png"), ("256x256", "png"),
        ("48x48", "png"), ("512x512", "png"), ("32x32", "png"),
    ];

    private readonly List<string> _themes;
    private readonly string _pixmaps;

    public IconFinder(Dirs dirs)
    {
        var root = dirs.SystemRoot;
        string[] themes =
        [
            Path.Combine(dirs.Data, "icons/hicolor"),
            Path.Combine(root, "usr/share/icons/hicolor"),
            Path.Combine(root, "usr/local/share/icons/hicolor"),
            Path.Combine(root, "var/lib/flatpak/exports/share/icons/hicolor"),
            Path.Combine(dirs.Data, "flatpak/exports/share/icons/hicolor"),
            Path.Combine(root, "usr/share/icons/breeze"),
            Path.Combine(root, "usr/share/icons/Adwaita"),
        ];
        _themes = themes.Where(Directory.Exists).ToList();
        _pixmaps = Path.Combine(root, "usr/share/pixmaps");
    }

    public string? Find(string icon)
    {
        if (icon.StartsWith('/'))
        {
            return Paths.Extension(icon) is "png" or "svg" && File.Exists(icon) ? icon : null;
        }
        if (icon.Contains('/'))
        {
            return null;
        }
        if (icon.EndsWith(".png", StringComparison.Ordinal) || icon.EndsWith(".svg", StringComparison.Ordinal))
        {
            icon = icon[..^4];
        }
        foreach (var theme in _themes)
        {
            foreach (var (size, extension) in Sizes)
            {
                var path = Path.Combine(theme, size, "apps", $"{icon}.{extension}");
                if (File.Exists(path))
                {
                    return path;
                }
            }
        }
        var breeze = _themes.Select(theme => Path.Combine(theme, "apps/48", $"{icon}.svg"));
        var pixmaps = new[] { "png", "svg" }.Select(extension => Path.Combine(_pixmaps, $"{icon}.{extension}"));
        return breeze.Concat(pixmaps).FirstOrDefault(File.Exists);
    }
}

public static class DesktopDescription
{
    /// <summary>Programs that only start something else and say nothing about the application.</summary>
    private static readonly HashSet<string> Wrappers =
    [
        "bash", "electron", "env", "flatpak", "gjs", "java", "node", "perl", "python", "python3", "sh", "snap", "wine",
        "xdg-open",
    ];

    private static string Plain(string text) =>
        string.Concat(text.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant));

    /// <summary>Takes the display name, description, icon and program from the entry that represents the package best.</summary>
    public static void Describe(Application app, IReadOnlyList<DesktopEntry> entries, IconFinder icons)
    {
        var id = Plain(app.PackageId);
        // Every tool of a suite can start the same program, so the name says more than the command.
        var main = entries
            .Where(entry => entry.Visible)
            .OrderBy(entry =>
            {
                string[] texts =
                [
                    entry.Name,
                    Path.GetFileNameWithoutExtension(entry.Path),
                    entry.Program() is { } program ? DesktopEntry.FileName(program) : string.Empty,
                ];
                var rank = Array.FindIndex(texts, text => Plain(text) == id);
                return rank < 0 ? 3 : rank;
            })
            .ThenBy(entry => entry.Name.Length)
            .ThenBy(entry => entry.Path, StringComparer.Ordinal)
            .FirstOrDefault();
        if (main is null)
        {
            return;
        }
        app.Name = main.Name;
        app.Description ??= main.Comment;
        app.Icon = main.Icon is { } icon ? icons.Find(icon) : null;
        foreach (var entry in entries)
        {
            app.DesktopEntries.Add(entry.Path);
            if (entry.Program() is { } program
                && DesktopEntry.FileName(program) is var name
                && !Wrappers.Contains(name)
                && !app.Executables.Contains(name))
            {
                app.Executables.Add(name);
            }
        }
        app.DesktopEntries.Sort(StringComparer.Ordinal);
    }
}
