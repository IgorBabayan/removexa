// Coordinates the recovery providers of the platform. Checking runs as the user, creating runs in the helper.

using Removexa.Core;
using Removexa.Platform;

namespace Removexa.Recovery;

public sealed class RecoveryService(IReadOnlyList<IRecoveryProvider> providers, IElevated elevated) : IRecoveryGate
{
    /// <summary>Less than this is not enough for any provider, and a full system volume is a problem of its own.</summary>
    private const long MinFree = 1_000_000_000;

    private volatile object? _preferred;

    /// <summary><c>null</c> takes the first provider that is ready.</summary>
    public void Prefer(RecoveryKind? kind) => _preferred = kind;

    /// <summary>The provider that the next session will use.</summary>
    public ProviderStatus? Choose(IReadOnlyList<ProviderStatus> statuses)
    {
        var ready = statuses.Where(status => status.Ready);
        // An explicit choice that is not ready is an error, not a reason to take another one silently.
        return _preferred is RecoveryKind kind
            ? ready.FirstOrDefault(status => status.Kind == kind)
            : ready.FirstOrDefault();
    }

    /// <summary>Asks the helper, because most providers show their snapshots to administrators only.</summary>
    public IReadOnlyList<RecoveryPoint> List(RecoveryKind kind)
    {
        try
        {
            return elevated.Call(new Request.ListRecoveryPoints(kind), static _ => { }) is Reply.Points points
                ? points.Values
                : throw new RecoveryException(RecoveryErrorKind.Failed, "The helper sent an unexpected reply");
        }
        catch (FailureException failure)
        {
            throw failure.Failure.ToRecovery();
        }
    }

    public IReadOnlyList<ProviderStatus> Statuses()
    {
        var unavailable = elevated.Unavailable();
        return providers
            .Select(provider => provider.Status())
            .Select(status => status.Ready && unavailable is not null
                ? status with { Ready = false, Detail = unavailable }
                : status)
            .ToList();
    }

    public RecoveryPoint Create(string description)
    {
        var statuses = Statuses();
        if (Choose(statuses) is not { } status)
        {
            throw new RecoveryException(
                RecoveryErrorKind.NotConfigured,
                string.Join(". ", statuses.Select(s => $"{s.Kind.Label()}: {s.Detail}")));
        }
        if (status.FreeSpace is { } free and < MinFree)
        {
            throw new RecoveryException(
                RecoveryErrorKind.NoSpace, $"only {Util.FormatSize(free)} are left on the system volume");
        }
        Reply reply;
        try
        {
            reply = elevated.Call(new Request.CreateRecoveryPoint(status.Kind, description), static _ => { });
        }
        catch (FailureException failure)
        {
            if (failure.Failure.Kind != FailureKind.Throttled)
            {
                Log.Error($"no recovery point from {status.Kind.Label()}: {failure.Message}");
            }
            throw failure.Failure.ToRecovery();
        }
        if (reply is Reply.Point { Value: { } point } && point.Reference.Kind == status.Kind && point.Reference.Id.Length > 0)
        {
            Log.Info($"recovery point {point.Reference.Id} of {status.Kind.Label()} verified");
            return point;
        }
        throw new RecoveryException(RecoveryErrorKind.Unverified, "the helper named no recovery point");
    }
}
