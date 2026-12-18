namespace Removexa.Tests.Platform;

public class PolicyTests
{
    [LinuxFact]
    public void User_paths()
    {
        string[] good =
        [
            "/home/me/.config/discord",
            "/home/me/.cache/mozilla/firefox",
            "/home/me/.var/app/org.videolan.VLC",
            "/home/me/.local/share/applications/vlc.desktop",
            "/home/me/.vscode",
        ];
        Assert.All(good, path => Assert.Null(Policy.CheckUserPath(path, Samples.UnixDirs)));
        string[] bad =
        [
            "/",
            "/home/me",
            "/home/me/.config",
            "/home/me/.config/autostart",
            "/home/me/.config/../.ssh",
            "/home/me/.config/./x",
            "/home/me//.config/x",
            "/home/me/.config/discord/",
            "/home/me/.local",
            "/home/me/.local/share",
            "/home/me/.local/share/keyrings/login.keyring",
            "/home/me/.local/share/removexa/quarantine",
            "/home/me/.ssh/id_ed25519",
            "/home/me/.var/app",
            "/home/me/Documents/report.odt",
            "/home/other/.config/discord",
            "/etc/passwd",
            "relative/path",
            "/home/me/.config/dis\ncord",
        ];
        Assert.All(bad, path => Assert.NotNull(Policy.CheckUserPath(path, Samples.UnixDirs)));
    }

    [LinuxFact]
    public void System_paths()
    {
        string[] good = ["/opt/discord", "/var/lib/jellyfin", "/etc/nginx", "/etc/opt/chrome", "/var/log/jellyfin/a.log"];
        Assert.All(good, path => Assert.Null(Policy.CheckSystemPath(path, Samples.UnixDirs)));
        string[] bad =
        [
            "/boot",
            "/etc",
            "/etc/opt",
            "/etc/pam.d/login",
            "/etc/shadow",
            "/etc/systemd/system/x.service",
            "/home/me/.config/x",
            "/opt",
            "/opt/../etc/shadow",
            "/usr/bin/ls",
            "/usr/lib/x",
            "/var/lib",
            "/var/lib/pacman/local/x-1",
            "/var/lib/snapd",
        ];
        Assert.All(bad, path => Assert.NotNull(Policy.CheckSystemPath(path, Samples.UnixDirs)));
    }

    [Fact]
    public void Registry()
    {
        string[] good =
        [
            @"Software\Discord",
            @"SOFTWARE\VideoLAN\VLC",
            @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Discord",
        ];
        Assert.All(good, key => Assert.Null(Policy.CheckRegistryKey(key)));
        string[] bad =
        [
            "",
            "Software",
            @"Software\Microsoft",
            @"Software\Microsoft\Windows\CurrentVersion",
            @"Software\Microsoft\Windows\CurrentVersion\Uninstall",
            @"Software\Microsoft\Windows\CurrentVersion\Uninstall\\",
            @"Software\Classes\.txt",
            @"SYSTEM\CurrentControlSet\Services\x",
            @"Software\\Discord",
        ];
        Assert.All(bad, key => Assert.NotNull(Policy.CheckRegistryKey(key)));
        Assert.Null(Policy.CheckRegistryValue(@"Software\Microsoft\Windows\CurrentVersion\Run"));
        Assert.NotNull(Policy.CheckRegistryValue(@"Software\Discord"));
    }

    [Fact]
    public void Refusals_say_why()
    {
        Assert.Equal("relative is not a plain absolute path", Policy.CheckUserPath("relative", Samples.UnixDirs)!.ToString());
        Assert.Equal(RefusalKind.Protected, Policy.CheckRegistryKey("Software")!.Kind);
    }
}
