// What the engine needs from the outside world. Platform projects implement these interfaces, tests use mocks.

namespace Removexa.Core;

public enum PlatformErrorKind
{
    Missing,
    Denied,
    Locked,
    PlanChanged,
    Cancelled,
    Unsupported,
    Io,
    Other,
}

public sealed class PlatformException(PlatformErrorKind kind, string detail = "", Exception? inner = null)
    : Exception(Describe(kind, detail, inner), inner)
{
    public PlatformErrorKind Kind { get; } = kind;

    /// <summary>The text without the standard sentence around it.</summary>
    public string Detail { get; } = detail;

    public static PlatformException Io(string context, Exception error) =>
        new(PlatformErrorKind.Io, context, error);

    public static PlatformException Other(string text) => new(PlatformErrorKind.Other, text);

    private static string Describe(PlatformErrorKind kind, string detail, Exception? inner) => kind switch
    {
        PlatformErrorKind.Missing => $"{detail} was not found",
        PlatformErrorKind.Denied => "The administrator request was declined",
        PlatformErrorKind.Locked => $"The package manager is busy: {detail}",
        PlatformErrorKind.PlanChanged =>
            $"The proposed change is different from the one you confirmed: {detail}",
        PlatformErrorKind.Cancelled => "Cancelled",
        PlatformErrorKind.Io => $"{detail}: {inner?.Message}",
        _ => detail,
    };
}

/// <summary>The answer of one package manager or registry during discovery. Exactly one of the two is set.</summary>
public sealed record Discovered(string Source, IReadOnlyList<Application>? Apps, PlatformException? Error);

public sealed record RunningProcess(int Pid, string Name);

/// <summary>Everything the confirmation dialog shows about one application.</summary>
public sealed record Preview
{
    /// <summary>Packages the transaction removes, the application itself included; empty when the tool cannot tell.</summary>
    public IReadOnlyList<string> Removes { get; init; } = [];

    public IReadOnlyList<string> Notes { get; init; } = [];
    public IReadOnlyList<RunningProcess> Processes { get; init; } = [];
    public Traces Traces { get; init; } = new();
}

public sealed record UninstallReport(int? ExitCode = null, bool RebootRequired = false);

public sealed record UninstallRequest
{
    public required Application App { get; init; }
    public required RecoveryRef Recovery { get; init; }

    /// <summary>The removal set the user confirmed; a different one must fail with <see cref="PlatformErrorKind.PlanChanged"/>.</summary>
    public required IReadOnlyList<string> Confirmed { get; init; }

    /// <summary>Only honoured when the installer itself registered a silent command.</summary>
    public bool Silent { get; init; }
}

public readonly record struct ScanProgress(long Visited, int Found);

public sealed record ScanRequest
{
    public required Application App { get; init; }
    public required Traces Traces { get; init; }

    /// <summary>Applications that are still installed; what they use is never exclusive to <see cref="App"/>.</summary>
    public IReadOnlyList<Application> Others { get; init; } = [];

    public required CancelToken Cancel { get; init; }
}

public interface IPlatform
{
    /// <summary>Validates the request, previews the transaction and captures traces. Changes nothing.</summary>
    Preview Analyze(Application app, CancelToken cancel);

    /// <summary>Asks the process to close. It may refuse; it is never killed.</summary>
    void CloseProcess(RunningProcess process);

    UninstallReport Uninstall(UninstallRequest request, Action<string> output);

    /// <summary>Asks the inventory source again; an exit code alone proves nothing.</summary>
    bool IsInstalled(Application app);

    /// <summary>Lists installed applications and reports every source as soon as it is done, from any thread.</summary>
    void Discover(CancelToken cancel, Action<Discovered> report);

    IReadOnlyList<Leftover> Scan(ScanRequest request, Action<ScanProgress> progress);

    /// <summary>Free bytes on the system volume.</summary>
    long? FreeSpace();

    /// <summary>An image file with the icon. May extract and store it, so it belongs on a background thread.</summary>
    string? IconFile(Application app) => app.Icon;
}

public static class PlatformExtensions
{
    /// <summary>The complete live inventory. Sources that fail are logged and left out.</summary>
    public static List<Application> Installed(this IPlatform platform, CancelToken cancel)
    {
        var found = new List<Application>();
        platform.Discover(cancel, discovered =>
        {
            if (discovered.Apps is { } apps)
            {
                lock (found)
                {
                    found.AddRange(apps);
                }
            }
            else
            {
                Log.Warn($"the package source {discovered.Source} could not be read: {discovered.Error?.Message}");
            }
        });
        return Dedupe.Merge(found);
    }
}

/// <summary>
/// One system recovery mechanism. Creating and listing need administrator rights, so they run in the helper; the
/// status is readable for everyone and changes nothing.
/// </summary>
public interface IRecoveryProvider
{
    ProviderStatus Status();

    /// <summary>Creates a point and verifies that it exists.</summary>
    RecoveryPoint Create(string description);

    IReadOnlyList<RecoveryPoint> List();
}

public interface IRecoveryGate
{
    IReadOnlyList<ProviderStatus> Statuses();

    /// <summary>Returns only points whose existence was verified after creation.</summary>
    RecoveryPoint Create(string description);
}

public sealed record CleanupOutcome(uint Leftover, long Size, string? Error)
{
    /// <summary>Backed up, verified and removed. Otherwise the original is still in place.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Succeeded => Error is null;
}

public interface IVault
{
    /// <summary>Backs up, verifies and then removes every item. Each one succeeds or fails on its own.</summary>
    void Quarantine(string session, Application app, IReadOnlyList<Leftover> items, Action<CleanupOutcome> done);
}

public interface ISessionStore
{
    void Save(Session session);
}

public enum FailureChoice
{
    Skip,
    Stop,
}

/// <summary>Receives live updates on the engine's thread and answers its questions by blocking it.</summary>
public interface ISessionObserver
{
    void Changed(Session session);

    void Output(AppId app, string line)
    {
    }

    void Scanned(AppId app, ScanProgress progress)
    {
    }

    FailureChoice Failed(Application app, string error);

    /// <summary>The system refused a new recovery point. <c>true</c> continues with the existing one.</summary>
    bool ReuseRecoveryPoint(RecoveryPoint existing);
}
