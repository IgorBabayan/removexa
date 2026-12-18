// What stayed behind after an uninstall, for the review of the user.

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Removexa.Core;

namespace Removexa.App.ViewModels;

public abstract class LeftoverRow;

/// <summary>The heading of one application; a click folds its items.</summary>
public sealed class LeftoverGroupRow(LeftoversViewModel owner, AppId id, string name, int count, bool collapsed) : LeftoverRow
{
    public string Name { get; } = name;
    public string Count { get; } = Util.Plural(count, "item");
    public bool Collapsed { get; } = collapsed;
    public IconKind Chevron => Collapsed ? IconKind.ChevronRight : IconKind.ChevronDown;
    public IRelayCommand Toggle { get; } = new RelayCommand(() => owner.ToggleGroup(id));
}

/// <summary>The warning above items that may hold personal data.</summary>
public sealed class LeftoverPersonalRow : LeftoverRow
{
    public string Text => "May contain your personal data. Check each item before you select it";
}

public sealed class LeftoverItemRow(LeftoversViewModel owner, Leftover leftover, bool approved, bool open, Badge? badge, bool canToggle)
    : LeftoverRow
{
    public uint Id => leftover.Id;
    public string Location { get; } = leftover.Location.ToString();
    public string Category { get; } = leftover.Category.Label();
    public string Confidence { get; } = leftover.Confidence.Label();
    public Tone ConfidenceTone { get; } = leftover.Confidence switch
    {
        Core.Confidence.High => Tone.Accent,
        Core.Confidence.Medium => Tone.Warning,
        _ => Tone.Muted,
    };
    public string Size { get; } = leftover.Size is { } size ? Util.FormatSize(size) : "unknown size";
    public bool Approved { get; } = approved;
    public bool CanToggle { get; } = canToggle;
    public Badge? Badge { get; } = badge;
    public bool Open { get; } = open;
    public string EvidenceLabel => Open ? "Hide evidence" : "Why was this found?";
    public bool OnDisk => leftover.Location is Core.Location.OnDisk;

    public IReadOnlyList<string> Evidence { get; } =
    [
        .. leftover.Evidence.Select(reason => $"• {reason}"),
        .. leftover.ReportOnly is { } limit ? new[] { $"• {limit}" } : [],
        .. leftover.NeedsElevation ? new[] { "• Removing it needs administrator rights" } : [],
    ];

    public IRelayCommand Toggle { get; } = new RelayCommand(() => owner.ToggleItem(leftover.Id));
    public IRelayCommand ToggleEvidence { get; } = new RelayCommand(() => owner.ToggleEvidence(leftover.Id));
    public IRelayCommand Reveal { get; } = new RelayCommand(() => owner.Reveal(leftover));
}

public sealed record CategoryChip(string Label, bool Active, IRelayCommand Choose);

