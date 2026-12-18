// Multi-selection with the usual click, Ctrl+click and Shift+click rules.

namespace Removexa.Core;

public sealed class Selection
{
    private readonly HashSet<AppId> _selected = [];

    /// <summary>Where a Shift+click range starts.</summary>
    public AppId? Anchor { get; private set; }

    public int Count => _selected.Count;

    public bool IsEmpty => _selected.Count == 0;

    public bool Contains(AppId id) => _selected.Contains(id);

    public IReadOnlyCollection<AppId> Items => _selected;

    public void SelectOnly(AppId id)
    {
        _selected.Clear();
        _selected.Add(id);
        Anchor = id;
    }

    public void Toggle(AppId id)
    {
        if (!_selected.Remove(id))
        {
            _selected.Add(id);
        }
        Anchor = id;
    }

    /// <summary>Replaces the selection with the range from the anchor to <paramref name="id"/>, in display order. The anchor stays.</summary>
    public void ExtendTo(IReadOnlyList<AppId> order, AppId id)
    {
        var end = IndexOf(order, id);
        if (end < 0)
        {
            return;
        }
        var start = Anchor is { } anchor ? IndexOf(order, anchor) : -1;
        if (start < 0)
        {
            SelectOnly(id);
            return;
        }
        _selected.Clear();
        for (var i = Math.Min(start, end); i <= Math.Max(start, end); i++)
        {
            _selected.Add(order[i]);
        }
    }

    public void SelectAll(IEnumerable<AppId> ids) => _selected.UnionWith(ids);

    public void DeselectAll(IEnumerable<AppId> ids) => _selected.ExceptWith(ids);

    public void Clear()
    {
        _selected.Clear();
        Anchor = null;
    }

    /// <summary>After a refresh: drops only what no longer exists. Returns whether anything changed.</summary>
    public bool Retain(Func<AppId, bool> exists)
    {
        var removed = _selected.RemoveWhere(id => !exists(id));
        if (Anchor is { } anchor && !exists(anchor))
        {
            Anchor = null;
        }
        return removed > 0;
    }

    private static int IndexOf(IReadOnlyList<AppId> order, AppId id)
    {
        for (var i = 0; i < order.Count; i++)
        {
            if (order[i] == id)
            {
                return i;
            }
        }
        return -1;
    }
}
