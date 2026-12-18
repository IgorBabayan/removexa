// Copies a file tree without following links and checks the copy by content.

using System.Buffers.Binary;
using System.IO.Hashing;
using System.Runtime.InteropServices;
using System.Text;
using Removexa.Platform;

namespace Removexa.Quarantine;

public static partial class Tree
{
    /// <summary>Hash over names, kinds, permissions and contents, in a stable order.</summary>
    public static string Digest(string path)
    {
        var hasher = new XxHash128();
        HashInto(path, hasher, new byte[1 << 17]);
        return Convert.ToHexStringLower(hasher.GetCurrentHash());
    }

    /// <summary>The same hash for a block of bytes, for backups that are not files.</summary>
    public static string Digest(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(XxHash128.Hash(bytes));

    private static void HashInto(string path, XxHash128 hasher, byte[] buffer)
    {
        var stat = Fs.Stat(path);
        if (stat.IsLink)
        {
            hasher.Append("L"u8);
            Field(hasher, new FileInfo(path).LinkTarget ?? string.Empty);
        }
        else if (stat.IsDirectory)
        {
            hasher.Append("D"u8);
            Number(hasher, Mode(path, stat));
            foreach (var name in SortedNames(path))
            {
                Field(hasher, name);
                HashInto(Path.Combine(path, name), hasher, buffer);
            }
            hasher.Append("E"u8);
        }
        else if (stat.IsRegular)
        {
            hasher.Append("F"u8);
            Number(hasher, Mode(path, stat));
            Span<byte> length = stackalloc byte[8];
            BinaryPrimitives.WriteInt64LittleEndian(length, stat.Size);
            hasher.Append(length);
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
            int read;
            while ((read = file.Read(buffer)) > 0)
            {
                hasher.Append(buffer.AsSpan(0, read));
            }
        }
        else
        {
            throw Special(path);
        }
    }

    private static void Field(XxHash128 hasher, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        Span<byte> length = stackalloc byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(length, bytes.Length);
        hasher.Append(length);
        hasher.Append(bytes);
    }

    private static void Number(XxHash128 hasher, uint value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        hasher.Append(bytes);
    }

    private static string[] SortedNames(string directory)
    {
        var names = Directory.EnumerateFileSystemEntries(directory).Select(Path.GetFileName).OfType<string>().ToArray();
        Array.Sort(names, StringComparer.Ordinal);
        return names;
    }

    private static IOException Special(string path) => new($"{path} is a device, pipe or socket");

    private static uint Mode(string path, FileStat stat) =>
        OperatingSystem.IsWindows() ? (File.GetAttributes(path) & FileAttributes.ReadOnly) != 0 ? 1u : 0u : stat.Mode;

    /// <summary><paramref name="to"/> must not exist. Permissions and times are kept, and the owner too when running as root.</summary>
    public static void Copy(string from, string to)
    {
        var stat = Fs.Stat(from);
        if (stat.IsLink)
        {
            CopyLink(from, to);
            return;
        }
        if (stat.IsDirectory)
        {
            Directory.CreateDirectory(to);
            foreach (var entry in Directory.EnumerateFileSystemEntries(from))
            {
                Copy(entry, Path.Combine(to, Path.GetFileName(entry)));
            }
        }
        else if (stat.IsRegular)
        {
            using (var source = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1))
            using (var target = new FileStream(to, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1))
            {
                source.CopyTo(target, 1 << 17);
                target.Flush(flushToDisk: true);
            }
            File.SetLastWriteTimeUtc(to, DateTimeOffset.FromUnixTimeSeconds(stat.ModifiedAt).UtcDateTime);
        }
        else
        {
            throw Special(from);
        }
        if (OperatingSystem.IsWindows())
        {
            File.SetAttributes(to, File.GetAttributes(from));
        }
        else
        {
            // Only root can give files away; for everybody else the owner is the same already. Must come before the
            // permissions, because changing the owner clears the set-user-id bits.
            Fs.TryChown(to, stat.Uid, stat.Gid);
            File.SetUnixFileMode(to, (UnixFileMode)stat.Mode);
        }
    }

