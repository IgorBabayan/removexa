// System recovery points. These protect the operating system and are separate from the quarantine.

namespace Removexa.Core;

public enum RecoveryKind
{
    SystemRestore,
    Snapper,
    Timeshift,
    Btrfs,
}

public static class RecoveryLabels
{
    public static string Label(this RecoveryKind kind) => kind switch
    {
        RecoveryKind.SystemRestore => "Windows System Restore",
        RecoveryKind.Snapper => "Snapper",
        RecoveryKind.Timeshift => "Timeshift",
        _ => "Btrfs snapshots",
    };
}

/// <summary>Names a recovery point for the helper, which checks that it exists before every removal.</summary>
public sealed record RecoveryRef(RecoveryKind Kind, string Id);

public sealed record RecoveryPoint
{
    public required RecoveryRef Reference { get; init; }
    public string Description { get; init; } = string.Empty;
    public long CreatedAt { get; init; }

    /// <summary>File systems or subvolumes it contains.</summary>
    public IReadOnlyList<string> Coverage { get; init; } = [];

    /// <summary>The user approved an existing recent point because the system refused to make another one.</summary>
    public bool Reused { get; init; }
}

public sealed record ProviderStatus
{
    public RecoveryKind Kind { get; init; }
    public bool Installed { get; init; }

    /// <summary>Ready to create recovery points right now.</summary>
    public bool Ready { get; init; }

    /// <summary>What was found, or what is missing and how to set it up.</summary>
    public string Detail { get; init; } = string.Empty;

    public IReadOnlyList<string> Coverage { get; init; } = [];
    public bool NeedsElevation { get; init; }
    public long? FreeSpace { get; init; }
    public IReadOnlyList<string> Limitations { get; init; } = [];
    public IReadOnlyList<string> RestoreSteps { get; init; } = [];
}

public enum RecoveryErrorKind
{
    NotConfigured,
    Throttled,
    NoSpace,
    Denied,
    Unverified,
    Failed,
}

public sealed class RecoveryException(RecoveryErrorKind kind, string detail = "", RecoveryPoint? existing = null)
    : Exception(Describe(kind, detail))
{
    public RecoveryErrorKind Kind { get; } = kind;

    /// <summary>The text without the standard sentence around it.</summary>
    public string Detail { get; } = detail;

    /// <summary>For <see cref="RecoveryErrorKind.Throttled"/>: the newest point that exists.</summary>
    public RecoveryPoint? Existing { get; } = existing;

    private static string Describe(RecoveryErrorKind kind, string detail) => kind switch
    {
        RecoveryErrorKind.NotConfigured => $"No recovery provider is ready: {detail}",
        RecoveryErrorKind.Throttled => "The system accepted the request but created no new recovery point",
        RecoveryErrorKind.NoSpace => $"Not enough free space for a recovery point: {detail}",
        RecoveryErrorKind.Denied => "Permission to create a recovery point was not granted",
        RecoveryErrorKind.Unverified => $"The new recovery point could not be verified: {detail}",
        _ => detail,
    };
}
