namespace Removexa.Tests.Platform;

public class FileSystemTests
{
    [LinuxFact]
    public void Links_in_parent_directories_are_refused()
    {
        using var temp = new TempDir();
        temp.Dir("real/app");
        File.CreateSymbolicLink(temp.Path("link"), temp.Path("real"));
        using (Anchor.Open(temp.Path("real/app")))
        {
        }
        Assert.ThrowsAny<IOException>(() => Anchor.Open(temp.Path("link/app")));
        using (var link = Anchor.Open(temp.Path("link")))
        {
            Assert.False(link.Stamp().IsDir);
        }
        Assert.ThrowsAny<IOException>(() => Anchor.Open("relative/x"));
        Assert.ThrowsAny<IOException>(() => Anchor.Open(temp.Path("real/../real/app")));
    }

    [LinuxFact]
    public void A_replaced_parent_does_not_redirect_the_anchor()
    {
        using var temp = new TempDir();
        temp.Dir("cache/app");
        temp.Write("victim/app/secret", "x");
        using var anchor = Anchor.Open(temp.Path("cache/app"));
        var before = anchor.Stamp();
        Directory.Move(temp.Path("cache"), temp.Path("moved"));
        File.CreateSymbolicLink(temp.Path("cache"), temp.Path("victim"));
        Assert.Equal(before, anchor.Stamp());
        Removexa.Quarantine.Tree.Remove(anchor.Path);
        Assert.True(File.Exists(temp.Path("victim/app/secret")));
        Assert.False(Directory.Exists(temp.Path("moved/app")));
    }

    [LinuxFact]
    public void A_link_is_described_itself()
    {
        using var temp = new TempDir();
        var file = temp.Write("dir/file");
        File.CreateSymbolicLink(temp.Path("link"), temp.Path("dir"));
        var (directory, link, regular) = (Fs.Stat(temp.Path("dir")), Fs.Stat(temp.Path("link")), Fs.Stat(file));
        Assert.True(directory is { IsDirectory: true, IsLink: false });
        Assert.True(link is { IsDirectory: false, IsLink: true, IsRegular: false });
        Assert.True(regular is { IsRegular: true, Size: 100 });
        Assert.NotEqual(directory.Stamp, link.Stamp);
        Assert.Null(Fs.TryStat(temp.Path("missing")));
        Assert.True(Paths.Exists(temp.Path("link")));
        Assert.Equal(Environment.UserName == "root" ? 0u : regular.Uid, regular.Uid);
    }

    [Fact]
    public unsafe void The_native_file_information_has_the_layout_of_the_system()
    {
        // 52 bytes on Windows: attributes, three times of 8 bytes, six more 32-bit fields.
        Assert.Equal(52, sizeof(Fs.ByHandleFileInformation));
        Assert.Equal(4, (int)System.Runtime.InteropServices.Marshal.OffsetOf<Fs.ByHandleFileInformation>("CreationTime"));
        Assert.Equal(28, (int)System.Runtime.InteropServices.Marshal.OffsetOf<Fs.ByHandleFileInformation>("VolumeSerialNumber"));
        Assert.Equal(48, (int)System.Runtime.InteropServices.Marshal.OffsetOf<Fs.ByHandleFileInformation>("FileIndexLow"));
    }

    [Fact]
    public void Files_and_directories_are_described_on_every_system()
    {
        using var temp = new TempDir();
        var file = temp.Write("a.txt", "12345");
        var other = temp.Write("b.txt", "1");
        var directory = temp.Dir("folder");

        var stat = Fs.Stat(file);
        Assert.True(stat is { IsRegular: true, IsDirectory: false, IsLink: false, Size: 5 });
        Assert.InRange(stat.ModifiedAt, Util.UnixNow() - 600, Util.UnixNow() + 600);
        Assert.True(Fs.Stat(directory) is { IsDirectory: true, IsRegular: false });

        Assert.Equal(Fs.Stamp(file), Fs.Stamp(file));
        Assert.NotEqual(Fs.Stamp(file), Fs.Stamp(other));
        Assert.True(Fs.Stamp(directory).IsDir);
        Assert.Null(Fs.TryStat(temp.Path("missing")));
    }

    [Fact]
    public void Renaming_replaces_within_a_volume_and_never_copies()
    {
        using var temp = new TempDir();
        var from = temp.Write("a", "new");
        var to = temp.Write("b", "old");
        Fs.Rename(from, to);
        Assert.Equal("new", File.ReadAllText(to));
        Assert.False(File.Exists(from));
        Assert.ThrowsAny<IOException>(() => Fs.Rename(temp.Path("missing"), to));
    }

    [Fact]
    public void Missing_directories_use_their_parent_for_the_free_space()
    {
        var missing = Path.Combine(Path.GetTempPath(), "removexa-missing", "a");
        Assert.True(Disk.FreeSpace(missing) > 0);
    }

    [LinuxFact]
    public void Paths_are_compared_part_by_part()
    {
        Assert.True(Paths.StartsWith("/opt/app/x", "/opt/app"));
        Assert.True(Paths.StartsWith("/opt/app", "/opt/app"));
        Assert.False(Paths.StartsWith("/opt/application", "/opt/app"));
        Assert.Equal(["x", "y"], Paths.Below("/opt/app/x/y", "/opt/app"));
        Assert.Null(Paths.Below("/opt/app", "/opt/app"));
        Assert.True(Paths.EndsWith("/scoop/persist", "persist"));
        Assert.Equal(["/a/b", "/a", "/"], Paths.Ancestors("/a/b"));
        Assert.Equal("appimage", Paths.Extension("/x/Tool.AppImage"));
    }

    [LinuxFact]
    public void Base_directories_resolve_links_once()
    {
        using var temp = new TempDir();
        temp.Dir("real/home");
        File.CreateSymbolicLink(temp.Path("link"), temp.Path("real"));
        Assert.Equal(temp.Path("real/home"), Dirs.Canonical(temp.Path("link/home")));
        Assert.Equal(temp.Path("missing/x"), Dirs.Canonical(temp.Path("missing/x")));
        var dirs = Dirs.Detect();
        Assert.NotNull(dirs);
        Assert.EndsWith("removexa", dirs.AppData());
    }
}
