// One quarantine directory: `<root>/<session>/<item>/{manifest.json, data | registry.json}`. The user's own lives in
// the application data directory, the protected one belongs to the helper.

using System.Text.Json;
using Removexa.Core;
using Removexa.Platform;

namespace Removexa.Quarantine;

public enum ManifestState
{
    /// <summary>Written before anything moves. After a crash the original decides what happened.</summary>
    Preparing,
    Stored,
}

public sealed record Manifest
{
    public uint Version { get; init; }
    public ManifestState State { get; init; }
    public required string Session { get; init; }
    public uint Item { get; init; }
    public AppId App { get; init; }
    public string AppName { get; init; } = string.Empty;
    public required Location Origin { get; init; }
    public long Size { get; init; }
    public long StoredAt { get; init; }

    /// <summary>Content hash when the item had to be copied. A move within one volume keeps the very same file.</summary>
    public string? Digest { get; init; }
}

/// <param name="system">Belongs to the helper: accepts system locations only, while the user's store accepts user locations only.</param>
public sealed class Store(string root, Dirs dirs, bool system)
{
    private const uint Version = 1;
    public const string ManifestName = "manifest.json";
    private const string Data = "data";
    private const string RegistryFile = "registry.json";

    public string Root { get; } = root;

    private static FailureException Other(string context, Exception error) =>
        new(FailureKind.Other, $"{context}: {error.Message}");

    private static bool IsIo(Exception error) => error is IOException or UnauthorizedAccessException;

    private string Slot(string session, uint item) => Util.IsValidId(session)
        ? Path.Combine(Root, session, item.Text())
        : throw new FailureException(Failure.Refused("invalid session id"));

    private void CheckLocation(Location location)
    {
        var refusal = location switch
        {
            Location.OnDisk file when system => Policy.CheckSystemPath(file.Path, dirs)?.ToString(),
            Location.OnDisk file => Policy.CheckUserPath(file.Path, dirs)?.ToString(),
            Location.RegistryKey key => CheckHive(key.Path.Hive) ?? Policy.CheckRegistryKey(key.Path.Key)?.ToString(),
            Location.RegistryValue value =>
                CheckHive(value.Path.Hive) ?? Policy.CheckRegistryValue(value.Path.Key)?.ToString(),
            _ => "services and scheduled tasks are only reported",
        };
        if (refusal is not null)
        {
            throw new FailureException(Failure.Refused(refusal));
        }
    }

    /// <summary>The elevated helper can run under another account, whose HKCU is not the user's.</summary>
    private string? CheckHive(Hive hive) =>
        system == (hive == Hive.LocalMachine) ? null : "wrong registry hive for this quarantine";

    /// <summary>Backs up one approved leftover, verifies the backup and removes the original. On any error the original stays.</summary>
    public QuarantineEntry StoreItem(string session, AppId app, string appName, Leftover item)
    {
        CheckLocation(item.Location);
        if (item.ReportOnly is { } reason)
        {
            throw new FailureException(Failure.Refused(reason));
        }
        if (item.Location is not Location.OnDisk file)
        {
            return StoreRegistry(session, app, appName, item);
        }
        var expected = item.Stamp
            ?? throw new FailureException(Failure.Refused("the item was not identified by a scan"));
        return StorePath(session, app, appName, item.Id, file.Path, expected);
    }

    /// <summary>
    /// An AppImage is the application itself: one file that the user chose to uninstall, wherever it is stored. Every
    /// other file is refused by its content.
    /// </summary>
    public QuarantineEntry StoreAppImage(string session, AppId app, string appName, string path)
    {
        if (system || !Paths.StartsWith(path, dirs.Home) || !IsAppImage(path))
        {
            throw new FailureException(Failure.Refused($"{path} is not an AppImage in your home directory"));
        }
        Stamp expected;
        try
        {
            expected = Fs.Stamp(path);
        }
        catch (Exception error) when (IsIo(error))
        {
            throw Other("The AppImage could not be read", error);
        }
        return StorePath(session, app, appName, 0, path, expected);
    }

