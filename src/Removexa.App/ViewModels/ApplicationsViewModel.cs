// The list of installed applications with search, filters, selection and the details of what is selected.

using System.Collections;
using System.Collections.Specialized;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Removexa.Core;

namespace Removexa.App.ViewModels;

/// <summary>One visible application. Created when its row is shown for the first time.</summary>
public sealed partial class AppRow(Application app, IIconSource icons) : ObservableObject
{
    public Application App { get; } = app;
    public string Name => App.Name;
    public string Publisher => App.Publisher ?? string.Empty;
    public string Version => App.Version ?? string.Empty;
    public string Source => App.Source.Label();
    public string Size => App.Size is { } size ? Util.FormatSize(size) : "—";
    public string Installed => App.InstalledAt is { } date ? Util.FormatDate(date) : "—";
    public string Letter => Ui.Letter(App.Name);
    public Color Color => Ui.AvatarColor(App.Name);
    public bool IsComponent => App.Kind != AppKind.Application;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    /// <summary>Asked when the row is drawn, which starts loading the icon.</summary>
    public IImage? Icon => icons.Get(App);

    public void IconLoaded() => OnPropertyChanged(nameof(Icon));
}

/// <summary>The rows of a query. Only the rows that are shown exist as objects.</summary>
public sealed class RowList(IReadOnlyList<Application> apps, int[] order, Func<Application, AppRow> row)
    : IList, IReadOnlyList<AppRow>, INotifyCollectionChanged
{
    public int Count => order.Length;

    public AppRow this[int index] => row(apps[order[index]]);

    public Application AppAt(int index) => apps[order[index]];

#pragma warning disable CS0067 // The list never changes; a new query makes a new list.
    public event NotifyCollectionChangedEventHandler? CollectionChanged;
#pragma warning restore CS0067

    public IEnumerator<AppRow> GetEnumerator()
    {
        for (var i = 0; i < order.Length; i++)
        {
            yield return this[i];
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    object? IList.this[int index]
    {
        get => this[index];
        set => throw new NotSupportedException();
    }

    public bool IsFixedSize => true;
    public bool IsReadOnly => true;
    public bool IsSynchronized => false;
    public object SyncRoot => this;

    public int Add(object? value) => throw new NotSupportedException();

    public void Clear() => throw new NotSupportedException();

    public bool Contains(object? value) => IndexOf(value) >= 0;

    public int IndexOf(object? value)
    {
        if (value is AppRow wanted)
        {
            for (var i = 0; i < order.Length; i++)
            {
                if (apps[order[i]].Id == wanted.App.Id)
                {
                    return i;
                }
            }
        }
        return -1;
    }

    public void Insert(int index, object? value) => throw new NotSupportedException();

    public void Remove(object? value) => throw new NotSupportedException();

    public void RemoveAt(int index) => throw new NotSupportedException();

    public void CopyTo(Array array, int index)
    {
        for (var i = 0; i < order.Length; i++)
        {
            array.SetValue(this[i], index + i);
        }
    }
}

public sealed record MenuChoice(string Label, bool Active, Action Choose)
{
    public IRelayCommand Command { get; } = new RelayCommand(Choose);
}

public sealed record SelectedApp(string Name, string Size, string Letter, Color Color);

public sealed partial class ApplicationsViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly Dictionary<AppId, AppRow> _rows = [];
    private int[] _order = [];

    public ApplicationsViewModel(MainViewModel main)
    {
        _main = main;
        main.Inventory.Changed += InventoryChanged;
        main.Services.Icons.Loaded += id =>
        {
            if (_rows.TryGetValue(id, out var row))
            {
                row.IconLoaded();
            }
        };
        main.Recovery.Changed += () => OnPropertyChanged(string.Empty);
        main.Operation.PropertyChanged += (_, _) => OnPropertyChanged(nameof(UninstallLabel));
        Rows = new RowList([], [], Row);
    }

    public Selection Selection { get; } = new();

    public Filters Filters { get; private set; } = new();

    public RowList Rows { get; private set; }

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool ShowDetails { get; set; } = true;

    /// <summary>The row to bring into view after a step with the keyboard.</summary>
    public event Action<int>? Reveal;

    partial void OnSearchTextChanged(string value) => Filter(filters => filters with { Text = value });

    private AppRow Row(Application app)
    {
        if (!_rows.TryGetValue(app.Id, out var row) || !ReferenceEquals(row.App, app))
        {
            row = new AppRow(app, _main.Services.Icons) { IsSelected = Selection.Contains(app.Id) };
            _rows[app.Id] = row;
        }
        return row;
    }

    private void InventoryChanged()
    {
        var inventory = _main.Inventory;
        // A refresh keeps the selection; only what is really gone leaves it.
        if (inventory.Live)
        {
            Selection.Retain(id => inventory.Get(id) is not null);
        }
        _rows.Clear();
        Query();
    }

    private void Query()
    {
        var index = _main.Inventory.Index;
        _order = index.Query(Filters);
        Rows = new RowList(index.Apps, _order, Row);
        OnPropertyChanged(string.Empty);
    }

    public void Filter(Func<Filters, Filters> change)
    {
        var changed = change(Filters);
        if (changed != Filters)
        {
            Filters = changed;
            Query();
        }
    }

    private void SelectionChanged()
    {
        foreach (var row in _rows.Values)
        {
            row.IsSelected = Selection.Contains(row.App.Id);
        }
        OnPropertyChanged(string.Empty);
    }

    private List<AppId> Order() => Array.ConvertAll(_order, i => _main.Inventory.Apps[i].Id).ToList();

    /// <summary>A click on a row: alone, with Ctrl (toggle) or with Shift (range).</summary>
    public void Click(AppId id, bool toggle, bool extend)
    {
        if (extend)
        {
            Selection.ExtendTo(Order(), id);
        }
        else if (toggle)
        {
            Selection.Toggle(id);
        }
        else
        {
            Selection.SelectOnly(id);
        }
        SelectionChanged();
    }

    /// <summary>The checkbox of a row.</summary>
    public void Check(AppId id)
    {
        Selection.Toggle(id);
        SelectionChanged();
    }

    /// <summary>Arrow keys: moves the selection, or extends it with Shift.</summary>
    public void Step(int delta, bool extend)
    {
        if (_order.Length == 0)
        {
            return;
        }
        var order = Order();
        var selected = order.Select((id, i) => (id, i)).Where(pair => Selection.Contains(pair.id)).Select(pair => pair.i).ToList();
        var anchor = Selection.Anchor is { } id ? order.IndexOf(id) : -1;
        int cursor;
        if (extend && selected.Count > 0)
        {
            // The end that is not the anchor moves.
            cursor = selected[0] == anchor ? selected[^1] : selected[0];
        }
        else
        {
            cursor = anchor >= 0 ? anchor : delta > 0 ? -1 : order.Count;
        }
        var next = Math.Clamp(cursor + delta, 0, order.Count - 1);
        if (extend && anchor >= 0)
        {
            Selection.ExtendTo(order, order[next]);
        }
        else
        {
            Selection.SelectOnly(order[next]);
        }
        SelectionChanged();
        Reveal?.Invoke(next);
    }

    [RelayCommand]
    public void ToggleAll()
    {
        var order = Order();
        if (order.Count > 0 && order.TrueForAll(Selection.Contains))
        {
            Selection.DeselectAll(order);
        }
        else
        {
            Selection.SelectAll(order);
        }
        SelectionChanged();
    }

    [RelayCommand]
    public void SelectAllMatching()
    {
        Selection.SelectAll(Order());
        SelectionChanged();
    }

    [RelayCommand]
    public void ClearSelection()
    {
        Selection.Clear();
        SelectionChanged();
    }

    [RelayCommand]
    private void ClearSearch() => SearchText = string.Empty;

    [RelayCommand]
    private Task Refresh() => _main.Inventory.RefreshAsync();

    [RelayCommand]
    private void ToggleDetails() => ShowDetails = !ShowDetails;

    [RelayCommand]
    public Task Uninstall() => _main.UninstallSelectedAsync();

    [RelayCommand]
    private void OpenFolder()
    {
        if (SelectedApps() is [{ InstallPath: { } path }])
        {
            _main.Services.Shell.Reveal(path);
        }
    }

    [RelayCommand]
    private void SetPreset(string name) => Filter(filters => filters with { Preset = Enum.Parse<Preset>(name) });

    [RelayCommand]
    private void SortBy(string name)
    {
        var key = Enum.Parse<SortKey>(name);
        Filter(filters => filters.Sort == key
            ? filters with { Descending = !filters.Descending }
            : filters with { Sort = key, Descending = key is SortKey.Size or SortKey.Installed });
    }

    public List<Application> SelectedApps()
    {
        var apps = Selection.Items.Select(_main.Inventory.Get).OfType<Application>().ToList();
        apps.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        return apps;
    }

    /// <summary>The names in the order of the list, for tests and diagnostics.</summary>
    public List<string> VisibleNames() => Array.ConvertAll(_order, i => _main.Inventory.Apps[i].Name).ToList();

    // ----- What the page shows -----

    public string Subtitle => $"Manage and safely remove installed software. {_order.Length.Text()} shown";

    public bool Loading => _main.Inventory.Loading;

    public bool HasSearch => SearchText.Length > 0;

    public IReadOnlyList<Notice> Problems => _main.Inventory.Problems
        .Select(problem => new Notice(IconKind.TriangleAlert, $"{problem.Source} could not be read: {problem.Error}", Tone.Warning))
        .ToList();

    public IReadOnlyList<Stat> Stats
    {
        get
        {
            var apps = _main.Inventory.Apps;
            var recovery = _main.Recovery;
            var protection = (recovery.Statuses.Count == 0, recovery.IsReady) switch
            {
                (true, _) => new Stat(IconKind.ShieldCheck, "Checking", "Recovery protection", Tone.Muted),
                (_, true) => new Stat(IconKind.ShieldCheck, "Ready", "Recovery protection", Tone.Accent),
                _ => new Stat(IconKind.ShieldAlert, "Not set up", "Recovery protection", Tone.Warning),
            };
            return
            [
                new Stat(IconKind.Package, apps.Count(app => app.Kind == AppKind.Application).Text(), "Installed applications"),
                new Stat(IconKind.HardDrive, Util.FormatSize(apps.Sum(app => app.Size ?? 0)), "Total known size"),
                protection,
            ];
        }
    }

    public string SourceLabel => Filters.Source?.Label() ?? "All sources";

    public string SortLabel => $"Sort: {Filters.Sort}";

    public bool PresetAll => Filters.Preset == Preset.All;
    public bool PresetRecent => Filters.Preset == Preset.Recent;
    public bool PresetLarge => Filters.Preset == Preset.Large;
    public bool PresetUser => Filters.Preset == Preset.UserInstalled;

    public IReadOnlyList<MenuChoice> SourceChoices
    {
        get
        {
            var counts = _main.Inventory.Apps.GroupBy(app => app.Source).OrderBy(group => group.Key.Label(), StringComparer.Ordinal);
            var choices = new List<MenuChoice>
            {
                new($"All sources ({_main.Inventory.Apps.Count.Text()})", Filters.Source is null,
                    () => Filter(filters => filters with { Source = null })),
            };
            choices.AddRange(counts.Select(group => new MenuChoice(
                $"{group.Key.Label()} ({group.Count().Text()})",
                Filters.Source == group.Key,
                () => Filter(filters => filters with { Source = group.Key }))));
            choices.Add(new MenuChoice("Show system components", Filters.Components,
                () => Filter(filters => filters with { Components = !filters.Components })));
            return choices;
        }
    }

    public IReadOnlyList<MenuChoice> SortChoices
    {
        get
        {
            (string Label, SortKey Key, bool Descending)[] all =
            [
                ("Name", SortKey.Name, false),
                ("Size, largest first", SortKey.Size, true),
                ("Size, smallest first", SortKey.Size, false),
                ("Newest first", SortKey.Installed, true),
                ("Oldest first", SortKey.Installed, false),
                ("Publisher", SortKey.Publisher, false),
                ("Source", SortKey.Source, false),
            ];
            return all.Select(choice => new MenuChoice(
                choice.Label,
                Filters.Sort == choice.Key && Filters.Descending == choice.Descending,
                () => Filter(filters => filters with { Sort = choice.Key, Descending = choice.Descending }))).ToList();
        }
    }

    /// <summary><c>null</c> when some of the matching rows are selected.</summary>
    public bool? AllSelected
    {
        get
        {
            var selected = _order.Count(i => Selection.Contains(_main.Inventory.Apps[i].Id));
            return selected == 0 ? false : selected == _order.Length ? true : null;
        }
    }

    public bool IsEmpty => _order.Length == 0;

    public string EmptyTitle => (Loading, _main.Inventory.Apps.Count) switch
    {
        (true, 0) => "Reading installed applications",
        (false, 0) => "No applications were found",
        _ => "Nothing matches",
    };

    public string EmptyText => (Loading, _main.Inventory.Apps.Count) switch
    {
        (true, 0) => "This takes a moment on the first start",
        (false, 0) => "No supported package source answered. See Settings > Diagnostics for details",
        _ => "Change the search text or the filters",
    };

    public bool NothingSelected => Selection.IsEmpty;
    public bool OneSelected => Selection.Count == 1 && SelectedApps().Count == 1;
    public bool SeveralSelected => !NothingSelected && !OneSelected;

    public AppRow? Selected => SelectedApps() is [var app] ? Row(app) : null;

    public IReadOnlyList<Fact> Facts
    {
        get
        {
            if (SelectedApps() is not [var app])
            {
                return [];
            }
            var sources = app.AlsoFrom.Prepend(app.Source).Select(source => source.Label());
            var facts = new List<Fact>
            {
                new("Version", app.Version ?? "Unknown"),
                new("Size", app.Size is { } size ? Util.FormatSize(size) : "Unknown"),
                new("Installed", app.InstalledAt is { } date ? Util.FormatDate(date) : "Unknown"),
                new("Source", string.Join(", ", sources)),
                new("Package", app.PackageId),
                new("Scope", app.Scope.Label()),
                new("Location", app.InstallPath ?? (app.Source == PackageSource.Manual ? "Unknown" : "Managed by the package")),
                new("Metadata", app.Reliability.Label()),
                new("Removal", app.Method.IsSupported ? app.Method.Summary() : "Not supported"),
            };
            if (app.NeedsElevation)
            {
                facts.Add(new Fact("Rights", "Administrator"));
            }
            return facts;
        }
    }

    public string? SelectedDescription => SelectedApps() is [var app] ? app.Description : null;

    public Notice? Blocker => SelectedApps() is [var app] && app.RemovalBlocker() is { } reason
        ? new Notice(IconKind.CircleAlert, reason, Tone.Warning)
        : null;

    public bool CanOpenFolder => SelectedApps() is [{ InstallPath: not null }];

    public Notice Protection => _main.Recovery.IsReady || _main.Recovery.Statuses.Count == 0
        ? new Notice(IconKind.ShieldCheck, "A recovery point is created before the uninstall", Tone.Accent)
        : new Notice(IconKind.ShieldAlert, "No recovery provider is ready, so removals are blocked. See Recovery", Tone.Warning);

    public string SelectionTitle => $"{Selection.Count.Text()} applications selected";

    public string SelectionSize
    {
        get
        {
            var apps = SelectedApps();
            var known = Util.FormatSize(apps.Sum(app => app.Size ?? 0));
            var unknown = apps.Count(app => app.Size is null);
            return unknown == 0 ? $"{known} total installed size"
                : unknown == apps.Count ? "Installed size unknown"
                : $"{known} total known size, {unknown.Text()} unknown";
        }
    }

    public string? SkippedText => SelectedApps().Count(app => !app.IsRemovable) is > 0 and var skipped && SeveralSelected
        ? $"{skipped.Text()} of them cannot be removed and will be skipped"
        : null;

    public IReadOnlyList<SelectedApp> SelectedList => SelectedApps().Take(8)
        .Select(app => new SelectedApp(
            app.Name, app.Size is { } size ? Util.FormatSize(size) : "unknown", Ui.Letter(app.Name), Ui.AvatarColor(app.Name)))
        .ToList();

    public string? MoreSelected => Selection.Count > 8 ? $"and {(Selection.Count - 8).Text()} more" : null;

    public bool CanUninstall => !_main.Operation.Running && SelectedApps().Exists(app => app.IsRemovable);

    public string UninstallLabel => _main.Operation is { Running: true, Phase: Phase.Preparing or Phase.Idle or Phase.AnalyzingApplications }
        ? "Analyzing…"
        : OneSelected ? "Uninstall" : $"Uninstall selected ({SelectedApps().Count(app => app.IsRemovable).Text()})";

    public string? ResumeHint => !_main.Operation.Running && _main.History.Resumable() is { } session
        ? $"An earlier operation is not finished: {string.Join(", ", session.Items.Select(item => item.App.Name))} ({session.Phase.Label()})"
        : null;

    /// <summary>The history was read again, which decides whether an unfinished operation is offered.</summary>
    public void Refreshed() => OnPropertyChanged(nameof(ResumeHint));

    [RelayCommand]
    private Task Resume()
    {
        if (_main.History.Resumable() is not { } session)
        {
            return Task.CompletedTask;
        }
        _main.Go(AppPage.Operation);
        return _main.Operation.ResumeAsync(session);
    }
}