    private static void CopyLink(string from, string to)
    {
        var info = new FileInfo(from);
        var target = info.LinkTarget ?? throw new IOException($"{from} is a link without a readable target");
        if (OperatingSystem.IsWindows() && (info.Attributes & FileAttributes.Directory) != 0)
        {
            Directory.CreateSymbolicLink(to, target);
        }
        else
        {
            File.CreateSymbolicLink(to, target);
        }
    }

    /// <summary>
    /// Removes a file, a link or a whole directory. Links inside are removed, their targets are not, even when
    /// somebody swaps a directory for a link while this runs.
    /// </summary>
    public static void Remove(string path)
    {
        var stat = Fs.Stat(path);
        if (OperatingSystem.IsWindows())
        {
            RemoveWindows(path);
        }
        else if (stat.IsDirectory)
        {
            using (var directory = OpenDirectory(-100, path))
            {
                RemoveChildren(directory);
            }
            Directory.Delete(path, recursive: false);
        }
        else
        {
            File.Delete(path);
        }
    }

    // ----- Linux: every step names its file relative to an open directory, so no path is resolved twice -----

    private const int OReadOnly = 0;
    private const int OCloExec = 0x80000;
    private const int AtRemoveDirectory = 0x200;

    private static readonly int ODirectory =
        RuntimeInformation.ProcessArchitecture is Architecture.Arm64 or Architecture.Arm ? 0x4000 : 0x10000;

    private static readonly int ONoFollow =
        RuntimeInformation.ProcessArchitecture is Architecture.Arm64 or Architecture.Arm ? 0x8000 : 0x20000;

    private sealed class DirectoryHandle(int descriptor) : IDisposable
    {
        public int Descriptor { get; } = descriptor;

        public void Dispose() => _ = Close(Descriptor);
    }

    [LibraryImport("libc", EntryPoint = "openat", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int OpenAt(int directory, string path, int flags, int mode);

    [LibraryImport("libc", EntryPoint = "unlinkat", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int UnlinkAt(int directory, string path, int flags);

    [LibraryImport("libc", EntryPoint = "close")]
    private static partial int Close(int descriptor);

    private static DirectoryHandle? TryOpenDirectory(int parent, string name)
    {
        var descriptor = OpenAt(parent, name, OReadOnly | ODirectory | ONoFollow | OCloExec, 0);
        return descriptor >= 0 ? new DirectoryHandle(descriptor) : null;
    }

    private static DirectoryHandle OpenDirectory(int parent, string name) =>
        TryOpenDirectory(parent, name) ?? throw Fs.Error(name, Marshal.GetLastPInvokeError());

    private static void RemoveChildren(DirectoryHandle directory)
    {
        // This link always names the directory that is open, wherever its path points by now.
        var listing = $"/proc/self/fd/{directory.Descriptor}";
        foreach (var name in Directory.EnumerateFileSystemEntries(listing).Select(Path.GetFileName).OfType<string>().ToList())
        {
            // Opening fails for everything that is not a real directory, a link to one included.
            using var child = TryOpenDirectory(directory.Descriptor, name);
            if (child is not null)
            {
                RemoveChildren(child);
            }
            if (UnlinkAt(directory.Descriptor, name, child is null ? 0 : AtRemoveDirectory) != 0)
            {
                throw Fs.Error(name, Marshal.GetLastPInvokeError());
            }
        }
    }

    // ----- Windows: a directory is held open while it is emptied, so it cannot be replaced by a junction -----

    private static void RemoveWindows(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException();
        }
        bool directory;
        using (var handle = Fs.OpenForAttributes(path, share: 3))
        {
            var attributes = Fs.Information(handle, path).FileAttributes;
            directory = (attributes & Fs.DirectoryAttribute) != 0;
            if (directory && (attributes & Fs.ReparsePoint) == 0)
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries(path).ToList())
                {
                    RemoveWindows(entry);
                }
            }
        }
        // Installers like to mark their files as read-only.
        File.SetAttributes(path, File.GetAttributes(path) & ~FileAttributes.ReadOnly);
        if (directory)
        {
            Directory.Delete(path, recursive: false);
        }
        else
        {
            File.Delete(path);
        }
    }
}
