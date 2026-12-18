// Recognises files that people create or could not replace.

namespace Removexa.Scanner;

public static class Personal
{
    private static readonly (string[] Names, string Reason)[] Names =
    [
        (["login data", "logins.json", "key4.db", "places.sqlite", "cookies", "cookies.sqlite", "profiles.ini"],
            "It contains a browser profile"),
        (["save", "saves", "savegames", "saved games", "savedata", "userdata"], "It may contain saved games"),
        (["documents", "projects", "workspaces", "notebooks", "vaults", "backups"],
            "It may contain your documents or projects"),
        (["music", "pictures", "photos", "videos", "recordings", "screenshots"], "It may contain personal media"),
    ];

    private static readonly (string[] Extensions, string Reason)[] Extensions =
    [
        (["kdbx", "kdb", "psafe3", "pem", "ppk", "gpg", "p12", "pfx"], "It contains passwords or keys"),
        (["doc", "docx", "odt", "ods", "xlsx", "pptx", "pdf", "psd", "blend", "kra"], "It contains documents"),
        (["sav", "save", "ess"], "It may contain saved games"),
        (["jpg", "jpeg", "mp3", "mp4", "mkv", "flac", "wav", "raw"], "It contains personal media"),
    ];

    /// <summary>Looks two levels deep, which is where profiles and save folders are. Never reads file contents.</summary>
    public static string? Find(string path, bool isLink)
    {
        var budget = 4000;
        return isLink ? null : Look(path, 2, ref budget);
    }

    private static string? Look(string directory, int depth, ref int budget)
    {
        var below = new List<string>();
        IEnumerable<FileSystemInfo> entries;
        try
        {
            entries = new DirectoryInfo(directory).EnumerateFileSystemInfos();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        try
        {
            foreach (var entry in entries)
            {
                if (budget == 0)
                {
                    return null;
                }
                budget--;
                var name = entry.Name.ToLowerInvariant();
                foreach (var (names, reason) in Names)
                {
                    if (Array.IndexOf(names, name) >= 0)
                    {
                        return reason;
                    }
                }
                var isDirectory = (entry.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint))
                    == FileAttributes.Directory;
                if (isDirectory && depth > 1)
                {
                    below.Add(entry.FullName);
                }
                else if (!isDirectory && name.LastIndexOf('.') is var dot and >= 0)
                {
                    var extension = name[(dot + 1)..];
                    foreach (var (extensions, reason) in Extensions)
                    {
                        if (Array.IndexOf(extensions, extension) >= 0)
                        {
                            return reason;
                        }
                    }
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        foreach (var next in below)
        {
            if (Look(next, depth - 1, ref budget) is { } reason)
            {
                return reason;
            }
        }
        return null;
    }
}
