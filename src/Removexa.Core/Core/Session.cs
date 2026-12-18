// One uninstall operation from confirmation to report. Sessions are saved on every transition, so an interrupted one
// can be reconciled with the real state of the system on the next start.

using System.Text.Json.Serialization;

namespace Removexa.Core;

public enum Phase
{
    Idle,
    Preparing,
    AnalyzingApplications,
    CreatingRecoveryPoint,
    Uninstalling,
    ScanningLeftovers,
    AwaitingUserReview,
    Quarantining,
    Cleaning,
    Completed,
    Failed,
    PartiallyCompleted,
    RebootRequired,
    Interrupted,
    Cancelled,
}

public enum ItemStatus
{
    Queued,
    Preparing,
    Uninstalling,
    Uninstalled,
    Scanning,
    AwaitingReview,
    Cleaning,
    Completed,
    Skipped,
    Failed,
    RebootRequired,
}

public static class SessionLabels
{
    public static bool IsFinal(this Phase phase) =>
        phase is Phase.Completed or Phase.Failed or Phase.PartiallyCompleted or Phase.Cancelled;

    /// <summary>The work can be continued by the user.</summary>
    public static bool IsResumable(this Phase phase) =>
        phase is Phase.AwaitingUserReview or Phase.RebootRequired or Phase.Interrupted;

    public static string Label(this Phase phase) => phase switch
    {
        Phase.Idle => "Idle",
        Phase.Preparing => "Preparing",
        Phase.AnalyzingApplications => "Analyzing applications",
        Phase.CreatingRecoveryPoint => "Creating recovery point",
        Phase.Uninstalling => "Uninstalling",
        Phase.ScanningLeftovers => "Scanning for leftovers",
        Phase.AwaitingUserReview => "Waiting for your review",
        Phase.Quarantining => "Moving to quarantine",
        Phase.Cleaning => "Checking the result",
        Phase.Completed => "Completed",
        Phase.Failed => "Failed",
        Phase.PartiallyCompleted => "Partially completed",
        Phase.RebootRequired => "Restart required",
        Phase.Interrupted => "Interrupted",
        _ => "Cancelled",
    };

    /// <summary>The complete transition table. Anything else is a bug and is refused.</summary>
    public static bool CanBecome(this Phase phase, Phase next) => phase switch
    {
        Phase.Idle => next is Phase.Preparing,
        Phase.Preparing => next is Phase.AnalyzingApplications or Phase.Failed or Phase.Cancelled,
        Phase.AnalyzingApplications => next is Phase.CreatingRecoveryPoint or Phase.Failed or Phase.Cancelled,
        Phase.CreatingRecoveryPoint =>
            next is Phase.Uninstalling or Phase.Failed or Phase.Cancelled or Phase.Interrupted,
        Phase.Uninstalling => next is Phase.ScanningLeftovers or Phase.RebootRequired or Phase.Failed
            or Phase.Cancelled or Phase.PartiallyCompleted or Phase.Interrupted,
        Phase.ScanningLeftovers => next is Phase.AwaitingUserReview or Phase.Completed
            or Phase.PartiallyCompleted or Phase.RebootRequired or Phase.Interrupted or Phase.Cancelled,
        Phase.AwaitingUserReview =>
            next is Phase.Quarantining or Phase.Completed or Phase.PartiallyCompleted or Phase.RebootRequired,
        Phase.Quarantining => next is Phase.Cleaning or Phase.Interrupted,
        Phase.Cleaning =>
            next is Phase.Completed or Phase.PartiallyCompleted or Phase.RebootRequired or Phase.Interrupted,
        Phase.RebootRequired or Phase.Interrupted => next is Phase.ScanningLeftovers or Phase.Completed
            or Phase.PartiallyCompleted or Phase.Failed or Phase.Cancelled,
        _ => false,
    };

    public static string Label(this ItemStatus status) => status switch
    {
        ItemStatus.Queued => "Queued",
        ItemStatus.Preparing => "Preparing",
        ItemStatus.Uninstalling => "Uninstalling",
        ItemStatus.Uninstalled => "Uninstalled",
        ItemStatus.Scanning => "Scanning",
        ItemStatus.AwaitingReview => "Awaiting review",
        ItemStatus.Cleaning => "Cleaning",
        ItemStatus.Completed => "Completed",
        ItemStatus.Skipped => "Skipped",
        ItemStatus.Failed => "Failed",
        _ => "Restart required",
    };
}

public sealed class SessionItem
{
    public required Application App { get; set; }
    public Preview Preview { get; set; } = new();
    public ItemStatus Status { get; set; }

    /// <summary>The inventory source confirmed that the application is gone.</summary>
    public bool Removed { get; set; }

