// Confirmations. Every destructive step passes through one of these.

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Removexa.Core;
using Removexa.Platform;

namespace Removexa.App.ViewModels;

public abstract partial class DialogViewModel(MainViewModel main, string title) : ObservableObject
{
    protected MainViewModel Main { get; } = main;

    public string Title { get; } = title;

    /// <summary>Escape and the Cancel buttons. Nothing has happened yet when a dialog is open.</summary>
    [RelayCommand]
    public virtual void Cancel() => Main.CloseDialog();

    /// <summary>A question of the running engine needs a real answer and cannot be dismissed.</summary>
    public virtual bool CanDismiss => true;
}

/// <summary>A text with one destructive action.</summary>
public sealed partial class ConfirmDialog(MainViewModel main, string title, string text, string action, Action confirm)
    : DialogViewModel(main, title)
{
    public string Text { get; } = text;
    public string ActionLabel { get; } = action;

    [RelayCommand]
    private void Confirm()
    {
        Main.CloseDialog();
        confirm();
    }
}

/// <summary>An uninstall failed and others wait: go on or stop the batch.</summary>
public sealed partial class FailureQuestionDialog(MainViewModel main, string app, string error)
    : DialogViewModel(main, $"{app} was not removed")
{
    public Notice Error { get; } = new(IconKind.CircleAlert, error, Tone.Danger);

    public string Text => "Its files are left alone. Do you want to go on with the next application?";

    public override bool CanDismiss => false;

    public override void Cancel()
    {
    }

    [RelayCommand]
    private void Stop() => Main.Operation.AnswerFailure(FailureChoice.Stop);

    [RelayCommand]
    private void Skip() => Main.Operation.AnswerFailure(FailureChoice.Skip);
}

/// <summary>The system refused a new recovery point: use the newest one, or remove nothing.</summary>
public sealed partial class ReuseQuestionDialog(MainViewModel main, RecoveryPoint point)
    : DialogViewModel(main, "No new recovery point")
{
    public string Text { get; } =
        "Windows creates at most one restore point in 24 hours and has just refused a new one. The newest point is "
        + $"number {point.Reference.Id} from {Ui.LocalTime(point.CreatedAt)} (\"{point.Description}\"). Continuing uses "
        + "it for this uninstall. Restoring it would also undo every change made since then.";

    public override bool CanDismiss => false;

    public override void Cancel()
    {
    }

    [RelayCommand]
    private void Refuse() => Main.Operation.AnswerReuse(false);

    [RelayCommand]
    private void Reuse() => Main.Operation.AnswerReuse(true);
}

/// <summary>One application in the confirmation of an uninstall.</summary>
public sealed record UninstallItem(
    string Name,
    string Method,
    string? Skipped,
    string? AlsoRemoves,
    IReadOnlyList<string> Notes,
    IReadOnlyList<RunningProcessRow> Processes);

public sealed partial class RunningProcessRow(MainViewModel main, RunningProcess process) : ObservableObject
{
    public string Text { get; } = $"{process.Name} is running (process {process.Pid.Text()})";

    [RelayCommand]
    private Task Close() => main.Operation.CloseProcessAsync(process);
}

/// <summary>Shows what the prepared session will do and starts it.</summary>
public sealed partial class UninstallDialog : DialogViewModel
{
    public IReadOnlyList<UninstallItem> Items { get; }
    public Notice Protection { get; }

    /// <summary>Some installer registered a silent mode, so the choice is offered.</summary>
    public bool OffersSilent { get; }

    public bool Allowed { get; }
    public string ActionLabel { get; }

    public bool Silent
    {
        get => Main.Operation.Silent;
        set
        {
            Main.Operation.Silent = value;
            OnPropertyChanged();
        }
    }

    public UninstallDialog(MainViewModel main, Session session)
        : base(main, Heading(session))
    {
        var ready = session.Items.Where(item => item.Status == ItemStatus.Queued).ToList();
        Items = session.Items.ConvertAll(item =>
        {
            var extra = item.Preview.Removes.Where(name => name != item.App.PackageId).ToList();
            return new UninstallItem(
                item.App.Name,
                item.App.Method.Summary(),
                item.Error is null ? null : $"Skipped: {item.Error}",
                extra.Count > 0 && item.App.Method is not UninstallMethod.AppImage ? $"Also removes: {string.Join(", ", extra)}" : null,
                item.Preview.Notes,
                item.Preview.Processes.Select(process => new RunningProcessRow(main, process)).ToList());
        });
        var provider = main.Services.Recovery.Choose(main.Recovery.Statuses);
        Protection = provider is null
            ? new Notice(IconKind.ShieldAlert,
                "No recovery provider is ready, so nothing can be removed. Open Recovery to set one up", Tone.Warning)
            : new Notice(IconKind.ShieldCheck,
                $"{provider.Kind.Label()} creates and verifies a recovery point first. It does not replace a backup of your files",
                Tone.Accent);
        OffersSilent = ready.Exists(item =>
            item.App.Method is UninstallMethod.Msi or UninstallMethod.Registered { QuietCommand: not null });
        Allowed = provider is not null && ready.Count > 0;
        ActionLabel = ready.Count > 1 ? $"Uninstall {ready.Count.Text()} applications" : "Uninstall";
    }

    private static string Heading(Session session)
    {
        var ready = session.Items.Where(item => item.Status == ItemStatus.Queued).ToList();
        return ready.Count switch
        {
            0 => "Nothing can be removed",
            1 => $"Uninstall {ready[0].App.Name}?",
            _ => $"Uninstall {ready.Count.Text()} applications?",
        };
    }

    public override void Cancel()
    {
        Main.Operation.Discard();
        Main.CloseDialog();
    }

    [RelayCommand]
    private void Confirm()
    {
        if (Allowed)
        {
            Main.ConfirmUninstall();
        }
    }
}

/// <summary>The last question before approved leftovers go to quarantine.</summary>
public sealed partial class CleanupDialog : DialogViewModel
{
    private readonly HashSet<uint> _approved;

    public string Text { get; }
    public Notice? Personal { get; }
    public string ActionLabel { get; }
    public bool Allowed => _approved.Count > 0;

    public CleanupDialog(MainViewModel main)
        : base(main, "Remove the selected leftovers?")
    {
        var operation = main.Operation;
        _approved = [.. operation.Approved];
        Text = $"Selected: {Util.Plural(_approved.Count, "item")} ({Util.FormatSize(operation.ApprovedBytes)}). Everything is "
            + "backed up to quarantine, verified and then removed from its place. You can restore it for "
            + $"{main.Settings.Current.RetentionDays.Text()} days.";
        var personal = operation.Leftovers()
            .Where(leftover => _approved.Contains(leftover.Id) && leftover.Risk != Risk.Low)
            .Select(leftover => leftover.Location.ToString())
            .ToList();
        if (personal.Count > 0)
        {
            var more = personal.Count > 6 ? $"\nand {(personal.Count - 6).Text()} more" : string.Empty;
            Personal = new Notice(
                IconKind.TriangleAlert,
                $"These may contain personal or shared data:\n{string.Join('\n', personal.Take(6))}{more}",
                Tone.Warning);
        }
        ActionLabel = $"Remove {Util.Plural(_approved.Count, "item")}";
    }

    [RelayCommand]
    private void Confirm()
    {
        Main.CloseDialog();
        _ = Main.Operation.CleanAsync(_approved);
    }
}
