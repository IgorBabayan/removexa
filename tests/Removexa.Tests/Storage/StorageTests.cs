using System.Text.Json;
using Removexa.Storage;

namespace Removexa.Tests.Storage;

public class StorageTests
{
    private static string Json(Session session) => JsonSerializer.Serialize(session, CoreJson.Default.Session);

    [Fact]
    public void Everything_survives_a_restart()
    {
        using var temp = new TempDir();
        var path = temp.Path("data/removexa.db");
        var settings = new Settings
        {
            RetentionDays = 7,
            Accent = Accent.Violet,
            ExtraDirs = ["/data/apps"],
            Recovery = RecoveryKind.Timeshift,
        };
        var session = new Session([Samples.App("a")]);
        using (var storage = Removexa.Storage.Storage.Open(path))
        {
            storage.SaveSettings(settings);
            storage.CacheInventory([Samples.App("a"), Samples.App("b")]);
            storage.Save(session);
            session.Phase = Phase.Completed;
            storage.Save(session);
        }
        using (var storage = Removexa.Storage.Storage.Open(path))
        {
            Assert.True(storage.Settings().SameAs(settings));
            Assert.Equal(["a", "b"], storage.CachedInventory().Select(app => app.PackageId));
            Assert.Equal([Json(session)], storage.Sessions(10).Select(Json));
            storage.DeleteFinishedSessions();
            storage.ClearCache();
            Assert.Empty(storage.Sessions(10));
            Assert.Empty(storage.CachedInventory());
        }
    }

    [Fact]
    public void A_damaged_database_is_set_aside()
    {
        using var temp = new TempDir();
        var path = temp.Write("removexa.db", "this is not a database, but long enough to be checked as one....");
        using var storage = Removexa.Storage.Storage.Open(path);
        Assert.True(storage.Settings().SameAs(new Settings()));
        Assert.Contains(Directory.EnumerateFiles(temp.Root), file => file.Contains("damaged", StringComparison.Ordinal));
    }

    [Fact]
    public void Open_sessions_are_not_deleted_with_the_history()
    {
        using var temp = new TempDir();
        using var storage = Removexa.Storage.Storage.Open(temp.Path("x.db"));
        storage.Save(new Session([Samples.App("a")]) { Phase = Phase.RebootRequired });
        storage.DeleteFinishedSessions();
        Assert.Single(storage.Sessions(1));
    }

    [Fact]
    public void Sessions_come_newest_first()
    {
        using var temp = new TempDir();
        using var storage = Removexa.Storage.Storage.Open(temp.Path("x.db"));
        foreach (var (id, started) in new[] { ("1-a", 10L), ("3-c", 30L), ("2-b", 20L) })
        {
            storage.Save(new Session([Samples.App("a")]) { Id = id, StartedAt = started });
        }
        Assert.Equal(["3-c", "2-b"], storage.Sessions(2).Select(session => session.Id));
    }

    [Fact]
    public void Unknown_fields_and_odd_values_are_tolerated()
    {
        var settings = Removexa.Storage.Storage.ParseSettings(
            """{"future_option":1,"retention_days":100000,"scan_workers":0,"quarantine_dir":"relative"}""");
        Assert.Equal((365, 1, null), (settings.RetentionDays, settings.ScanWorkers, settings.QuarantineDir));
        Assert.True(settings.Animations);
        Assert.False(settings.CheckUpdates);
        Assert.True(Removexa.Storage.Storage.ParseSettings("{ not json").SameAs(new Settings()));
        Assert.True(Removexa.Storage.Storage.ParseSettings("""{"theme":"Neon"}""").SameAs(new Settings()));
        Assert.Equal(ThemeChoice.Light, Removexa.Storage.Storage.ParseSettings("""{"theme":"Light"}""").Theme);
    }
}
