using System.Text;
using Removexa.Linux;

namespace Removexa.Tests.Linux;

public class SourcesTests
{
    private const string Entry = "# comment\n[Desktop Entry]\nType=Application\nName=VLC media player\n"
        + "Name[de]=VLC Medienspieler\nComment=Read, capture\n"
        + "Exec=/usr/bin/env FOO=1 \"/opt/My App/vlc\" --started-from-file %U\nIcon=vlc\n"
        + "[Desktop Action New]\nName=Other\nExec=other\n";

    private static readonly byte[] AppImageHead = [0x7f, (byte)'E', (byte)'L', (byte)'F', 2, 1, 1, 0, (byte)'A', (byte)'I', 2, 1];

    private static string DesktopFile(string name, string exec) =>
        $"[Desktop Entry]\nType=Application\nName={name}\nExec={exec}\n";

    [Fact]
    public void Package_names()
    {
        Assert.All(
            new[] { "vlc", "gtk+3.0", "lib32-glibc", "libc6:amd64", "org.videolan.VLC", "java_x@1" },
            good => Assert.True(Packages.IsValidName(good), good));
        Assert.All(
            new[] { "", "-R", "--purge", "a b", "a;b", "a/b", "$(x)", "a\nb", "ä" },
            bad => Assert.False(Packages.IsValidName(bad), bad));
    }

    [Fact]
    public void Parses_the_main_group_only()
    {
        var entry = DesktopEntry.Parse("/x/vlc.desktop", Entry)!;
        Assert.Equal("VLC media player", entry.Name);
        Assert.Equal("/opt/My App/vlc", entry.Program());
        Assert.Equal("--started-from-file", entry.Exec[^1]);
        Assert.True(entry.Visible);
        Assert.Equal("vlc", entry.Icon);
        Assert.Null(DesktopEntry.Parse("x", "[Desktop Entry]\nType=Link\nName=x"));
        Assert.Null(DesktopEntry.Parse("x", "garbage"));
        Assert.False(DesktopEntry.Parse("x", "[Desktop Entry]\nType=Application\nName=x\nNoDisplay=true")!.Visible);
    }

    [LinuxFact]
    public void The_entry_that_fits_the_package_names_it()
    {
        static DesktopEntry Entry(string file, string name, string exec, bool visible) => new()
        {
            Path = $"/usr/share/applications/{file}",
            Name = name,
            Exec = [exec],
            Visible = visible,
        };

        var start = Entry("libreoffice-startcenter.desktop", "LibreOffice", "libreoffice", true);
        var calc = Entry("calc.desktop", "Calc", "libreoffice", true);
        var hidden = Entry("hidden.desktop", "X", "sh", false);
        var app = new Application(PackageSource.Pacman, Scope.System, "libreoffice", "libreoffice");
        using var temp = new TempDir();
        DesktopDescription.Describe(app, [calc, start, hidden], new IconFinder(temp.Dirs()));
        Assert.Equal("LibreOffice", app.Name);
        Assert.Equal(3, app.DesktopEntries.Count);
        // The shell is not a name of the application.
        Assert.Equal(["libreoffice"], app.Executables);
    }

    [LinuxFact]
    public void Icons_prefer_sharp_sizes_and_are_only_taken_from_themes()
    {
        using var temp = new TempDir();
        var small = temp.Write("usr/share/icons/hicolor/32x32/apps/vlc.png");
        var finder = new IconFinder(temp.Dirs());
        Assert.Equal(small, finder.Find("vlc"));
        var sharp = temp.Write("usr/share/icons/hicolor/scalable/apps/vlc.svg");
        Assert.Equal(sharp, finder.Find("vlc.png"));
        Assert.Equal(temp.Write("usr/share/pixmaps/old.png"), finder.Find("old"));
        Assert.Null(finder.Find("missing"));
        Assert.Null(finder.Find("../../etc/passwd"));
        Assert.Equal(small, finder.Find(small));
        Assert.Null(finder.Find(temp.Write("readme.txt")));
    }

    private static TempDir PacmanFixture()
    {
        var temp = new TempDir();
        temp.Write(
            "var/lib/pacman/local/vlc-3.0.21-9/desc",
            "%NAME%\nvlc\n\n%VERSION%\n3.0.21-9\n\n%DESC%\nMulti-platform player\n\n%INSTALLDATE%\n1700000000\n\n%SIZE%\n168000000\n\n");
        temp.Write(
            "var/lib/pacman/local/vlc-3.0.21-9/files",
            "%FILES%\nusr/\nusr/share/applications/vlc.desktop\netc/vlc/\n\n%BACKUP%\netc/vlc/a\tb\n");
        temp.Write("var/lib/pacman/local/vlc-plugins-1-1/desc", "%NAME%\nvlc-plugins\n\n%VERSION%\n1-1\n");
        temp.Write("var/lib/pacman/local/systemd-259-1/desc", "%NAME%\nsystemd\n\n%VERSION%\n259-1\n");
        temp.Write("var/lib/pacman/local/broken-1-1/desc", "nonsense");
        temp.Write("var/lib/pacman/local/ALPM_DB_VERSION", "9");
        temp.Write("usr/share/applications/vlc.desktop", DesktopFile("VLC media player", "vlc"));
        return temp;
    }