    private QuarantineEntry StorePath(string session, AppId app, string appName, uint item, string path, Stamp expected)
    {
        Anchor anchor;
        try
        {
            anchor = Anchor.Open(path);
        }
        catch (Exception error) when (IsIo(error))
        {
            throw Other("The item could not be opened safely", error);
        }
        using (anchor)
        {
            Stamp current;
            try
            {
                current = anchor.Stamp();
            }
            catch (Exception error) when (IsIo(error))
            {
                throw Other("The item is gone or cannot be read", error);
            }
            if (current != expected)
            {
                throw new FailureException(
                    Failure.Conflict("It was replaced since the scan. Scan again before removing it"));
            }
            var size = TreeSize(anchor.Path);
            var slot = Slot(session, item);
            var manifest = new Manifest
            {
                Version = Version,
                State = ManifestState.Preparing,
                Session = session,
                Item = item,
                App = app,
                AppName = appName,
                Origin = new Location.OnDisk(path),
                Size = size,
                StoredAt = Util.UnixNow(),
            };
            PrepareSlot(slot, manifest);
            var data = Path.Combine(slot, Data);
            try
            {
                var digest = Move(anchor, data, size, expected);
                manifest = manifest with { Digest = digest, State = ManifestState.Stored };
            }
            catch (FailureException)
            {
                // Only an incomplete copy can be left here, because a completed move never fails.
                if (Fs.TryStat(anchor.Path) is not null)
                {
                    TryDeleteDirectory(slot);
                }
                throw;
            }
            // A failure here loses nothing: `Recover` finishes a prepared slot whose original is gone.
            try
            {
                WriteManifest(slot, manifest);
            }
            catch (Exception error) when (IsIo(error))
            {
                Log.Error($"the quarantine manifest could not be completed: {error.Message}");
            }
            return Entry(manifest, slot);
        }
    }

    /// <summary>The content hash when the item had to be copied, otherwise <c>null</c>.</summary>
    private string? Move(Anchor anchor, string data, long size, Stamp expected)
    {
        try
        {
            // Same volume: one atomic step, the file never exists in neither place.
            Fs.Rename(anchor.Path, data);
        }
        catch (CrossDeviceException)
        {
            return CopyOut(anchor, data, size);
        }
        catch (Exception error) when (IsIo(error))
        {
            throw Other("It could not be moved to quarantine", error);
        }
        if (Fs.TryStat(data)?.Stamp == expected)
        {
            return null;
        }
        // Somebody exchanged the item in the last moment. Put it back untouched.
        try
        {
            Fs.Rename(data, anchor.Path);
        }
        catch (Exception error) when (IsIo(error))
        {
            Log.Error($"an exchanged item could not be put back: {error.Message}");
        }
        throw new FailureException(Failure.Conflict("It was replaced while it was being moved"));
    }

    /// <summary>Other volume: copy, compare the contents, and only then remove the original.</summary>
    internal string CopyOut(Anchor anchor, string data, long size)
    {
        // Some room has to stay for the system itself.
        const long Reserve = 200_000_000;
        if (Disk.FreeSpace(Root) < size + Reserve)
        {
            throw new FailureException(FailureKind.NoSpace, $"the backup needs {Util.FormatSize(size)}");
        }
        string backup;
        string original;
        try
        {
            Tree.Copy(anchor.Path, data);
        }
        catch (Exception error) when (IsIo(error))
        {
            throw Other("The backup failed, the original was kept", error);
        }
        try
        {
            backup = Tree.Digest(data);
        }
        catch (Exception error) when (IsIo(error))
        {
            throw Other("The backup could not be read back", error);
        }
        try
        {
            original = Tree.Digest(anchor.Path);
        }
        catch (Exception error) when (IsIo(error))
        {
            throw Other("The original could not be read", error);
        }
        if (backup != original)
        {
            throw new FailureException(
                Failure.Unverified("The backup does not match the original, which was kept"));
        }
        try
        {
            Tree.Remove(anchor.Path);
        }
        catch (Exception error) when (IsIo(error))
        {
            // Part of it may be gone already, so the complete backup has to survive: bring back what is missing.
            if (TryDigest(anchor.Path) != original)
            {
                try
                {
                    if (Fs.TryStat(anchor.Path) is not null)
                    {
                        Tree.Remove(anchor.Path);
                    }
                    Tree.Copy(data, anchor.Path);
                }
                catch (Exception again) when (IsIo(again))
                {
                    throw Other("It was removed only in part and could not be put back", again);
                }
            }
            throw Other("It is in use or cannot be removed", error);
        }
        return original;
    }

    private static string? TryDigest(string path)
    {
        try
        {
            return Tree.Digest(path);
        }
        catch (Exception error) when (IsIo(error))
        {
            return null;
        }
    }

