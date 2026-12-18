// Race-free access to one file system object.
//
// Checking a path and then using it leaves a gap in which somebody can replace a parent directory with a link. An
// Anchor closes it: every parent directory is opened without following links and stays open while the object is
// used, so the object cannot move elsewhere in between.

using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Removexa.Core;

namespace Removexa.Platform;

public sealed partial class Anchor : IDisposable
{
    private readonly List<SafeHandle> _parents;

    /// <summary>Valid only as long as the anchor lives.</summary>
    public string Path { get; }

    private Anchor(string path, List<SafeHandle> parents)
    {
        Path = path;
        _parents = parents;
    }

    public Stamp Stamp() => Fs.Stamp(Path);

    public void Dispose() => _parents.ForEach(handle => handle.Dispose());

    /// <summary>
    /// Fails when any parent directory is a symbolic link, a junction or another reparse point. The object itself
    /// may be a link; it is then handled as a link.
    /// </summary>
    public static Anchor Open(string path) => OperatingSystem.IsWindows() ? OpenWindows(path) : OpenLinux(path);

    private static IOException Invalid(string message) => new(message);

    // ----- Linux -----

    private const int OPath = 0x200000;
    private const int OCloExec = 0x80000;

    // These two differ between the processor architectures.
    private static readonly int ODirectory =
        RuntimeInformation.ProcessArchitecture is Architecture.Arm64 or Architecture.Arm ? 0x4000 : 0x10000;

    private static readonly int ONoFollow =
        RuntimeInformation.ProcessArchitecture is Architecture.Arm64 or Architecture.Arm ? 0x8000 : 0x20000;

    private sealed class Descriptor() : SafeHandleZeroOrMinusOneIsInvalid(true)
    {
        public Descriptor(int descriptor)
            : this() => SetHandle(descriptor);

        public int Value => (int)handle;

        public override bool IsInvalid => handle < 0;

        protected override bool ReleaseHandle() => CloseDescriptor((int)handle) == 0;
    }

    [LibraryImport("libc", EntryPoint = "openat", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int OpenAt(int directory, string path, int flags, int mode);

    [LibraryImport("libc", EntryPoint = "close")]
    private static partial int CloseDescriptor(int descriptor);

    private static Anchor OpenLinux(string path)
    {
        if (!path.StartsWith('/'))
        {
            throw Invalid("not an absolute path");
        }
        var parts = path.Split('/')[1..];
        if (parts.Length == 0 || parts.Any(part => part is "" or "." or ".."))
        {
            throw Invalid("not a plain file path");
        }
        var flags = OPath | ONoFollow | ODirectory | OCloExec;
        var directory = OpenDirectory(-100, "/", flags);
        try
        {
            foreach (var part in parts[..^1])
            {
                var next = OpenDirectory(directory.Value, part, flags);
                directory.Dispose();
                directory = next;
            }
        }
        catch
        {
            directory.Dispose();
            throw;
        }
        // The kernel resolves this link to the open directory itself, whatever its path is by now.
        return new Anchor($"/proc/self/fd/{directory.Value}/{parts[^1]}", [directory]);
    }

    private static Descriptor OpenDirectory(int parent, string name, int flags)
    {
        var descriptor = OpenAt(parent, name, flags, 0);
        return descriptor >= 0 ? new Descriptor(descriptor) : throw Fs.Error(name, Marshal.GetLastPInvokeError());
    }

    // ----- Windows -----

    private static Anchor OpenWindows(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException();
        }
        if (!System.IO.Path.IsPathFullyQualified(path) || System.IO.Path.GetFileName(path).Length == 0)
        {
            throw Invalid("not an absolute file path");
        }
        var parents = new List<SafeHandle>();
        try
        {
            foreach (var directory in Paths.Ancestors(path).Skip(1))
            {
                // Without FILE_SHARE_DELETE nobody can rename or replace the directory while the handle is open.
                var handle = Fs.OpenForAttributes(directory, share: 3);
                parents.Add(handle);
                if ((Fs.Information(handle, directory).FileAttributes & Fs.ReparsePoint) != 0)
                {
                    throw Invalid("a parent directory is a link");
                }
            }
        }
        catch
        {
            parents.ForEach(handle => handle.Dispose());
            throw;
        }
        return new Anchor(path, parents);
    }
}
