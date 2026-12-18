// Disk usage without following links.

using System.IO.Enumeration;
using Removexa.Core;
using Removexa.Platform;

namespace Removexa.Scanner;

public static class Measure
{
    private static readonly EnumerationOptions Everything = new()
    {
        AttributesToSkip = 0,
        IgnoreInaccessible = false,
        RecurseSubdirectories = false,
        ReturnSpecialDirectories = false,
    };

    /// <summary>What one directory entry adds: its size, or the directory to look into.</summary>
    private readonly record struct Entry(long Size, string? Directory);

    /// <summary>
    /// Logical size of everything below <paramref name="path"/>, without the <paramref name="skip"/> directories.
    /// <c>null</c> when it was cancelled, when a part could not be read or when the limit was reached: a wrong
    /// number would be worse than none.
    /// </summary>
    public static long? Size(string path, IReadOnlyCollection<string> skip, long maxEntries, CancelToken cancel)
    {
        if (Fs.TryStat(path) is not { } stat)
        {
            return null;
        }
        if (!stat.IsDirectory)
        {
            return stat.Size;
        }
        long total = 0;
        long entries = 0;
        var stack = new Stack<string>();
        stack.Push(path);
        try
        {
            while (stack.TryPop(out var directory))
            {
                if (cancel.IsCancelled)
                {
                    return null;
                }
                // The entries come with their own metadata, so no file is opened and no link is followed.
                var found = new FileSystemEnumerable<Entry>(
                    directory,
                    static (ref FileSystemEntry entry) =>
                        entry.IsDirectory && (entry.Attributes & FileAttributes.ReparsePoint) == 0
                            ? new Entry(0, entry.ToFullPath())
                            : new Entry(entry.Length, null),
                    Everything);
                foreach (var entry in found)
                {
                    if (++entries > maxEntries)
                    {
                        return null;
                    }
                    if (entry.Directory is null)
                    {
                        total += entry.Size;
                    }
                    else if (!skip.Contains(entry.Directory))
                    {
                        stack.Push(entry.Directory);
                    }
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        return total;
    }
}
