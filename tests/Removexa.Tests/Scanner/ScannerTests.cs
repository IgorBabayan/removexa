using Removexa.Scanner;

namespace Removexa.Tests.Scanner;

public sealed class ScannerTests : IDisposable
{
    private readonly TempDir _temp = new();
    private ScanOptions _options = new();

    public void Dispose() => _temp.Dispose();

    private sealed class Owned(IEnumerable<string> paths) : IOwnership
    {
        public string? Owner(string path) => path.EndsWith("broken", StringComparison.Ordinal)
            ? throw new OwnershipException("database is locked")
            : paths.Contains(path) ? "other-package" : null;
    }

    private static Application Discord() =>
        new(PackageSource.Pacman, Scope.System, "discord", "Discord") { Publisher = "Discord Inc" };

    private void Files(params string[] files)
    {
        foreach (var file in files)
        {
            _temp.Write(file);
        }
    }

    private List<Leftover> Scan(Traces traces, IReadOnlyList<Application>? others = null, params string[] owned)
    {
        var scanner = new LeftoverScanner(_temp.Dirs(), _options, new Owned(owned.Select(_temp.Path)));
        var request = new ScanRequest
        {
            App = Discord(),
            Traces = traces,
            Others = others ?? [],
            Cancel = new CancelToken(),
        };
        return scanner.Scan(request, _ => { });
    }

    private Leftover Find(List<Leftover> found, string path) =>
        found.Single(leftover => leftover.Location == new Location.OnDisk(_temp.Path(path)));

    [LinuxFact]
    public void Rates_by_evidence_and_preselects_only_safe_items()
    {
        Files(
            "home/me/.cache/discord/data_0",
            "home/me/.config/discord/settings.json",
            "home/me/.config/discord/GPUCache/index",
            "home/me/.config/discord/logs/a.log",
            "home/me/.local/share/discord/state.db",
            "home/me/.config/discordant/x",
            "home/me/discord/holiday.txt");
        var found = Scan(Traces.FromApplication(Discord()));
        Assert.Equal(5, found.Count);
        var cache = Find(found, "home/me/.cache/discord");
        Assert.True(cache.IsRecommended);
        Assert.Equal(100, cache.Size);
        var settings = Find(found, "home/me/.config/discord");
        Assert.Equal((Confidence.Medium, Category.Settings), (settings.Confidence, settings.Category));
        // The nested caches are items of their own and are not counted twice.
        Assert.Equal(100, settings.Size);
        Assert.True(Find(found, "home/me/.config/discord/GPUCache").IsRecommended);
        Assert.True(Find(found, "home/me/.config/discord/logs").IsRecommended);
        Assert.Equal(Risk.PersonalData, Find(found, "home/me/.local/share/discord").Risk);
        Assert.All(found, leftover => Assert.NotEmpty(leftover.Evidence));
        // The strongest evidence comes first, and equal ones are ordered by their place.
        Assert.Equal(Confidence.High, found[0].Confidence);
        Assert.True(found.Zip(found.Skip(1)).All(pair => pair.First.Confidence >= pair.Second.Confidence));
    }

    [LinuxFact]
    public void What_another_installed_application_uses_is_shared()
    {
        Files("home/me/.cache/discord/data_0");
        var other = new Application(PackageSource.Flatpak, Scope.User, "com.discordapp.Discord", "Discord");
        var found = Scan(Traces.FromApplication(Discord()), [other]);
        Assert.Equal((Risk.Shared, Confidence.Low, false), (found[0].Risk, found[0].Confidence, found[0].Exclusive));
        Assert.False(found[0].IsRecommended);
    }

    [LinuxFact]
    public void Package_ownership_decides_about_system_files()
    {
        Files("opt/discord/app", "etc/discord/a.conf", "var/lib/discord/db", "var/lib/broken/db");
        var traces = Traces.FromApplication(Discord());
        traces.OwnedPaths = [.. new[] { "opt/discord", "etc/discord", "var/lib/discord", "var/lib/broken", "opt/gone" }.Select(_temp.Path)];
        var found = Scan(traces, null, "etc/discord");
        Assert.True(Find(found, "opt/discord").IsRecommended);
        Assert.True(Find(found, "opt/discord").NeedsElevation);
        Assert.NotNull(Find(found, "etc/discord").ReportOnly);
        Assert.NotNull(Find(found, "var/lib/broken").ReportOnly);
        // High confidence, but databases below /var/lib may be the user's.
        var data = Find(found, "var/lib/discord");
        Assert.Equal((Confidence.High, false), (data.Confidence, data.IsRecommended));
        Assert.Equal(4, found.Count);
    }

