namespace Removexa.Tests.Core;

public class DedupeTests
{
    private static Application Win32(string id, string command) =>
        new(PackageSource.Win32, Scope.System, id, "VLC media player")
        {
            Method = new UninstallMethod.Registered(command, null),
            RegistryKey = $"HKLM\\SOFTWARE\\Uninstall\\{id}",
        };

    [Fact]
    public void Package_manager_record_absorbs_the_uninstall_key_it_created()
    {
        var choco = new Application(PackageSource.Chocolatey, Scope.System, "vlc", "VLC")
        {
            Method = new UninstallMethod.Chocolatey("vlc"),
            RegistryKey = "hklm\\software\\uninstall\\vlc media player",
        };
        var key = Win32("VLC media player", @"C:\VLC\uninstall.exe");
        key.Size = 168;
        var merged = Dedupe.Merge([choco, key]);
        var only = Assert.Single(merged);
        Assert.Equal(PackageSource.Chocolatey, only.Source);
        Assert.Equal(168, only.Size);
        Assert.Equal([PackageSource.Win32], only.AlsoFrom);
        // The records that came in are left as they were.
        Assert.Null(choco.Size);
    }

    [Fact]
    public void Same_name_from_different_installations_stays_separate() =>
        Assert.Equal(2, Dedupe.Merge([Win32("VLC", @"C:\VLC\uninstall.exe"), Win32("VLC x86", @"C:\VLC32\uninstall.exe")]).Count);

    [Fact]
    public void Mirrored_registry_views_collapse()
    {
        var app = Win32("VLC", @"C:\VLC\uninstall.exe");
        Assert.Single(Dedupe.Merge([app, app.Clone()]));
    }
}
