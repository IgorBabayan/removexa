namespace Removexa.Platform;

/// <summary>
/// Path questions that are answered part by part, never by comparing text: <c>/opt/app</c> is not inside
/// <c>/opt/ap</c>. Paths are compared exactly as they are written; nothing in here touches the file system.
/// </summary>
public static class Paths
{
    private static readonly char[] Separators = OperatingSystem.IsWindows() ? ['\\', '/'] : ['/'];

    public static bool IsSeparator(char c) => c == '/' || (c == '\\' && OperatingSystem.IsWindows());

    /// <summary>The parts of a path. A root (<c>/</c> or <c>C:\</c>) is the first part.</summary>
    public static List<string> Parts(string path)
    {
        var parts = new List<string>();
        var rest = path.AsSpan();
        var root = Path.GetPathRoot(path);
        if (!string.IsNullOrEmpty(root))
        {
            parts.Add(root.TrimEnd(Separators) + Path.DirectorySeparatorChar);
            rest = rest[root.Length..];
        }
        foreach (var range in rest.SplitAny(Separators))
        {
            var part = rest[range];
            if (part.Length > 0 && !part.SequenceEqual("."))
            {
                parts.Add(part.ToString());
            }
        }
        return parts;
    }

    /// <summary>Whether <paramref name="path"/> is <paramref name="parent"/> itself or lies below it.</summary>
    public static bool StartsWith(string path, string parent)
    {
        var (parts, wanted) = (Parts(path), Parts(parent));
        if (wanted.Count > parts.Count)
        {
            return false;
        }
        for (var i = 0; i < wanted.Count; i++)
        {
            if (!string.Equals(parts[i], wanted[i], StringComparison.Ordinal))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>What follows <paramref name="parent"/> in <paramref name="path"/>; <c>null</c> when it is not below it or the same.</summary>
    public static List<string>? Below(string path, string parent)
    {
        var (parts, wanted) = (Parts(path), Parts(parent));
        if (wanted.Count >= parts.Count || !StartsWith(path, parent))
        {
            return null;
        }
        return parts.GetRange(wanted.Count, parts.Count - wanted.Count);
    }

    /// <summary>Whether the last parts of <paramref name="path"/> are those of <paramref name="tail"/>.</summary>
    public static bool EndsWith(string path, string tail)
    {
        var (parts, wanted) = (Parts(path), Parts(tail));
        if (wanted.Count > parts.Count)
        {
            return false;
        }
        for (var i = 1; i <= wanted.Count; i++)
        {
            if (!string.Equals(parts[^i], wanted[^i], StringComparison.Ordinal))
            {
                return false;
            }
        }
        return true;
    }

    public static string? Parent(string path) => Path.GetDirectoryName(path);

    public static string FileName(string path) => Path.GetFileName(path);

    /// <summary>The path and every directory above it, up to the root.</summary>
    public static IEnumerable<string> Ancestors(string path)
    {
        for (var current = path; !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
        {
            yield return current;
        }
    }

    /// <summary>The extension without the dot, in lower case; empty when there is none.</summary>
    public static string Extension(string path)
    {
        var extension = Path.GetExtension(path);
        return extension.Length > 1 ? extension[1..].ToLowerInvariant() : string.Empty;
    }

    /// <summary>Exists as a file, a directory or a link, even a broken one.</summary>
    public static bool Exists(string path) => Fs.TryStat(path) is not null;
}
