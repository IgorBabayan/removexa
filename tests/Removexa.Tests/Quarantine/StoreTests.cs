using Removexa.Quarantine;

namespace Removexa.Tests.Quarantine;

public sealed class StoreTests : IDisposable
{
    private const string Session = "1-abc";

    private readonly TempDir _temp = new();
    private readonly Store _store;
    private readonly AppId _app = AppId.Create(PackageSource.Snap, Scope.User, "x");

    public StoreTests() =>
        _store = new Store(_temp.Path(".local/share/removexa/quarantine"), _temp.Dirs(home: ""), system: false);

    public void Dispose() => _temp.Dispose();

    private string Create()
    {
        var directory = _temp.Dir(".config/discord/sub");
        _temp.Write(".config/discord/a", "hello");
        var script = _temp.Write(".config/discord/sub/script", "#!");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                | UnixFileMode.GroupRead | UnixFileMode.GroupExecute);
            File.CreateSymbolicLink(_temp.Path(".config/discord/link"), "/etc/hostname");
        }
        return Path.GetDirectoryName(directory)!;
    }

    private static Leftover Leftover(string path) => Samples.PathLeftover(4, path) with { Category = Category.Settings };

    private QuarantineEntry Put(Leftover leftover) => _store.StoreItem(Session, _app, "X", leftover);

    private static FailureKind Kind(Action action) => Assert.Throws<FailureException>(action).Failure.Kind;

    [LinuxFact]
    public void Store_and_restore_round_trip()
    {
        var directory = Create();
        var before = Tree.Digest(directory);
        var entry = Put(Leftover(directory));
        Assert.False(Directory.Exists(directory));
        Assert.Equal([entry], _store.List());
        // Two files and the link itself, not what the link points to.
        Assert.Equal(5 + 2 + "/etc/hostname".Length, entry.Size);
        _store.Restore(Session, 4, overwrite: false);
        Assert.Equal(before, Tree.Digest(directory));
        Assert.Empty(_store.List());
        Assert.Null(Fs.TryStat(Path.Combine(_store.Root, Session)));
    }

    [LinuxFact]
    public void The_copy_path_verifies_and_keeps_metadata()
    {
        var directory = Create();
        var before = Tree.Digest(directory);
        var data = _temp.Path("copy");
        using (var anchor = Anchor.Open(directory))
        {
            Assert.Equal(before, _store.CopyOut(anchor, data, 10));
        }
        Assert.False(Directory.Exists(directory));
        Assert.Equal(
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute,
            File.GetUnixFileMode(Path.Combine(data, "sub/script")));
        Assert.True(Fs.Stat(Path.Combine(data, "link")).IsLink);
        Assert.Equal(before, Tree.Digest(data));
    }

    [LinuxFact]
    public void An_item_that_was_replaced_after_the_scan_is_kept()
    {
        var directory = Create();
        var leftover = Leftover(directory);
        Directory.Move(directory, _temp.Path("elsewhere"));
        directory = Create();
        Assert.Equal(FailureKind.Conflict, Kind(() => Put(leftover)));
        Assert.True(Directory.Exists(directory));
        Assert.Empty(_store.List());
    }

    [LinuxFact]
    public void Links_protected_paths_and_report_only_items_are_refused()
    {
        var directory = Create();
        File.CreateSymbolicLink(_temp.Path(".linked"), _temp.Path(".config"));
        Assert.Throws<FailureException>(() => Put(Leftover(_temp.Path(".linked/discord"))));
        var documents = _temp.Dir("Documents/x");
        Assert.Equal(FailureKind.Refused, Kind(() => Put(Leftover(documents))));
        Assert.Equal(FailureKind.Refused, Kind(() => Put(Leftover(directory) with { ReportOnly = "owned" })));
        Assert.Equal(FailureKind.Refused, Kind(() => _store.StoreItem("../x", _app, "X", Leftover(directory))));
        Assert.Equal(FailureKind.Refused, Kind(() => Put(Leftover(directory) with { Stamp = null })));
        Assert.Equal(FailureKind.Refused, Kind(() => Put(Leftover(directory) with { Location = new Location.Service("x") })));
        Assert.True(Directory.Exists(directory));
    }

    [LinuxFact]
    public void Restoring_never_overwrites_without_confirmation()
    {
        var directory = Create();
        Put(Leftover(directory));
        _temp.Write(".config/discord/new", "n");
        Assert.Equal(FailureKind.Conflict, Kind(() => _store.Restore(Session, 4, overwrite: false)));
        Assert.True(File.Exists(Path.Combine(directory, "new")));
        _store.Restore(Session, 4, overwrite: true);
        Assert.True(File.Exists(Path.Combine(directory, "a")));
        Assert.False(File.Exists(Path.Combine(directory, "new")));
    }

    [LinuxFact]
    public void A_tampered_manifest_cannot_redirect_a_restore()
    {
        var entry = Put(Leftover(Create()));
        var file = Path.Combine(entry.Backup, Store.ManifestName);
        File.WriteAllText(file, File.ReadAllText(file).Replace(".config/discord", ".ssh/authorized_keys", StringComparison.Ordinal));
        Assert.Equal(FailureKind.Refused, Kind(() => _store.Restore(Session, 4, overwrite: true)));
        Assert.False(Directory.Exists(_temp.Path(".ssh")));

        File.WriteAllText(file, File.ReadAllText(file).Replace("\"item\": 4", "\"item\": 5", StringComparison.Ordinal));
        Assert.Equal(FailureKind.Unverified, Kind(() => _store.Restore(Session, 4, overwrite: true)));
    }

    [LinuxFact]
    public void Recovery_after_a_crash_follows_the_original()
    {
        var directory = Create();
        var entry = Put(Leftover(directory));
        var manifest = Store.ReadManifest(entry.Backup) with { State = ManifestState.Preparing };
        Store.WriteManifest(entry.Backup, manifest);
        Assert.Empty(_store.List());
        _store.Recover();
        Assert.Single(_store.List());

        Store.WriteManifest(entry.Backup, manifest);
        Create();
        _store.Recover();
        Assert.Empty(_store.List());
        Assert.False(Directory.Exists(entry.Backup));
        Assert.True(Directory.Exists(directory));
    }

    [LinuxFact]
    public void Only_real_app_images_count_as_applications()
    {
        var path = _temp.Write("Downloads/Tool.AppImage", "just text with a misleading name");
        Assert.Throws<FailureException>(() => _store.StoreAppImage(Session, _app, "Tool", path));
        File.WriteAllBytes(path, [0x7f, (byte)'E', (byte)'L', (byte)'F', 2, 1, 1, 0, (byte)'A', (byte)'I', 2, 1]);
        _store.StoreAppImage(Session, _app, "Tool", path);
        Assert.False(File.Exists(path));
        _store.Restore(Session, 0, overwrite: false);
        Assert.True(File.Exists(path));
    }

    [LinuxFact]
    public void Purging_deletes_one_backup_for_good_and_only_once()
    {
        var entry = Put(Leftover(Create()));
        _store.Purge(Session, 4);
        Assert.False(Directory.Exists(entry.Backup));
        Assert.Equal(FailureKind.Other, Kind(() => _store.Purge(Session, 4)));
        Assert.Equal(FailureKind.Refused, Kind(() => _store.Purge("../../etc", 4)));
    }

    [LinuxFact]
    public void The_quarantine_is_closed_for_other_users()
    {
        Put(Leftover(Create()));
        Assert.Equal(
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
            File.GetUnixFileMode(_store.Root));
    }

    [LinuxFact]
    public void A_backup_that_was_changed_is_not_restored()
    {
        var directory = Create();
        var before = Tree.Digest(directory);
        var entry = Put(Leftover(directory));
        var manifest = Store.ReadManifest(entry.Backup) with { Digest = before };
        Store.WriteManifest(entry.Backup, manifest);
        File.WriteAllText(Path.Combine(entry.Backup, "data/a"), "HELLO");
        Assert.Equal(FailureKind.Unverified, Kind(() => _store.Restore(Session, 4, overwrite: false)));
        Assert.False(Directory.Exists(directory));
    }
}

