// File system facts that .NET does not expose: the identity of a file, and its kind without following a link.

using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;
using Removexa.Core;

namespace Removexa.Platform;

/// <summary>What <c>lstat</c> tells about one object. A link is described itself, never its target.</summary>
public readonly record struct FileStat(
    ulong Device,
    ulong Inode,
    uint Mode,
    uint Uid,
    uint Gid,
    long Size,
    long ModifiedAt,
    bool IsDirectory,
    bool IsLink,
    bool IsRegular)
{
    public Stamp Stamp => new(Device, Inode, IsDirectory);
}

/// <summary>The target of a rename is on another volume.</summary>
public sealed class CrossDeviceException(string path) : IOException($"{path} is on another volume");

public static partial class Fs
{
    /// <summary>Like <see cref="Stat"/>, but <c>null</c> when the object does not exist or cannot be read.</summary>
    public static FileStat? TryStat(string path)
    {
        try
        {
            return Stat(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Identity and kind of the object at <paramref name="path"/>, without following a link.</summary>
    public static FileStat Stat(string path) =>
        OperatingSystem.IsWindows() ? WindowsStat(path) : LinuxStat(path);

    /// <summary>Identity of the object at <paramref name="path"/>, without following a link.</summary>
    public static Stamp Stamp(string path) => Stat(path).Stamp;

    /// <summary>The names in a directory. Names that are not valid Unicode cannot be told apart and are left out.</summary>
    public static List<string> ChildNames(string directory)
    {
        var names = new List<string>();
        try
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
            {
                var name = Path.GetFileName(entry);
                if (!name.Contains('\uFFFD'))
                {
                    names.Add(name);
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
        return names;
    }

    /// <summary>The message of an I/O error with the operating system's own words.</summary>
    internal static IOException Error(string path, int code) =>
        code switch
        {
            2 => new FileNotFoundException(new Win32Exception(code).Message, path),
            _ => new IOException($"{path}: {new Win32Exception(code).Message}", code),
        };

    /// <summary>
    /// Renames within one volume, in one atomic step. Unlike <see cref="Directory.Move"/> it never falls back to
    /// copying; another volume is reported as <see cref="CrossDeviceException"/>.
    /// </summary>
    public static void Rename(string from, string to)
    {
        if (OperatingSystem.IsWindows())
        {
            const uint ReplaceExisting = 1;
            if (!MoveFileEx(from, to, ReplaceExisting))
            {
                var code = Marshal.GetLastPInvokeError();
                const int NotSameDevice = 17;
                throw code == NotSameDevice ? new CrossDeviceException(from) : Error(from, code);
            }
        }
        else if (LinuxRename(from, to) != 0)
        {
            var code = Marshal.GetLastPInvokeError();
            const int CrossDevice = 18;
            throw code == CrossDevice ? new CrossDeviceException(from) : Error(from, code);
        }
    }

    /// <summary>Gives a file to another user, like <c>lchown</c>. Only root can; for everybody else it does nothing.</summary>
    public static void TryChown(string path, uint user, uint group)
    {
        if (!OperatingSystem.IsWindows())
        {
            _ = LinuxLchown(path, user, group);
        }
    }

    [LibraryImport("libc", EntryPoint = "rename", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int LinuxRename(string from, string to);

    [LibraryImport("libc", EntryPoint = "lchown", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int LinuxLchown(string path, uint user, uint group);

    [LibraryImport("kernel32", EntryPoint = "MoveFileExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool MoveFileEx(string from, string to, uint flags);

    // ----- Linux -----

    private const int AtFdCwd = -100;
    private const int AtSymlinkNoFollow = 0x100;
    private const uint StatxBasicStats = 0x7ff;
    private const uint FormatMask = 0xF000;
    private const uint Directory_ = 0x4000;
    private const uint Link = 0xA000;
    private const uint Regular = 0x8000;

    // statx has the same layout on every architecture, which the older stat structures have not.
    [LibraryImport("libc", EntryPoint = "statx", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static unsafe partial int LinuxStatx(int directory, string path, int flags, uint mask, byte* buffer);

    internal static unsafe FileStat LinuxStat(string path)
    {
        var buffer = stackalloc byte[256];
        if (LinuxStatx(AtFdCwd, path, AtSymlinkNoFollow, StatxBasicStats, buffer) != 0)
        {
            throw Error(path, Marshal.GetLastPInvokeError());
        }
        var data = new ReadOnlySpan<byte>(buffer, 256);
        var mode = BinaryPrimitives.ReadUInt16LittleEndian(data[28..]);
        var kind = mode & FormatMask;
        ulong major = BinaryPrimitives.ReadUInt32LittleEndian(data[136..]);
        ulong minor = BinaryPrimitives.ReadUInt32LittleEndian(data[140..]);
        return new FileStat(
            Device: major << 32 | minor,
            Inode: BinaryPrimitives.ReadUInt64LittleEndian(data[32..]),
            Mode: mode & 0xFFFu,
            Uid: BinaryPrimitives.ReadUInt32LittleEndian(data[20..]),
            Gid: BinaryPrimitives.ReadUInt32LittleEndian(data[24..]),
            Size: (long)BinaryPrimitives.ReadUInt64LittleEndian(data[40..]),
            ModifiedAt: BinaryPrimitives.ReadInt64LittleEndian(data[112..]),
            IsDirectory: kind == Directory_,
            IsLink: kind == Link,
            IsRegular: kind == Regular);
    }

    // ----- Windows -----

    private const uint FileReadAttributes = 0x80;
    private const uint BackupSemanticsOpenReparsePoint = 0x0220_0000;
    private const uint OpenExisting = 3;
    internal const uint ReparsePoint = 0x400;
    internal const uint DirectoryAttribute = 0x10;

    /// <summary>
    /// BY_HANDLE_FILE_INFORMATION. Its times are FILETIME values, two 32-bit halves that are aligned to four bytes, so
    /// the 64-bit fields here must not be moved to a multiple of eight.
    /// </summary>
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public long CreationTime;
        public long LastAccessTime;
        public long LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [LibraryImport("kernel32", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFile(
        string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandle(SafeFileHandle file, out ByHandleFileInformation information);

    /// <summary>
    /// Opens a file, a directory or a link itself for reading its attributes. With <paramref name="share"/> 3
    /// (read and write, without delete) nobody can rename or replace it while the handle is open.
    /// </summary>
    [SupportedOSPlatform("windows")]
    internal static SafeFileHandle OpenForAttributes(string path, uint share)
    {
        var handle = CreateFile(path, FileReadAttributes, share, 0, OpenExisting, BackupSemanticsOpenReparsePoint, 0);
        if (handle.IsInvalid)
        {
            var code = Marshal.GetLastPInvokeError();
            handle.Dispose();
            throw Error(path, code);
        }
        return handle;
    }

    [SupportedOSPlatform("windows")]
    internal static ByHandleFileInformation Information(SafeFileHandle handle, string path) =>
        GetFileInformationByHandle(handle, out var information)
            ? information
            : throw Error(path, Marshal.GetLastPInvokeError());

    private static FileStat WindowsStat(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException();
        }
        using var handle = OpenForAttributes(path, share: 7);
        var info = Information(handle, path);
        // Symbolic links, junctions and every other reparse point are links here.
        var link = (info.FileAttributes & ReparsePoint) != 0;
        var directory = (info.FileAttributes & DirectoryAttribute) != 0 && !link;
        return new FileStat(
            Device: info.VolumeSerialNumber,
            Inode: (ulong)info.FileIndexHigh << 32 | info.FileIndexLow,
            Mode: 0,
            Uid: 0,
            Gid: 0,
            Size: (long)((ulong)info.FileSizeHigh << 32 | info.FileSizeLow),
            ModifiedAt: DateTimeOffset.FromFileTime(info.LastWriteTime).ToUnixTimeSeconds(),
            IsDirectory: directory,
            IsLink: link,
            IsRegular: !directory && !link);
    }
}
