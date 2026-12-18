// Base directories of the current user and the system. Tests build their own over a temporary directory.

namespace Removexa.Platform;

public sealed record Dirs
{
    public required string Home { get; init; }

    /// <summary><c>$XDG_CONFIG_HOME</c>, or <c>%APPDATA%</c>.</summary>
    public required string Config { get; init; }

    /// <summary><c>$XDG_DATA_HOME</c>, or <c>%LOCALAPPDATA%</c>.</summary>
    public required string Data { get; init; }

    /// <summary><c>$XDG_CACHE_HOME</c>, or <c>%LOCALAPPDATA%</c>.</summary>
    public required string Cache { get; init; }

    /// <summary><c>$XDG_STATE_HOME</c>, or <c>%USERPROFILE%\AppData\LocalLow</c>.</summary>
    public required string State { get; init; }

    /// <summary><c>/</c>, or <c>%SystemDrive%\</c>.</summary>
    public required string SystemRoot { get; init; }

    /// <summary>Program Files directories; empty on Linux.</summary>
    public IReadOnlyList<string> ProgramFiles { get; init; } = [];

    /// <summary><c>%ProgramData%</c>; <c>/var/lib</c> on Linux.</summary>
    public required string ProgramData { get; init; }

    /// <summary>
    /// Symbolic links in the base directories themselves (a home on another volume, for example) are resolved once
    /// here. Below them, links are never followed.
    /// </summary>
    public static Dirs? Detect()
    {
        static string? Absolute(string name) =>
            Environment.GetEnvironmentVariable(name) is { Length: > 0 } value && Path.IsPathFullyQualified(value)
                ? value
                : null;

        if (!OperatingSystem.IsWindows())
        {
            if (Absolute("HOME") is not { } found)
            {
                return null;
            }
            var home = Canonical(found);
            string Base(string name, string fallback) => Canonical(Absolute(name) ?? Path.Combine(home, fallback));
            return new Dirs
            {
                Home = home,
                Config = Base("XDG_CONFIG_HOME", ".config"),
                Data = Base("XDG_DATA_HOME", ".local/share"),
                Cache = Base("XDG_CACHE_HOME", ".cache"),
                State = Base("XDG_STATE_HOME", ".local/state"),
                SystemRoot = "/",
                ProgramData = "/var/lib",
            };
        }

        if (Absolute("USERPROFILE") is not { } profile)
        {
            return null;
        }
        var user = Canonical(profile);
        var local = Canonical(Absolute("LOCALAPPDATA") ?? Path.Combine(user, "AppData", "Local"));
        var programFiles = new List<string>();
        foreach (var name in (string[])["ProgramW6432", "ProgramFiles", "ProgramFiles(x86)"])
        {
            if (Absolute(name) is { } value && Canonical(value) is var path && !programFiles.Contains(path))
            {
                programFiles.Add(path);
            }
        }
        return new Dirs
        {
            Home = user,
            Config = Canonical(Absolute("APPDATA") ?? Path.Combine(user, "AppData", "Roaming")),
            Data = local,
            Cache = local,
            State = Path.Combine(user, "AppData", "LocalLow"),
            SystemRoot = (Environment.GetEnvironmentVariable("SystemDrive") ?? "C:") + "\\",
            ProgramFiles = programFiles,
            ProgramData = Canonical(Absolute("ProgramData") ?? @"C:\ProgramData"),
        };
    }

    /// <summary>Where Removexa keeps its own data.</summary>
    public string AppData() => Path.Combine(Data, OperatingSystem.IsWindows() ? "Removexa" : "removexa");

    /// <summary>The path with every link in it resolved; the path itself when it does not exist.</summary>
    public static string Canonical(string path)
    {
        try
        {
            var current = Path.GetFullPath(path);
            // Links are resolved from the root down, because a link can point into another link.
            for (var depth = 0; depth < 40; depth++)
            {
                var resolved = ResolveFirstLink(current);
                if (resolved is null)
                {
                    return current;
                }
                current = resolved;
            }
            return current;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return path;
        }
    }

    private static string? ResolveFirstLink(string path)
    {
        var parts = Paths.Parts(path);
        var current = parts.Count > 0 ? parts[0] : string.Empty;
        for (var i = 1; i < parts.Count; i++)
        {
            current = Path.Combine(current, parts[i]);
            var info = new FileInfo(current);
            if (info.LinkTarget is { } target)
            {
                var resolved = Path.GetFullPath(target, Path.GetDirectoryName(current) ?? current);
                return Path.Combine([resolved, .. parts.Skip(i + 1)]);
            }
        }
        return null;
    }
}