public class TreeTests
{
    [LinuxFact]
    public void The_digest_sees_names_kinds_permissions_and_contents()
    {
        using var temp = new TempDir();
        var file = temp.Write("tree/a", "one");
        temp.Dir("tree/empty");
        var digest = Tree.Digest(temp.Path("tree"));
        Assert.Equal(digest, Tree.Digest(temp.Path("tree")));

        File.WriteAllText(file, "two");
        var changed = Tree.Digest(temp.Path("tree"));
        Assert.NotEqual(digest, changed);
        File.SetUnixFileMode(file, UnixFileMode.UserRead);
        var restricted = Tree.Digest(temp.Path("tree"));
        Assert.NotEqual(changed, restricted);
        File.Move(file, temp.Path("tree/b"));
        Assert.NotEqual(restricted, Tree.Digest(temp.Path("tree")));
    }

    [LinuxFact]
    public void Removing_never_follows_a_link()
    {
        using var temp = new TempDir();
        var kept = temp.Write("outside/kept", "x");
        temp.Write("tree/sub/deep/file", "x");
        File.CreateSymbolicLink(temp.Path("tree/sub/link"), temp.Path("outside"));
        File.CreateSymbolicLink(temp.Path("tree/file-link"), kept);
        Tree.Remove(temp.Path("tree"));
        Assert.False(Directory.Exists(temp.Path("tree")));
        Assert.True(File.Exists(kept));

        File.CreateSymbolicLink(temp.Path("link"), temp.Path("outside"));
        Tree.Remove(temp.Path("link"));
        Assert.True(File.Exists(kept));
        Assert.Null(Fs.TryStat(temp.Path("link")));
    }

    [LinuxFact]
    public void Copies_refuse_an_existing_target()
    {
        using var temp = new TempDir();
        var file = temp.Write("a", "x");
        temp.Write("b", "y");
        Assert.ThrowsAny<IOException>(() => Tree.Copy(file, temp.Path("b")));
        Assert.Equal("y", File.ReadAllText(temp.Path("b")));
    }
}
