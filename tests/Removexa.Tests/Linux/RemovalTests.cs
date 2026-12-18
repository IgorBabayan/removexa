using System.Diagnostics;
using Removexa.Linux;
using Removexa.Scanner;

namespace Removexa.Tests.Linux;

public class RemovalTests
{
    private const string Simulate = "apt-get --simulate --no-auto-remove remove vlc";
    private const string Remove = "apt-get --assume-yes --no-auto-remove remove vlc";

    private static UninstallMethod Apt(string name) => new UninstallMethod.Apt(name);

    private static int? Run(FakeRunner runner, UninstallMethod method, params string[] confirmed) =>
        Removal.Execute("/nonexistent", runner, method, confirmed, _ => { });

    [LinuxFact]
    public void Apt_shows_and_rechecks_the_transaction()
    {
        var runner = new FakeRunner()
            .With(Simulate, 0, "Reading...\nRemv vlc-x [1]\nRemv vlc [3.0.20]\n")
            .With(Remove, 0, "ok");
        var plan = Removal.Plan(runner, Apt("vlc"), new CancelToken());
        Assert.Equal(["vlc-x", "vlc"], plan.Removes);
        Assert.EndsWith("too: 1", plan.Notes[0]);
        Assert.Equal(0, Run(runner, Apt("vlc"), "vlc", "vlc-x"));
        runner.Calls.Clear();
        var changed = Assert.Throws<PlatformException>(() => Run(runner, Apt("vlc"), "vlc"));
        Assert.Equal((PlatformErrorKind.PlanChanged, "vlc-x"), (changed.Kind, changed.Detail));
        Assert.DoesNotContain(Remove, runner.Calls);
    }

    [LinuxFact]
    public void Options_disguised_as_packages_are_refused()
    {
        var runner = new FakeRunner();
        Assert.Throws<PlatformException>(() => Run(runner, Apt("--purge"), "--purge"));
        Assert.Throws<PlatformException>(() => Run(runner, new UninstallMethod.Scoop("x", false), "x"));
        Assert.Empty(runner.Calls);
    }

    [LinuxFact]
    public void Reverse_dependencies_block_and_are_explained()
    {
        var runner = new FakeRunner().With(
            "pacman -Rp --print-format %n qt6-base",
            1,
            string.Empty,
            "error: failed to prepare transaction (could not satisfy dependencies)\n"
            + ":: removing qt6-base breaks dependency 'qt6-base' required by vlc\n");
        var error = Assert.Throws<PlatformException>(
            () => Removal.Plan(runner, new UninstallMethod.Pacman("qt6-base"), new CancelToken()));
        Assert.Contains("required by vlc", error.Message);
    }

    [LinuxFact]
    public void A_locked_database_is_reported_as_such()
    {
        var runner = new FakeRunner()
            .With(Simulate, 0, "Remv vlc [3]\n")
            .With(Remove, 100, "E: Could not get lock /var/lib/dpkg/lock-frontend. It is held by process 5 (apt)\n");
        Assert.Equal(PlatformErrorKind.Locked, Assert.Throws<PlatformException>(() => Run(runner, Apt("vlc"), "vlc")).Kind);

        using var temp = new TempDir();
        temp.Write("var/lib/pacman/db.lck", "");
        var locked = Assert.Throws<PlatformException>(
            () => Removal.Execute(temp.Root, new FakeRunner(), new UninstallMethod.Pacman("vlc"), ["vlc"], _ => { }));
        Assert.Equal(PlatformErrorKind.Locked, locked.Kind);
    }

    [LinuxFact]
    public void Every_database_has_to_answer_before_a_file_counts_as_unowned()
    {
        using var temp = new TempDir();
        temp.Write("var/lib/dpkg/status", "");
        temp.Write("var/lib/pacman/local/ALPM_DB_VERSION", "");
        string? Ask(string pacman, int dpkgCode, string dpkg) => Removal.Owner(
            temp.Root,
            new FakeRunner().With("pacman -Qoq /opt/x", 1, pacman).With("dpkg --search /opt/x", dpkgCode, dpkg),
            "/opt/x");

        const string none = "error: No package owns /opt/x";
        Assert.Null(Ask(none, 1, "dpkg-query: no path found matching pattern /opt/x"));
        Assert.Equal("google-chrome-stable", Ask(none, 0, "google-chrome-stable: /opt/x"));
        Assert.Throws<OwnershipException>(() => Ask("error: could not open database", 1, "no path found matching"));
        Assert.Throws<OwnershipException>(() => Removal.Owner("/nonexistent", new FakeRunner(), "/opt/x"));
    }

