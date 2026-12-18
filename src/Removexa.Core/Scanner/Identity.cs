// Decides whether a file name belongs to an application.

using System.Text;
using Removexa.Core;

namespace Removexa.Scanner;

public enum MatchKind
{
    Identifier,
    Name,
    Partial,
}

/// <param name="Text">The identifier or name as the application wrote it.</param>
public readonly record struct Match(MatchKind Kind, string Text);

public sealed class Identity
{
    /// <summary>Names that many programs use. They identify nothing, however exact the match is.</summary>
    private static readonly HashSet<string> Generic =
    [
        "app", "application", "applications", "backup", "base", "bin", "browser", "cache", "calculator", "calendar",
        "client", "code", "common", "config", "core", "crashdumps", "data", "default", "desktop", "docs", "documents",
        "editor", "files", "fonts", "games", "help", "helper", "home", "icons", "java", "launcher", "lib", "local",
        "log", "logs", "mail", "main", "media", "music", "node", "notes", "openjdk", "package", "player", "plugins",
        "profile", "python", "python3", "recorder", "server", "service", "settings", "setup", "share", "software",
        "state", "store", "studio", "system", "temp", "terminal", "test", "tools", "uninstall", "update", "updater",
        "user", "video", "viewer", "web",
    ];

    /// <summary>Only extensions that decorate an identifier; <c>org.videolan.VLC</c> has none.</summary>
    private static readonly string[] Extensions =
        [".desktop", ".lnk", ".conf", ".ini", ".json", ".log", ".pacsave", ".exe"];

    /// <summary>Normalized identifier to the original.</summary>
    private readonly Dictionary<string, string> _identifiers;

    private readonly Dictionary<string, string> _names;

    /// <summary>Normalized identifiers and names of everything that is still installed.</summary>
    private readonly Dictionary<string, string> _others = [];

    /// <summary>Lowercase letters and digits only, so <c>VLC media player</c>, <c>vlc-media-player</c> and <c>VLCMediaPlayer</c> are equal.</summary>
    public static string Normalize(ReadOnlySpan<char> text)
    {
        var result = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (char.IsLetterOrDigit(c))
            {
                result.Append(char.ToLowerInvariant(c));
            }
        }
        return result.ToString();
    }

    /// <summary>Long and unusual enough to point at one product.</summary>
    public static bool IsSpecific(string text)
    {
        var normalized = Normalize(text);
        return normalized.Length >= 3 && !Generic.Contains(normalized);
    }

    public Identity(Traces traces, IReadOnlyList<Application> others)
    {
        static Dictionary<string, string> Map(List<string> list)
        {
            var map = new Dictionary<string, string>(list.Count);
            foreach (var text in list.Where(IsSpecific))
            {
                map[Normalize(text)] = text;
            }
            return map;
        }

        foreach (var app in others)
        {
            var other = Traces.FromApplication(app);
            foreach (var text in other.Identifiers.Concat(other.Names).Where(IsSpecific))
            {
                _others.TryAdd(Normalize(text), app.Name);
            }
        }
        _identifiers = Map(traces.Identifiers);
        _names = Map(traces.Names);
    }

    public Match? Matches(string fileName, bool partial)
    {
        var key = Normalize(StripExtension(fileName));
        if (_identifiers.TryGetValue(key, out var id))
        {
            return new Match(MatchKind.Identifier, id);
        }
        if (_names.TryGetValue(key, out var name))
        {
            return new Match(MatchKind.Name, name);
        }
        if (!partial)
        {
            return null;
        }
        // At least five characters, at the start of a word: "Discord" finds "discord-ptb", "Go" finds nothing.
        var starts = WordStarts(fileName);
        foreach (var (normalized, original) in _names.Concat(_identifiers))
        {
            if (normalized.Length >= 5 && starts.Exists(start => start.StartsWith(normalized, StringComparison.Ordinal)))
            {
                return new Match(MatchKind.Partial, original);
            }
        }
        return null;
    }

    /// <summary>The installed application that uses the same name.</summary>
    public string? ClaimedBy(string fileName) => _others.GetValueOrDefault(Normalize(StripExtension(fileName)));

    private static ReadOnlySpan<char> StripExtension(string name)
    {
        var text = name.AsSpan();
        if (text.StartsWith("."))
        {
            text = text[1..];
        }
        foreach (var extension in Extensions)
        {
            if (text.EndsWith(extension, StringComparison.Ordinal))
            {
                return text[..^extension.Length];
            }
        }
        return text;
    }

    /// <summary>The normalized rest of the name from each word start.</summary>
    private static List<string> WordStarts(string name)
    {
        var starts = new List<string>();
        var previous = ' ';
        for (var i = 0; i < name.Length; i++)
        {
            if (char.IsLetterOrDigit(name[i]) && !char.IsLetterOrDigit(previous))
            {
                starts.Add(Normalize(name.AsSpan(i)));
            }
            previous = name[i];
        }
        return starts;
    }
}
