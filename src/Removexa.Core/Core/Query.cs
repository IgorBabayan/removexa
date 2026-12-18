// Search, filters and sorting. Everything runs on an index that is built once per inventory change, so a keystroke
// costs one pass over a compact text buffer.

namespace Removexa.Core;

public enum SortKey
{
    Name,
    Size,
    Publisher,
    Installed,
    Source,
}

public enum Preset
{
    All,

    /// <summary>Installed during the last 30 days.</summary>
    Recent,

    /// <summary>At least 500 MB.</summary>
    Large,

    /// <summary>Installed for the current user only.</summary>
    UserInstalled,
}

public sealed record Filters
{
    public const long LargeBytes = 500_000_000;
    public const long RecentSeconds = 30 * 86_400;

    public string Text { get; init; } = string.Empty;
    public PackageSource? Source { get; init; }
    public Preset Preset { get; init; }

    /// <summary>The advanced view: libraries, runtimes and system packages.</summary>
    public bool Components { get; init; }

    public SortKey Sort { get; init; }
    public bool Descending { get; init; }
}

/// <summary>Lowercase <c>name \n publisher \n package id</c> of every record in one buffer, plus the order by name.</summary>
public sealed class SearchIndex
{
    private readonly char[] _text;

    /// <summary><c>_offsets[i].._offsets[i + 1]</c> is the text of record <c>i</c>.</summary>
    private readonly int[] _offsets;

    private readonly int[] _byName;

    public IReadOnlyList<Application> Apps { get; }

    public SearchIndex()
        : this([])
    {
    }

    public SearchIndex(IReadOnlyList<Application> apps)
    {
        Apps = apps;
        var text = new System.Text.StringBuilder(apps.Count * 48);
        _offsets = new int[apps.Count + 1];
        var nameEnds = new int[apps.Count];
        for (var i = 0; i < apps.Count; i++)
        {
            var app = apps[i];
            text.Append(app.Name.ToLowerInvariant());
            nameEnds[i] = text.Length;
            text.Append('\n').Append((app.Publisher ?? string.Empty).ToLowerInvariant());
            text.Append('\n').Append(app.PackageId.ToLowerInvariant());
            _offsets[i + 1] = text.Length;
        }
        _text = new char[text.Length];
        text.CopyTo(0, _text, 0, text.Length);

        _byName = new int[apps.Count];
        for (var i = 0; i < _byName.Length; i++)
        {
            _byName[i] = i;
        }
        Array.Sort(_byName, (a, b) =>
        {
            var order = _text.AsSpan(_offsets[a], nameEnds[a] - _offsets[a])
                .SequenceCompareTo(_text.AsSpan(_offsets[b], nameEnds[b] - _offsets[b]));
            return order != 0 ? order : apps[a].Id.CompareTo(apps[b].Id);
        });
    }

    public int[] Query(Filters filters) => Query(filters, Util.UnixNow());

    /// <summary>Indices into <see cref="Apps"/>, in display order. Every search word must match.</summary>
    public int[] Query(Filters filters, long now)
    {
        var words = filters.Text.ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var found = new List<int>(_byName.Length);
        foreach (var i in _byName)
        {
            var app = Apps[i];
            if (!filters.Components && app.Kind != AppKind.Application)
            {
                continue;
            }
            if (filters.Source is { } source && app.Source != source && !app.AlsoFrom.Contains(source))
            {
                continue;
            }
            var matches = filters.Preset switch
            {
                Preset.Recent => app.InstalledAt is { } at && now - at <= Filters.RecentSeconds,
                Preset.Large => app.Size >= Filters.LargeBytes,
                Preset.UserInstalled => app.Scope == Scope.User,
                _ => true,
            };
            if (!matches)
            {
                continue;
            }
            var text = _text.AsSpan(_offsets[i], _offsets[i + 1] - _offsets[i]);
            foreach (var word in words)
            {
                if (text.IndexOf(word, StringComparison.Ordinal) < 0)
                {
                    matches = false;
                    break;
                }
            }
            if (matches)
            {
                found.Add(i);
            }
        }

        var result = found.ToArray();
        // Unknown values go last in both directions. The sorts are stable, so equal values keep the order by name.
        switch (filters.Sort)
        {
            case SortKey.Name:
                if (filters.Descending)
                {
                    Array.Reverse(result);
                }
                break;
            case SortKey.Size:
                SortKnown(result, filters.Descending, i => Apps[i].Size, Comparer<long>.Default);
                break;
            case SortKey.Installed:
                SortKnown(result, filters.Descending, i => Apps[i].InstalledAt, Comparer<long>.Default);
                break;
            case SortKey.Source:
                SortKnown(result, filters.Descending, i => Apps[i].Source.Label(), StringComparer.Ordinal);
                break;
            case SortKey.Publisher:
                SortKnown(result, filters.Descending, i => Apps[i].Publisher?.ToLowerInvariant(), StringComparer.Ordinal);
                break;
        }
        return result;
    }

    private static void SortKnown<TKey>(int[] rows, bool descending, Func<int, TKey?> key, IComparer<TKey> comparer)
        where TKey : struct
    {
        var keys = Array.ConvertAll<int, TKey?>(rows, row => key(row));
        StableSort(rows, keys, (a, b) => (a, b) switch
        {
            ({ } x, { } y) => descending ? comparer.Compare(y, x) : comparer.Compare(x, y),
            _ => b.HasValue.CompareTo(a.HasValue),
        });
    }

    private static void SortKnown(int[] rows, bool descending, Func<int, string?> key, IComparer<string> comparer)
    {
        var keys = Array.ConvertAll<int, string?>(rows, row => key(row));
        StableSort(rows, keys, (a, b) => (a, b) switch
        {
            ({ } x, { } y) => descending ? comparer.Compare(y, x) : comparer.Compare(x, y),
            _ => (b is not null).CompareTo(a is not null),
        });
    }

    /// <summary><see cref="Array.Sort(Array)"/> is not stable, so the position breaks ties.</summary>
    private static void StableSort<TKey>(int[] rows, TKey[] keys, Comparison<TKey> compare)
    {
        var order = new int[rows.Length];
        for (var i = 0; i < order.Length; i++)
        {
            order[i] = i;
        }
        Array.Sort(order, (a, b) =>
        {
            var result = compare(keys[a], keys[b]);
            return result != 0 ? result : a.CompareTo(b);
        });
        var sorted = new int[rows.Length];
        for (var i = 0; i < order.Length; i++)
        {
            sorted[i] = rows[order[i]];
        }
        sorted.CopyTo(rows, 0);
    }
}
