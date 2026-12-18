namespace Removexa.Tests.Core;

public class UtilTests
{
    [Fact]
    public void Sizes_use_decimal_units()
    {
        Assert.Equal("0 B", Util.FormatSize(0));
        Assert.Equal("40 KB", Util.FormatSize(40_000));
        Assert.Equal("1.24 GB", Util.FormatSize(1_240_000_000));
        Assert.Equal("1.0 MB", Util.FormatSize(999_999));
    }

    [Fact]
    public void Dates_round_trip_and_reject_nonsense()
    {
        Assert.Equal("2024-02-29", Util.FormatDate(Util.UnixFromDate(2024, 2, 29)!.Value));
        Assert.Equal(0, Util.UnixFromDate(1970, 1, 1));
        Assert.Null(Util.UnixFromDate(2023, 2, 29));
        Assert.Null(Util.UnixFromDate(2023, 13, 1));
        Assert.Equal("1970-01-01 02:00", Util.FormatDateTime(0, 7200));
    }

    [Fact]
    public void Ids_are_path_safe()
    {
        Assert.True(Util.IsValidId(Util.NewId()));
        Assert.NotEqual(Util.NewId(), Util.NewId());
        Assert.All(new[] { "", "../x", "a/b", "A", "1 2" }, bad => Assert.False(Util.IsValidId(bad), bad));
    }

    [Fact]
    public void Plurals() =>
        Assert.Equal(["0 items", "1 item", "2 items"], new[] { 0, 1, 2 }.Select(n => Util.Plural(n, "item")));
}
