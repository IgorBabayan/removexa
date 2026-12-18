namespace Removexa.Tests.Core;

public class QueryTests
{
    private const long Now = Filters.RecentSeconds + 300;

    private static SearchIndex Index()
    {
        static Application App(string name, string? publisher, long? size, long? at, AppKind kind) =>
            new(PackageSource.Pacman, Scope.System, name.ToLowerInvariant(), name)
            {
                Publisher = publisher,
                Size = size,
                InstalledAt = at,
                Kind = kind,
            };

        return new SearchIndex(
        [
            App("Zed", "Zed Industries", 185_000_000, 100, AppKind.Application),
            App("discord", "Discord Inc.", 438_000_000, null, AppKind.Application),
            App("Steam", "Valve", 1_240_000_000, Filters.RecentSeconds + 200, AppKind.Application),
            App("glibc", null, null, null, AppKind.Component),
            App("Ärger", null, null, null, AppKind.Application),
        ]);
    }

    private static string[] Names(SearchIndex index, Filters filters) =>
        [.. index.Query(filters, Now).Select(i => index.Apps[i].Name)];

    [Fact]
    public void Searches_name_publisher_and_package_id_with_all_words()
    {
        var index = Index();
        Assert.Equal(["Steam"], Names(index, new Filters { Text = "VALVE" }));
        Assert.Equal(["discord"], Names(index, new Filters { Text = "inc dis" }));
        Assert.Equal(["Ärger"], Names(index, new Filters { Text = "ärg" }));
        Assert.Empty(Names(index, new Filters { Text = "zed valve" }));
    }

    [Fact]
    public void Components_need_the_advanced_view()
    {
        var index = Index();
        Assert.DoesNotContain("glibc", Names(index, new Filters()));
        Assert.Contains("glibc", Names(index, new Filters { Components = true }));
    }

    [Fact]
    public void Unknown_values_sort_last_in_both_directions()
    {
        var index = Index();
        Assert.Equal(["Steam", "discord", "Zed", "Ärger"], Names(index, new Filters { Sort = SortKey.Size, Descending = true }));
        Assert.Equal(["Zed", "discord", "Steam", "Ärger"], Names(index, new Filters { Sort = SortKey.Size }));
    }

    [Fact]
    public void Presets()
    {
        var index = Index();
        Assert.Equal(["Steam"], Names(index, new Filters { Preset = Preset.Recent }));
        Assert.Equal(["Steam"], Names(index, new Filters { Preset = Preset.Large }));
        Assert.Empty(Names(index, new Filters { Source = PackageSource.Snap }));
    }

    [Fact]
    public void Names_are_ordered_without_regard_to_case_and_publishers_too()
    {
        var index = Index();
        Assert.Equal(["discord", "Steam", "Zed", "Ärger"], Names(index, new Filters()));
        Assert.Equal(["Ärger", "Zed", "Steam", "discord"], Names(index, new Filters { Descending = true }));
        Assert.Equal(["discord", "Steam", "Zed", "Ärger"], Names(index, new Filters { Sort = SortKey.Publisher }));
    }
}