public sealed partial class LeftoversViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly HashSet<AppId> _collapsed = [];
    private readonly HashSet<uint> _open = [];
    private Category? _category;

    public LeftoversViewModel(MainViewModel main)
    {
        _main = main;
        main.Operation.PropertyChanged += (_, _) => Rebuild();
        main.Operation.ApprovedChanged += Rebuild;
    }

    public IReadOnlyList<LeftoverRow> Rows { get; private set; } = [];

    private OperationViewModel Operation => _main.Operation;

    private Session? Session => Operation.Session is { } session && session.Leftovers().Any() ? session : null;

    internal void ToggleGroup(AppId id)
    {
        if (!_collapsed.Remove(id))
        {
            _collapsed.Add(id);
        }
        Rebuild();
    }

    internal void ToggleItem(uint id)
    {
        if (Reviewing)
        {
            Operation.Toggle(id);
        }
    }

    internal void ToggleEvidence(uint id)
    {
        if (!_open.Remove(id))
        {
            _open.Add(id);
        }
        Rebuild();
    }

    internal void Reveal(Leftover leftover)
    {
        if (leftover.Location is Location.OnDisk disk)
        {
            _main.Services.Shell.Reveal(disk.Path);
        }
    }

    public void SetCategory(Category? category)
    {
        _category = category;
        Rebuild();
    }

    /// <summary>Applications with their items; possibly personal data goes to the end of each group.</summary>
    private void Rebuild()
    {
        var rows = new List<LeftoverRow>();
        if (Session is { } session)
        {
            var outcomes = session.Cleanup.ToDictionary(outcome => outcome.Leftover);
            foreach (var item in session.Items)
            {
                var matching = item.Leftovers.Where(leftover => _category is null || leftover.Category == _category).ToList();
                if (matching.Count == 0)
                {
                    continue;
                }
                var collapsed = _collapsed.Contains(item.App.Id);
                rows.Add(new LeftoverGroupRow(this, item.App.Id, item.App.Name, matching.Count, collapsed));
                if (collapsed)
                {
                    continue;
                }
                LeftoverItemRow Item(Leftover leftover)
                {
                    Badge? badge = outcomes.TryGetValue(leftover.Id, out var outcome)
                        ? outcome.Succeeded ? new Badge("In quarantine", Tone.Accent) : new Badge("Kept: failed", Tone.Danger)
                        : leftover.ReportOnly is not null ? new Badge("Report only", Tone.Muted)
                        : leftover.Risk == Risk.Shared ? new Badge("Shared", Tone.Warning)
                        : null;
                    return new LeftoverItemRow(
                        this, leftover, Operation.Approved.Contains(leftover.Id), _open.Contains(leftover.Id), badge,
                        Reviewing && leftover.ReportOnly is null);
                }
                rows.AddRange(matching.Where(leftover => leftover.Risk != Risk.PersonalData).Select(Item));
                var personal = matching.Where(leftover => leftover.Risk == Risk.PersonalData).ToList();
                if (personal.Count > 0)
                {
                    rows.Add(new LeftoverPersonalRow());
                    rows.AddRange(personal.Select(Item));
                }
            }
        }
        Rows = rows;
        OnPropertyChanged(string.Empty);
    }

    // ----- What the page shows -----

    public bool HasLeftovers => Session is not null;

    public bool Reviewing => Session is { Phase: Phase.AwaitingUserReview } && !Operation.Running;

    public bool Busy => Operation.Running;

    public string Subtitle => Session is { } session
        ? $"Removed: {string.Join(", ", session.Items.Where(item => item.Removed).Select(item => item.App.Name))}"
        : "Nothing to review";

    public IReadOnlyList<Stat> Stats
    {
        get
        {
            var all = Operation.Leftovers().ToList();
            int Level(Confidence level) => all.Count(leftover => leftover.Confidence == level);
            return
            [
                new Stat(IconKind.ScanSearch, all.Count.Text(), "Detected leftovers"),
                new Stat(IconKind.HardDrive,
                    Util.FormatSize(all.Where(leftover => leftover.ReportOnly is null).Sum(leftover => leftover.Size ?? 0)),
                    "Estimated reclaimable"),
                new Stat(IconKind.Info,
                    $"{Level(Confidence.High).Text()} / {Level(Confidence.Medium).Text()} / {Level(Confidence.Low).Text()}",
                    "High / medium / low confidence"),
            ];
        }
    }

    public IReadOnlyList<CategoryChip> Categories
    {
        get
        {
            var all = Operation.Leftovers().ToList();
            var chips = new List<CategoryChip>
            {
                new($"All ({all.Count.Text()})", _category is null, new RelayCommand(() => SetCategory(null))),
            };
            foreach (var category in LeftoverLabels.AllCategories)
            {
                var count = all.Count(leftover => leftover.Category == category);
                if (count > 0)
                {
                    chips.Add(new CategoryChip(
                        $"{category.Label()} ({count.Text()})", _category == category, new RelayCommand(() => SetCategory(category))));
                }
            }
            return chips;
        }
    }

    public string SelectedText => $"{Util.FormatSize(Operation.ApprovedBytes)} selected";

    public string RemoveLabel => $"Remove selected ({Operation.Approved.Count.Text()})";

    public bool CanRemove => Reviewing && Operation.Approved.Count > 0;

    public string Protected => "Selected items are backed up to quarantine and verified before they are removed";

    public Notice? Report
    {
        get
        {
            if (Session is not { } session || !session.Phase.IsFinal())
            {
                return null;
            }
            var (removed, kept) = session.LeftoverCounts();
            var failed = session.Cleanup.Exists(outcome => !outcome.Succeeded);
            return new Notice(
                failed ? IconKind.TriangleAlert : IconKind.CircleCheck,
                $"{removed.Text()} moved to quarantine ({Util.FormatSize(session.QuarantinedBytes)} will be freed when they expire), {kept.Text()} kept",
                failed ? Tone.Warning : Tone.Accent);
        }
    }

    [RelayCommand]
    private void SelectRecommended() => Operation.Approve(Operation.Recommended());

    [RelayCommand]
    private void DeselectAll() => Operation.Approve([]);

    [RelayCommand]
    private void Remove()
    {
        if (CanRemove)
        {
            _main.OpenDialog(new CleanupDialog(_main));
        }
    }

    [RelayCommand]
    private Task KeepAll() => Reviewing ? Operation.CleanAsync(new HashSet<uint>()) : Task.CompletedTask;
}
