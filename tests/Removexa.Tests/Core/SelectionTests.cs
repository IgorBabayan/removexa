namespace Removexa.Tests.Core;

public class SelectionTests
{
    private static readonly AppId[] Ids =
        [.. new[] { "a", "b", "c", "d", "e" }.Select(id => AppId.Create(PackageSource.Snap, Scope.System, id))];

    [Fact]
    public void Shift_click_replaces_the_range_around_a_fixed_anchor()
    {
        var selection = new Selection();
        selection.SelectOnly(Ids[2]);
        selection.ExtendTo(Ids, Ids[4]);
        Assert.Equal(3, selection.Count);
        selection.ExtendTo(Ids, Ids[0]);
        Assert.Equal(3, selection.Count);
        Assert.True(selection.Contains(Ids[0]) && !selection.Contains(Ids[3]));
    }

    [Fact]
    public void Ctrl_click_toggles_and_moves_the_anchor()
    {
        var selection = new Selection();
        selection.Toggle(Ids[0]);
        selection.Toggle(Ids[1]);
        selection.Toggle(Ids[0]);
        Assert.Equal([Ids[1]], selection.Items);
        Assert.Equal(Ids[0], selection.Anchor);
    }

    [Fact]
    public void Refresh_keeps_what_still_exists()
    {
        var selection = new Selection();
        selection.SelectAll(Ids);
        Assert.True(selection.Retain(id => id != Ids[3]));
        Assert.Equal(4, selection.Count);
        Assert.False(selection.Retain(id => id != Ids[3]));
    }

    [Fact]
    public void Range_without_an_anchor_selects_one()
    {
        var selection = new Selection();
        selection.ExtendTo(Ids, Ids[3]);
        Assert.Equal(1, selection.Count);
    }
}
