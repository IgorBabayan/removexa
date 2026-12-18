using System.Text.Json;

namespace Removexa.Tests.Core;

public class ModelTests
{
    [Fact]
    public void Identifiers_are_stable() =>
        Assert.Equal("dpkg:system:vlc", AppId.Create(PackageSource.Apt, Scope.System, "vlc").Value);

    [Fact]
    public void Only_high_confidence_exclusive_non_personal_items_are_recommended()
    {
        var app = AppId.Create(PackageSource.Snap, Scope.System, "x");
        var good = Samples.Leftover(1, app, Confidence.High);
        Assert.True(good.IsRecommended);
        Leftover[] bad =
        [
            good with { Confidence = Confidence.Medium },
            good with { Confidence = Confidence.Low },
            good with { Exclusive = false },
            good with { Risk = Risk.PersonalData },
            good with { Risk = Risk.Shared },
            good with { ReportOnly = "service" },
        ];
        Assert.All(bad, item => Assert.False(item.IsRecommended));
    }

    [Fact]
    public void Traces_keep_distinct_identifiers()
    {
        var app = new Application(PackageSource.Apt, Scope.System, "zed", "Zed")
        {
            DesktopEntries = ["/usr/share/applications/dev.zed.Zed.desktop", "/x/ZED.desktop"],
            Executables = ["zed", "zeditor"],
        };
        var traces = Traces.FromApplication(app);
        Assert.Equal(["zed", "dev.zed.Zed"], traces.Identifiers);
        Assert.Equal(["Zed", "zeditor"], traces.Names);
    }

    [Fact]
    public void Protected_and_unsupported_applications_name_the_reason()
    {
        var app = Samples.App("kernel");
        Assert.False(app.IsRemovable);
        Assert.Equal("No trusted removal method is known", app.RemovalBlocker());
        app.Method = new UninstallMethod.Snap("kernel");
        Assert.True(app.IsRemovable);
        Assert.Null(app.RemovalBlocker());
        app.Protected = "Required by the operating system";
        Assert.Equal("Required by the operating system", app.RemovalBlocker());
    }

    [Fact]
    public void Applications_and_sessions_survive_serialization()
    {
        var app = new Application(PackageSource.Flatpak, Scope.User, "org.videolan.VLC", "VLC")
        {
            Version = "3.0.21",
            Size = 1_200_000_000,
            Method = new UninstallMethod.Flatpak("org.videolan.VLC", "stable", false),
            AlsoFrom = [PackageSource.Apt],
        };
        var session = new Session([app]) { Phase = Phase.AwaitingUserReview };
        session.Items[0].Leftovers.Add(Samples.Leftover(3, app.Id, Confidence.High) with
        {
            Location = new Location.RegistryValue(new RegistryPath(Hive.CurrentUser, @"Software\X", true), "Run"),
            Stamp = new Stamp(1, 2, true),
        });
        session.Cleanup.Add(new CleanupOutcome(3, 10, "locked"));
        var json = JsonSerializer.Serialize(session, CoreJson.Default.Session);
        var read = JsonSerializer.Deserialize(json, CoreJson.Default.Session)!;
        Assert.Equal(json, JsonSerializer.Serialize(read, CoreJson.Default.Session));
        Assert.Equal(new UninstallMethod.Flatpak("org.videolan.VLC", "stable", false), read.Items[0].App.Method);
        Assert.Equal(session.Items[0].Leftovers[0].Location, read.Items[0].Leftovers[0].Location);
        Assert.Contains("\"phase\":\"AwaitingUserReview\"", json);
    }

    [Fact]
    public void Locations_have_a_stable_order()
    {
        Location[] sorted =
        [
            new Location.Service("a"),
            new Location.OnDisk("/opt/app/cache"),
            new Location.RegistryKey(new RegistryPath(Hive.CurrentUser, "Software\\A", false)),
            new Location.OnDisk("/opt/app"),
            new Location.OnDisk("/opt/app-two"),
        ];
        Array.Sort(sorted);
        Assert.Equal(
            ["/opt/app", "/opt/app/cache", "/opt/app-two", "HKCU\\Software\\A", "Service: a"],
            sorted.Select(location => location.ToString()));
    }
}