    public string? Error { get; set; }
    public int? ExitCode { get; set; }
    public long DurationMs { get; set; }
    public List<string> Output { get; set; } = [];
    public List<Leftover> Leftovers { get; set; } = [];

    public SessionItem Clone()
    {
        var copy = (SessionItem)MemberwiseClone();
        copy.Output = [.. Output];
        copy.Leftovers = [.. Leftovers];
        return copy;
    }
}

public sealed class InvalidTransitionException(Phase from, Phase to)
    : InvalidOperationException($"{from} cannot become {to}")
{
    public Phase From { get; } = from;
    public Phase To { get; } = to;
}

public sealed class Session
{
    public string Id { get; set; } = string.Empty;
    public long StartedAt { get; set; }
    public long? FinishedAt { get; set; }
    public Phase Phase { get; set; }
    public List<SessionItem> Items { get; set; } = [];
    public RecoveryPoint? Recovery { get; set; }
    public List<CleanupOutcome> Cleanup { get; set; } = [];
    public string? Error { get; set; }
    public long? FreeBefore { get; set; }
    public long? FreeAfter { get; set; }

    public Session()
    {
    }

    public Session(IEnumerable<Application> apps)
    {
        Id = Util.NewId();
        StartedAt = Util.UnixNow();
        Items = apps.Select(app => new SessionItem { App = app }).ToList();
    }

    /// <summary>
    /// A copy that another thread can read while the engine goes on. Applications, previews and leftovers are never
    /// changed after they were created, so they are shared.
    /// </summary>
    public Session Clone()
    {
        var copy = (Session)MemberwiseClone();
        copy.Items = Items.ConvertAll(item => item.Clone());
        copy.Cleanup = [.. Cleanup];
        return copy;
    }

    /// <summary>Refuses transitions that the table does not have, and changes nothing then.</summary>
    public void Advance(Phase next)
    {
        if (!Phase.CanBecome(next))
        {
            throw new InvalidTransitionException(Phase, next);
        }
        Phase = next;
        if (next.IsFinal())
        {
            FinishedAt = Util.UnixNow();
        }
    }

    public IEnumerable<Leftover> Leftovers() => Items.SelectMany(item => item.Leftovers);

    public SessionItem? Item(AppId id) => Items.Find(item => item.App.Id == id);

    [JsonIgnore]
    public int RemovedCount => Items.Count(item => item.Removed);

    /// <summary><c>(removed, kept)</c> leftovers.</summary>
    public (int Removed, int Kept) LeftoverCounts()
    {
        var removed = Cleanup.Count(outcome => outcome.Succeeded);
        return (removed, Math.Max(0, Leftovers().Count() - removed));
    }

    /// <summary>Space the quarantined items free once they expire.</summary>
    [JsonIgnore]
    public long QuarantinedBytes => Cleanup.Where(outcome => outcome.Succeeded).Sum(outcome => outcome.Size);

    /// <summary>Measured change of free space on the system volume.</summary>
    [JsonIgnore]
    public long? FreedBytes => FreeAfter - FreeBefore;

    /// <summary>The final phase that matches what really happened.</summary>
    public Phase Outcome()
    {
        var trouble = Cleanup.Exists(outcome => !outcome.Succeeded)
            || Items.Exists(item => item.Status is ItemStatus.Failed or ItemStatus.Skipped || !item.Removed);
        return RemovedCount == 0 ? Phase.Failed : trouble ? Phase.PartiallyCompleted : Phase.Completed;
    }

    /// <summary>
    /// After a crash or restart: nothing is assumed to have worked. <paramref name="installed"/> asks the live
    /// inventory; <c>null</c> means it could not tell. Returns whether the session changed.
    /// </summary>
    public bool Reconcile(Func<Application, bool?> installed)
    {
        if (Phase.IsFinal() || Phase == Phase.AwaitingUserReview)
        {
            return false;
        }
        if (Phase is not (Phase.RebootRequired or Phase.Interrupted))
        {
            Advance(Phase.CanBecome(Phase.Interrupted) ? Phase.Interrupted : Phase.Cancelled);
        }
        foreach (var item in Items)
        {
            switch (installed(item.App))
            {
                case false when item.Status is not (ItemStatus.Queued or ItemStatus.Skipped):
                    item.Removed = true;
                    item.Status = ItemStatus.Uninstalled;
                    item.Error = null;
                    break;
                case true:
                    item.Removed = false;
                    if (item.Status != ItemStatus.Skipped)
                    {
                        item.Status = ItemStatus.Failed;
                        item.Error ??= "It is still installed";
                    }
                    break;
            }
        }
        return true;
    }
}