    private void PrepareSlot(string slot, Manifest manifest)
    {
        if (Directory.Exists(slot) || File.Exists(slot))
        {
            throw new FailureException(Failure.Conflict("This item is in quarantine already"));
        }
        try
        {
            Directory.CreateDirectory(Root);
            Restrict(Root);
            Directory.CreateDirectory(slot);
            WriteManifest(slot, manifest);
        }
        catch (Exception error) when (IsIo(error))
        {
            throw Other("The quarantine is not writable", error);
        }
    }

    private QuarantineEntry StoreRegistry(string session, AppId app, string appName, Leftover item)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new FailureException(Failure.Refused("there is no registry on this system"));
        }
        static FailureException Failed(string context, RegistryException error) =>
            new(FailureKind.Other, $"{context}: {error.Message}");

        RegistryBackup backup;
        try
        {
            backup = RegistryStore.Export(item.Location);
        }
        catch (RegistryException error)
        {
            throw Failed("The registry entry could not be read", error);
        }
        var bytes = JsonSerializer.SerializeToUtf8Bytes(backup, CoreJson.Default.RegistryBackup);
        var slot = Slot(session, item.Id);
        var manifest = new Manifest
        {
            Version = Version,
            State = ManifestState.Preparing,
            Session = session,
            Item = item.Id,
            App = app,
            AppName = appName,
            Origin = item.Location,
            Size = bytes.Length,
            StoredAt = Util.UnixNow(),
            Digest = Tree.Digest(bytes),
        };
        PrepareSlot(slot, manifest);
        try
        {
            var file = Path.Combine(slot, RegistryFile);
            byte[] read;
            try
            {
                WriteSynced(file, bytes);
                read = File.ReadAllBytes(file);
            }
            catch (Exception error) when (IsIo(error))
            {
                throw Other("The registry backup could not be written", error);
            }
            try
            {
                // The registry is read a second time: what is stored has to be what is there right now.
                var live = JsonSerializer.SerializeToUtf8Bytes(
                    RegistryStore.Export(item.Location), CoreJson.Default.RegistryBackup);
                if (!read.AsSpan().SequenceEqual(live))
                {
                    throw new FailureException(
                        Failure.Unverified("The registry backup does not match the original, which was kept"));
                }
            }
            catch (RegistryException error)
            {
                throw Failed("The registry entry could not be read again", error);
            }
            try
            {
                RegistryStore.Remove(item.Location);
            }
            catch (RegistryException error)
            {
                throw Failed("The registry entry could not be removed", error);
            }
        }
        catch (FailureException)
        {
            // A key can be removed in part; putting the backup back is always right then.
            if (OperatingSystem.IsWindows())
            {
                try
                {
                    RegistryStore.Import(item.Location, backup);
                }
                catch (RegistryException)
                {
                }
            }
            TryDeleteDirectory(slot);
            throw;
        }
        manifest = manifest with { State = ManifestState.Stored };
        try
        {
            WriteManifest(slot, manifest);
        }
        catch (Exception error) when (IsIo(error))
        {
            Log.Error($"the quarantine manifest could not be completed: {error.Message}");
        }
        return Entry(manifest, slot);
    }

    private QuarantineEntry Entry(Manifest manifest, string backup) => new()
    {
        Session = manifest.Session,
        Item = manifest.Item,
        App = manifest.App,
        AppName = manifest.AppName,
        Origin = manifest.Origin,
        Size = manifest.Size,
        StoredAt = manifest.StoredAt,
        System = system,
        Backup = backup,
    };

    private (string Slot, Manifest Manifest) Read(string session, uint item)
    {
        var slot = Slot(session, item);
        Manifest manifest;
        try
        {
            manifest = ReadManifest(slot);
        }
        catch (Exception error) when (IsIo(error) || error is JsonException or NotSupportedException)
        {
            throw Other("The quarantine manifest could not be read", error);
        }
        // The place in the directory tree and the content have to agree, or the manifest was tampered with.
        if (manifest.Session != session || manifest.Item != item || manifest.Version != Version)
        {
            throw new FailureException(Failure.Unverified("The quarantine manifest does not belong to this item"));
        }
        return (slot, manifest);
    }

    /// <summary>Puts an item back. An existing object is only replaced when <paramref name="overwrite"/> was confirmed.</summary>
    public void Restore(string session, uint item, bool overwrite)
    {
        var (slot, manifest) = Read(session, item);
        if (manifest.Origin is not Location.OnDisk origin)
        {
            RestoreRegistry(slot, manifest, overwrite);
            return;
        }
        var path = origin.Path;
        var data = Path.Combine(slot, Data);
        if (!IsAppImage(data) || system)
        {
            CheckLocation(manifest.Origin);
        }
        else if (!Paths.StartsWith(path, dirs.Home))
        {
            throw new FailureException(Failure.Refused("the original location is outside your home directory"));
        }
        if (manifest.Digest is { } digest)
        {
            string actual;
            try
            {
                actual = Tree.Digest(data);
            }
            catch (Exception error) when (IsIo(error))
            {
                throw Other("The backup could not be read", error);
            }
            if (actual != digest)
            {
                throw new FailureException(Failure.Unverified("The backup is damaged"));
            }
        }
        try
        {
            if (Paths.Parent(path) is { } parent)
            {
                Directory.CreateDirectory(parent);
            }
        }
        catch (Exception error) when (IsIo(error))
        {
            throw Other("The original directory could not be created", error);
        }
        Anchor anchor;
        try
        {
            anchor = Anchor.Open(path);
        }
        catch (Exception error) when (IsIo(error))
        {
            throw Other("The original location could not be opened safely", error);
        }
        using (anchor)
        {
            var replaced = Path.Combine(slot, "replaced");
            if (Fs.TryStat(anchor.Path) is { } existing)
            {
                if (!overwrite)
                {
                    var age = existing.ModifiedAt > manifest.StoredAt ? "a newer version" : "another version";
                    throw new FailureException(Failure.Conflict($"{path} exists again and is {age}"));
                }
                try
                {
                    Relocate(anchor.Path, replaced);
                }
                catch (Exception error) when (IsIo(error))
                {
                    throw Other("The existing item could not be set aside", error);
                }
            }
            try
            {
                Relocate(data, anchor.Path);
            }
            catch (Exception error) when (IsIo(error))
            {
                if (Fs.TryStat(replaced) is not null)
                {
                    try
                    {
                        Relocate(replaced, anchor.Path);
                    }
                    catch (Exception again) when (IsIo(again))
                    {
                        Log.Error($"the item that was set aside could not be put back: {again.Message}");
                    }
                }
                throw Other("It could not be restored", error);
            }
        }
        Discard(slot);
    }

    private void RestoreRegistry(string slot, Manifest manifest, bool overwrite)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new FailureException(Failure.Refused("there is no registry on this system"));
        }
        CheckLocation(manifest.Origin);
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(Path.Combine(slot, RegistryFile));
        }
        catch (Exception error) when (IsIo(error))
        {
            throw Other("The backup could not be read", error);
        }
        if (manifest.Digest != Tree.Digest(bytes))
        {
            throw new FailureException(Failure.Unverified("The registry backup is damaged"));
        }
        RegistryBackup backup;
        try
        {
            backup = JsonSerializer.Deserialize(bytes, CoreJson.Default.RegistryBackup)
                ?? throw new JsonException("an empty backup");
        }
        catch (JsonException error)
        {
            throw Other("The backup is damaged", error);
        }
        if (RegistryStore.CanExport(manifest.Origin) && !overwrite)
        {
            throw new FailureException(Failure.Conflict($"{manifest.Origin} exists again"));
        }
        try
        {
            RegistryStore.Import(manifest.Origin, backup);
        }
        catch (RegistryException error)
        {
            throw new FailureException(FailureKind.Other, $"The registry entry could not be restored: {error.Message}");
        }
        Discard(slot);
    }

    /// <summary>Deletes one backup for good.</summary>
    public void Purge(string session, uint item)
    {
        var slot = Slot(session, item);
        if (!File.Exists(Path.Combine(slot, ManifestName)))
        {
            throw new FailureException(FailureKind.Other, "This item is not in quarantine any more");
        }
        Discard(slot);
    }

    private static void Discard(string slot)
    {
        try
        {
            Tree.Remove(slot);
        }
        catch (Exception error) when (IsIo(error))
        {
            throw Other("The backup could not be deleted", error);
        }
        // Fails as long as other items are in there.
        try
        {
            if (Paths.Parent(slot) is { } session)
            {
                Directory.Delete(session, recursive: false);
            }
        }
        catch (Exception error) when (IsIo(error))
        {
        }
    }

    private static void TryDeleteDirectory(string slot)
    {
        try
        {
            Tree.Remove(slot);
        }
        catch (Exception error) when (IsIo(error))
        {
        }
    }

    /// <summary>Everything that can be restored. Unreadable manifests are logged and left alone.</summary>
    public List<QuarantineEntry> List()
    {
        var entries = new List<QuarantineEntry>();
        foreach (var slot in Slots())
        {
            try
            {
                var manifest = ReadManifest(slot);
                if (manifest.State == ManifestState.Stored)
                {
                    entries.Add(Entry(manifest, slot));
                }
            }
            catch (Exception error) when (IsIo(error) || error is JsonException or NotSupportedException)
            {
                Log.Warn($"unreadable quarantine manifest in {slot}: {error.Message}");
            }
        }
        entries.Sort((a, b) => a.StoredAt != b.StoredAt ? b.StoredAt.CompareTo(a.StoredAt) : a.Item.CompareTo(b.Item));
        return entries;
    }

    private List<string> Slots()
    {
        static IEnumerable<string> Directories(string directory)
        {
            try
            {
                return Directory.EnumerateDirectories(directory).ToList();
            }
            catch (Exception error) when (IsIo(error))
            {
                return [];
            }
        }

        return Directories(Root).SelectMany(Directories).ToList();
    }

    /// <summary>
    /// Finishes what a crash interrupted: the original still exists, so the backup is a partial copy; or it is gone,
    /// so the backup is complete.
    /// </summary>
    public void Recover()
    {
        foreach (var slot in Slots())
        {
            Manifest manifest;
            try
            {
                manifest = ReadManifest(slot);
            }
            catch (Exception error) when (IsIo(error) || error is JsonException or NotSupportedException)
            {
                continue;
            }
            if (manifest.State == ManifestState.Stored)
            {
                continue;
            }
            bool originalExists;
            if (manifest.Origin is Location.OnDisk file)
            {
                originalExists = Fs.TryStat(file.Path) is not null;
            }
            else if (OperatingSystem.IsWindows())
            {
                originalExists = RegistryStore.CanExport(manifest.Origin);
            }
            else
            {
                continue;
            }
            try
            {
                if (originalExists)
                {
                    Tree.Remove(slot);
                }
                else
                {
                    WriteManifest(slot, manifest with { State = ManifestState.Stored });
                }
            }
            catch (Exception error) when (IsIo(error))
            {
                Log.Error($"an interrupted quarantine item in {slot} could not be recovered: {error.Message}");
            }
        }
    }

    /// <summary>Renames, or copies with verification when the target is on another volume.</summary>
    private static void Relocate(string from, string to)
    {
        try
        {
            Fs.Rename(from, to);
        }
        catch (CrossDeviceException)
        {
            Tree.Copy(from, to);
            if (Tree.Digest(from) != Tree.Digest(to))
            {
                Tree.Remove(to);
                throw new IOException("the copy does not match");
            }
            Tree.Remove(from);
        }
    }

    private static long TreeSize(string path)
    {
        static long Walk(string path)
        {
            var stat = Fs.Stat(path);
            return stat.IsDirectory ? Directory.EnumerateFileSystemEntries(path).Sum(Walk) : stat.Size;
        }

        try
        {
            return Walk(path);
        }
        catch (Exception error) when (IsIo(error))
        {
            return 0;
        }
    }

    /// <summary><c>AI</c> at offset 8 of an ELF file, as the AppImage specification defines it.</summary>
    public static bool IsAppImage(string path)
    {
        if (Fs.TryStat(path) is not { IsRegular: true })
        {
            return false;
        }
        try
        {
            Span<byte> head = stackalloc byte[10];
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
            return file.ReadAtLeast(head, head.Length, throwOnEndOfStream: false) == head.Length
                && head.StartsWith("\u007fELF"u8)
                && head[8..].SequenceEqual("AI"u8);
        }
        catch (Exception error) when (IsIo(error))
        {
            return false;
        }
    }

    internal static Manifest ReadManifest(string slot) =>
        JsonSerializer.Deserialize(File.ReadAllBytes(Path.Combine(slot, ManifestName)), CoreJson.Default.Manifest)
        ?? throw new JsonException("an empty manifest");

    /// <summary>Replaces the manifest in one step, so a crash leaves the old or the new one.</summary>
    internal static void WriteManifest(string slot, Manifest manifest)
    {
        var temporary = Path.Combine(slot, "manifest.tmp");
        WriteSynced(temporary, JsonSerializer.SerializeToUtf8Bytes(manifest, IndentedJson.Default.Manifest));
        Fs.Rename(temporary, Path.Combine(slot, ManifestName));
    }

    private static void WriteSynced(string path, byte[] bytes)
    {
        using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1);
        file.Write(bytes);
        file.Flush(flushToDisk: true);
    }

    /// <summary>Backups can contain private settings.</summary>
    private static void Restrict(string directory)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }
}