    [LinuxFact]
    public void Reads_the_local_database()
    {
        using var temp = PacmanFixture();
        var dirs = temp.Dirs();
        Assert.True(Pacman.IsUsed(dirs.SystemRoot));
        var (apps, owned) = Pacman.List(dirs.SystemRoot, DesktopIndex.Load(dirs), new IconFinder(dirs), new CancelToken());
        apps.Sort((a, b) => a.Id.CompareTo(b.Id));
        Assert.Equal(
            [("systemd", AppKind.Component), ("VLC media player", AppKind.Application), ("vlc-plugins", AppKind.Component)],
            apps.Select(app => (app.Name, app.Kind)));
        Assert.NotNull(apps[0].Protected);
        Assert.Equal((168_000_000, 1_700_000_000), (apps[1].Size, apps[1].InstalledAt));
        Assert.Equal(new UninstallMethod.Pacman("vlc"), apps[1].Method);
        // Missing values stay unknown.
        Assert.Equal((null, null), (apps[2].Size, apps[2].InstalledAt));
        Assert.Contains(temp.Path("usr/share/applications/vlc.desktop"), owned);
    }

    [LinuxFact]
    public void Finds_packages_by_their_exact_name()
    {
        using var temp = PacmanFixture();
        Assert.Equal(["/usr/", "/usr/share/applications/vlc.desktop", "/etc/vlc/"], Pacman.Files(temp.Root, "vlc"));
        Assert.Null(Pacman.Find(temp.Root, "vl"));
        Assert.Null(Pacman.Find(temp.Root, "vlc-3.0.21"));
        Assert.NotNull(Pacman.Find(temp.Root, "vlc-plugins"));
    }

    [Fact]
    public void Parses_installed_packages_only()
    {
        var app = Dpkg.ParseRecord(
            "Package: vlc\nStatus: install ok installed\nPriority: optional\nInstalled-Size: 100\n"
            + "Maintainer: Ubuntu Developers <dev@example.com>\nArchitecture: amd64\nVersion: 3.0.20-3\n"
            + "Description: multimedia player\n VLC is the\n .\n long text")!;
        Assert.Equal(102_400, app.Size);
        Assert.Equal("Ubuntu Developers", app.Publisher);
        Assert.Equal("multimedia player", app.Description);
        Assert.Null(Dpkg.ParseRecord("Package: old\nStatus: deinstall ok config-files"));
        Assert.Null(Dpkg.ParseRecord(""));
    }

    [Fact]
    public void Essential_packages_are_protected_and_architectures_are_separate()
    {
        Assert.NotNull(Dpkg.ParseRecord("Package: bash\nEssential: yes\nStatus: install ok installed")!.Protected);
        var library = "Package: libx\nStatus: install ok installed\nArchitecture: i386\nMulti-Arch: same";
        Assert.Equal("libx:i386", Dpkg.ParseRecord(library)!.PackageId);
    }

    [LinuxFact]
    public void Finds_desktop_files_in_a_list()
    {
        var list = "/.\n/usr/share/applications\n/usr/share/applications/a.desktop\n"
            + "/usr/share/applications/mimeinfo.cache\n/usr/share/applications/b.desktop";
        Assert.Equal(
            ["/usr/share/applications/a.desktop", "/usr/share/applications/b.desktop"],
            Packages.DesktopFiles(Encoding.UTF8.GetBytes(list), "/usr/share/applications/"u8, "/"));
    }

    [LinuxFact]
    public void The_dpkg_database_gives_applications_with_their_install_time()
    {
        using var temp = new TempDir();
        temp.Write(
            "var/lib/dpkg/status",
            "Package: vlc\nStatus: install ok installed\nVersion: 3\n\nPackage: libvlc\nStatus: install ok installed\n\n"
            + "Package: gone\nStatus: deinstall ok config-files\n");
        var list = temp.Write("var/lib/dpkg/info/vlc.list", "/usr/share/applications/vlc.desktop\n/usr/bin/vlc\n");
        File.SetLastWriteTimeUtc(list, DateTimeOffset.FromUnixTimeSeconds(1_700_000_000).UtcDateTime);
        temp.Write("usr/share/applications/vlc.desktop", DesktopFile("VLC", "vlc"));
        var dirs = temp.Dirs();
        var (apps, owned) = Dpkg.List(temp.Root, DesktopIndex.Load(dirs), new IconFinder(dirs), new CancelToken());
        Assert.Equal([("VLC", AppKind.Application), ("libvlc", AppKind.Component)], apps.Select(app => (app.Name, app.Kind)));
        Assert.Equal(1_700_000_000, apps[0].InstalledAt);
        Assert.Single(owned);
        Assert.Equal(["/usr/share/applications/vlc.desktop", "/usr/bin/vlc"], Dpkg.Files(temp.Root, "vlc:amd64"));
    }