    [LinuxFact]
    public void Kept_configuration_is_not_an_installation()
    {
        static FakeRunner Runner(string status) =>
            new FakeRunner().With("dpkg-query -W -f=${db:Status-Status} vlc", 0, status);

        Assert.True(Removal.IsInstalled(Runner("installed"), Apt("vlc")));
        Assert.False(Removal.IsInstalled(Runner("config-files"), Apt("vlc")));
        Assert.False(Removal.IsInstalled(new FakeRunner(), new UninstallMethod.AppImage("/nonexistent/x.AppImage", null)));
    }

    [LinuxFact]
    public void Every_package_manager_keeps_dependencies_and_asks_nothing()
    {
        (UninstallMethod Method, string Plan, string Command)[] cases =
        [
            (new UninstallMethod.Pacman("vlc"), "pacman -Rp --print-format %n vlc", "pacman -R --noconfirm vlc"),
            (new UninstallMethod.Dnf("vlc"), "rpm -e --test vlc", "dnf --assumeyes --setopt=clean_requirements_on_remove=False remove vlc"),
            (new UninstallMethod.Zypper("vlc"), "rpm -e --test vlc", "zypper --non-interactive remove --no-clean-deps vlc"),
            (new UninstallMethod.Snap("vlc"), "", "snap remove vlc"),
            (new UninstallMethod.Flatpak("org.vlc", "stable", false), "", "flatpak uninstall --user --assumeyes --noninteractive org.vlc//stable"),
        ];
        foreach (var (method, plan, command) in cases)
        {
            var runner = new FakeRunner().With(command, 0, "done");
            if (plan.Length > 0)
            {
                runner.With(plan, 0, method is UninstallMethod.Pacman ? "vlc\n" : "");
            }
            var name = method is UninstallMethod.Flatpak ? "org.vlc" : "vlc";
            Assert.Equal(0, Removal.Execute("/nonexistent", runner, method, [name], _ => { }));
            Assert.Equal(command, runner.Calls[^1]);
        }
        Assert.Throws<PlatformException>(() => Removal.Execute(
            "/nonexistent", new FakeRunner(), new UninstallMethod.Flatpak("org.vlc", "--system", false), ["org.vlc"], _ => { }));
    }

    [LinuxFact]
    public void File_lists_become_application_directories()
    {
        string[] files =
        [
            "/etc/", "/etc/pam.d/", "/etc/pam.d/discord", "/etc/discord/", "/etc/discord/a.conf", "/opt/",
            "/opt/discord/", "/opt/discord/resources/app.asar", "/usr/bin/discord",
            "/usr/share/applications/discord.desktop", "/var/lib/discord/",
        ];
        Assert.Equal(
            ["/etc/discord", "/opt/discord", "/var/lib/discord"],
            LinuxPlatform.ApplicationDirectories(files, Samples.UnixDirs));
    }

    [LinuxFact]
    public void Finds_and_closes_by_executable()
    {
        using var child = Process.Start("/usr/bin/sleep", "30");
        try
        {
            var exe = Dirs.Canonical("/usr/bin/sleep");
            var app = new Application(PackageSource.Apt, Scope.System, "coreutils", "x") { Method = Apt("coreutils") };
            // The child needs a moment to replace the test program.
            RunningProcess? found = null;
            for (var attempt = 0; attempt < 100 && found is null; attempt++)
            {
                Thread.Sleep(10);
                found = LinuxProcesses.Find(app, new HashSet<string> { exe }).Find(process => process.Pid == child.Id);
            }
            Assert.NotNull(found);
            // Another program with this number is left alone.
            LinuxProcesses.Close(found with { Name = "other" });
            Assert.False(child.WaitForExit(100));
            LinuxProcesses.Close(found);
            Assert.True(child.WaitForExit(5000));
            Assert.NotEqual(0, child.ExitCode);
            Assert.DoesNotContain(LinuxProcesses.Find(app, new HashSet<string>()), process => process.Pid == child.Id);
        }
        finally
        {
            if (!child.HasExited)
            {
                child.Kill();
            }
        }
    }
}