    [LinuxFact]
    public void Links_are_items_and_are_never_followed()
    {
        Files("home/me/Documents/thesis.odt", "home/me/.config/keep");
        File.CreateSymbolicLink(_temp.Path("home/me/.config/discord"), _temp.Path("home/me/Documents"));
        var found = Scan(Traces.FromApplication(Discord()));
        var only = Assert.Single(found);
        // The size of the link, not of the documents.
        Assert.NotEqual(100, only.Size);
        Assert.False(only.Stamp!.Value.IsDir);
    }

    [LinuxFact]
    public void Personal_files_are_never_recommended()
    {
        Files("home/me/.config/discord/Default/Login Data", "home/me/.discord/vault.kdbx");
        var found = Scan(Traces.FromApplication(Discord()));
        Assert.Equal(2, found.Count);
        Assert.All(found, leftover => Assert.True(leftover.Risk == Risk.PersonalData && !leftover.IsRecommended));
    }

    [LinuxFact]
    public void Publisher_directories_and_extended_mode()
    {
        Files(
            "home/me/.config/Discord Inc/Discord/a",
            "home/me/.config/discord-themes/a",
            "data/apps/discord/a",
            "home/me/.cache/discord/a");
        var traces = Traces.FromApplication(Discord());
        Assert.Equal(2, Scan(traces).Count);
        _options = new ScanOptions
        {
            Extended = true,
            Extra = [_temp.Path("data/apps")],
            Excluded = [_temp.Path("home/me/.cache")],
        };
        var found = Scan(traces);
        Assert.Equal(Confidence.Low, Find(found, "home/me/.config/discord-themes").Confidence);
        // Outside of the known locations it is only reported.
        Assert.NotNull(Find(found, "data/apps/discord").ReportOnly);
        // The directory of the publisher can hold other products too.
        Assert.Equal(Confidence.Low, Find(found, "home/me/.config/Discord Inc").Confidence);
        Assert.Equal(4, found.Count);
    }

    [LinuxFact]
    public void A_limit_or_cancellation_gives_no_wrong_size()
    {
        Files("d/1", "d/2", "d/3");
        var cancel = new CancelToken();
        Assert.Equal(300, Measure.Size(_temp.Path("d"), [], 3, cancel));
        Assert.Null(Measure.Size(_temp.Path("d"), [], 2, cancel));
        cancel.Cancel();
        Assert.Null(Measure.Size(_temp.Path("d"), [], 9, cancel));
    }

    [LinuxFact]
    public void Sizes_leave_out_what_is_listed_on_its_own_and_what_links_point_to()
    {
        Files("d/own", "d/inner/a", "d/inner/b", "elsewhere/big");
        File.CreateSymbolicLink(_temp.Path("d/link"), _temp.Path("elsewhere"));
        var all = Measure.Size(_temp.Path("d"), [], long.MaxValue, new CancelToken())!.Value;
        var without = Measure.Size(_temp.Path("d"), [_temp.Path("d/inner")], long.MaxValue, new CancelToken())!.Value;
        Assert.Equal(200, all - without);
        Assert.InRange(without, 100, 199);
        Assert.Equal(100, Measure.Size(_temp.Path("d/own"), [], 1, new CancelToken()));
    }

    [LinuxFact]
    public void Cancelling_a_scan_reports_nothing_instead_of_half_a_list()
    {
        Files("home/me/.cache/discord/data_0");
        var scanner = new LeftoverScanner(_temp.Dirs(), _options, new Samples.NoOwner());
        var cancel = new CancelToken();
        cancel.Cancel();
        var request = new ScanRequest { App = Discord(), Traces = Traces.FromApplication(Discord()), Cancel = cancel };
        Assert.Empty(scanner.Scan(request, _ => { }));
    }
}