    [LinuxFact]
    public void Combines_the_rpm_database_with_desktop_entries()
    {
        const string path = "/usr/share/applications/vlc.desktop";
        var desktop = new DesktopIndex
        {
            System = { [path] = DesktopEntry.Parse(path, "[Desktop Entry]\nType=Application\nName=VLC\nExec=vlc")! },
        };
        var runner = new FakeRunner()
            .With(
                $"rpm -qa --qf {Rpm.Format}",
                0,
                "vlc\t3.0-1.fc43\t5000\t1700000000\tRPM Fusion\tPlayer\ngpg-pubkey\tx-y\t0\t1\t(none)\tkey\n"
                + "glibc\t2.42-1\t(none)\t(none)\t(none)\tC library\n")
            .With($@"rpm -qf --qf %{{NAME}}\n {path}", 0, "vlc\n")
            .With($"rpm -q --qf {Rpm.FileList} vlc", 0, "vlc\t/usr/bin/vlc\nvlc\t/usr/share/applications/vlc.desktop\n");
        using var temp = new TempDir();
        var (apps, owned) = Rpm.List("/", runner, zypper: false, desktop, new IconFinder(temp.Dirs()), new CancelToken());
        Assert.Equal(2, apps.Count);
        Assert.Equal(("VLC", AppKind.Application), (apps[0].Name, apps[0].Kind));
        Assert.Equal((null, null, AppKind.Component), (apps[1].Size, apps[1].Publisher, apps[1].Kind));
        Assert.NotNull(apps[1].Protected);
        Assert.Contains(path, owned);
        Assert.Equal(PackageSource.Zypper, Rpm.ParseLine("vlc\t3", zypper: true)!.Source);
    }

    [LinuxFact]
    public void Parses_flatpak_applications_and_runtimes()
    {
        using var temp = new TempDir();
        var dirs = temp.Dirs();
        var icons = new IconFinder(dirs);
        var app = Flatpak.ParseLine("org.videolan.VLC\tVLC\t3.0.21\tstable\tuser\t1.2\u00a0GB\tcurrent\tPlayer", dirs, icons)!;
        Assert.Equal((1_200_000_000, Scope.User, AppKind.Application), (app.Size, app.Scope, app.Kind));
        Assert.False(app.NeedsElevation);
        var runtime = Flatpak.ParseLine("org.gnome.Platform\tGNOME\t\t48\tsystem\t900 MB\tsystem,runtime\t", dirs, icons)!;
        Assert.Equal((AppKind.Component, null), (runtime.Kind, runtime.Version));
        Assert.EndsWith("//48", runtime.Id.Value);
        Assert.Null(Flatpak.ParseLine("", dirs, icons));
        Assert.Null(Flatpak.ParseSize("1.2 parsecs"));
    }

    [LinuxFact]
    public void Parses_the_snap_table()
    {
        var runner = new FakeRunner().With(
            "snap list --unicode=never --color=never",
            0,
            "Name     Version   Rev    Tracking       Publisher     Notes\n"
            + "core22   20240111  1122   latest/stable  canonical**   base\n"
            + "spotify  1.2.81    88     latest/stable  spotify*      -\n");
        var apps = Snap.List("/nonexistent", runner, new CancelToken());
        Assert.Equal(2, apps.Count);
        Assert.True(apps[0].Protected is not null && apps[0].Kind == AppKind.Component);
        Assert.Equal(("spotify", null), (apps[1].Publisher, apps[1].Size));
        Assert.True(apps[1].IsRemovable);
    }

    [LinuxFact]
    public void Classifies_images_and_unmanaged_applications()
    {
        using var temp = new TempDir();
        var dirs = temp.Dirs();
        var image = temp.Path("home/me/Applications/Tool-1.2.AppImage");
        temp.Write("home/me/Applications/Tool-1.2.AppImage");
        File.WriteAllBytes(image, AppImageHead);
        temp.Write("home/me/Applications/fake.AppImage", "text");
        temp.Write("home/me/.local/share/applications/tool.desktop", DesktopFile("Tool", image));
        temp.Write("home/me/.local/share/applications/game.desktop", DesktopFile("Game", "steam steam://rungameid/1"));
        temp.Write("home/me/.local/share/applications/own.desktop", DesktopFile("Own", "/opt/own/run"));
        var system = temp.Write("usr/share/applications/pkg.desktop", DesktopFile("Packaged", "pkg"));

        var icons = new IconFinder(dirs);
        var index = DesktopIndex.Load(dirs);
        List<(string, PackageSource, bool)> Names(HashSet<string>? owned) => AppImages.List(dirs, [], index, icons, owned)
            .OrderBy(app => app.Name, StringComparer.Ordinal)
            .Select(app => (app.Name, app.Source, app.IsRemovable))
            .ToList();

        var own = ("Own", PackageSource.Manual, false);
        var tool = ("Tool", PackageSource.AppImage, true);
        Assert.Equal([own, tool], Names([system]));
        // An unreadable package database must not turn packages into unmanaged applications.
        Assert.Equal([own, tool], Names(null));
        Assert.Equal(3, Names([]).Count);
    }
}
