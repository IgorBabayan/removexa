using System.Text.Json.Serialization;
using Removexa.Core;

namespace Removexa.Storage;

public enum ThemeChoice
{
    System,
    Dark,
    Light,
}

public enum Accent
{
    Teal,
    Blue,
    Violet,
}

public enum Density
{
    Compact,
    Comfortable,
}

/// <summary>
/// Unknown and missing fields are tolerated, so older and newer versions can share one file. The properties have
/// setters on purpose: the serializer then leaves a missing one at its default instead of clearing it.
/// </summary>
public sealed record Settings
{
    public ThemeChoice Theme { get; set; }
    public Accent Accent { get; set; }
    public Density Density { get; set; } = Density.Comfortable;
    public bool Animations { get; set; } = true;

    /// <summary>Parallel work during leftover scans.</summary>
    public int ScanWorkers { get; set; } = Math.Min((Environment.ProcessorCount + 1) / 2, 8);

    /// <summary>Decoded icons kept in memory.</summary>
    public int IconCache { get; set; } = 256;

    /// <summary>Entries visited per leftover before its size is reported as unknown.</summary>
    public long MaxScanEntries { get; set; } = 500_000;

    public bool CacheInventory { get; set; } = true;

    /// <summary><c>null</c> takes the first provider that is ready.</summary>
    public RecoveryKind? Recovery { get; set; }

    public int RetentionDays { get; set; } = 30;

    /// <summary><c>null</c> is the data directory of the application. Used from the next start.</summary>
    public string? QuarantineDir { get; set; }

    public bool ExtendedScan { get; set; }
    public bool DetectPersonal { get; set; } = true;
    public IReadOnlyList<string> ExtraDirs { get; set; } = [];
    public IReadOnlyList<string> ExcludedDirs { get; set; } = [];

    /// <summary>Use the silent mode of vendor uninstallers that registered one.</summary>
    public bool Silent { get; set; }

    /// <summary>Nothing contacts the network unless the user turns it on.</summary>
    public bool CheckUpdates { get; set; }

    public bool VerboseLog { get; set; }

    /// <summary>A file edited by hand must not be able to starve or freeze the application.</summary>
    public Settings Clamped() => this with
    {
        ScanWorkers = Math.Clamp(ScanWorkers, 1, 16),
        IconCache = Math.Clamp(IconCache, 32, 2048),
        MaxScanEntries = Math.Clamp(MaxScanEntries, 10_000, 10_000_000),
        RetentionDays = Math.Clamp(RetentionDays, 1, 365),
        QuarantineDir = QuarantineDir is { } directory && Path.IsPathFullyQualified(directory) ? directory : null,
        ExtraDirs = ExtraDirs ?? [],
        ExcludedDirs = ExcludedDirs ?? [],
    };

    public bool SameAs(Settings other) =>
        this with { ExtraDirs = [], ExcludedDirs = [] } == other with { ExtraDirs = [], ExcludedDirs = [] }
        && ExtraDirs.SequenceEqual(other.ExtraDirs)
        && ExcludedDirs.SequenceEqual(other.ExcludedDirs);
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    UseStringEnumConverter = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    NumberHandling = JsonNumberHandling.Strict)]
[JsonSerializable(typeof(Settings))]
public sealed partial class StorageJson : JsonSerializerContext;
