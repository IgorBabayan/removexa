// Traces that stay behind after an uninstall, and the facts about an application that tie them to it.

using System.Text.Json.Serialization;

namespace Removexa.Core;

public enum Hive
{
    CurrentUser,
    LocalMachine,
}

/// <summary>A registry location; <c>Wow64</c> selects the 32-bit view.</summary>
public sealed record RegistryPath(Hive Hive, string Key, bool Wow64) : IComparable<RegistryPath>
{
    public static string Prefix(Hive hive) => hive == Hive.CurrentUser ? "HKCU" : "HKLM";

    public int CompareTo(RegistryPath? other)
    {
        if (other is null)
        {
            return 1;
        }
        var order = Hive.CompareTo(other.Hive);
        if (order == 0)
        {
            order = string.CompareOrdinal(Key, other.Key);
        }
        return order != 0 ? order : Wow64.CompareTo(other.Wow64);
    }

    public override string ToString() => $"{Prefix(Hive)}\\{Key}{(Wow64 ? " (32-bit view)" : "")}";
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(OnDisk), "path")]
[JsonDerivedType(typeof(RegistryKey), "registry_key")]
[JsonDerivedType(typeof(RegistryValue), "registry_value")]
[JsonDerivedType(typeof(Service), "service")]
[JsonDerivedType(typeof(ScheduledTask), "scheduled_task")]
public abstract record Location : IComparable<Location>
{
    /// <summary>A file, a link or a directory.</summary>
    public sealed record OnDisk(string Path) : Location
    {
        public override string ToString() => Path;
    }

    public sealed record RegistryKey(RegistryPath Path) : Location
    {
        public override string ToString() => Path.ToString();
    }

    public sealed record RegistryValue(RegistryPath Path, string Name) : Location
    {
        public override string ToString() => $"{Path} → {Name}";
    }

    public sealed record Service(string Name) : Location
    {
        public override string ToString() => $"Service: {Name}";
    }

    public sealed record ScheduledTask(string Name) : Location
    {
        public override string ToString() => $"Scheduled task: {Name}";
    }

    private int Rank => this switch
    {
        OnDisk => 0,
        RegistryKey => 1,
        RegistryValue => 2,
        Service => 3,
        _ => 4,
    };

    /// <summary>Kinds in the order above, then their content. Gives every list of leftovers a stable order.</summary>
    public int CompareTo(Location? other)
    {
        if (other is null)
        {
            return 1;
        }
        if (Rank != other.Rank)
        {
            return Rank.CompareTo(other.Rank);
        }
        return (this, other) switch
        {
            (OnDisk a, OnDisk b) => PathOrder.Compare(a.Path, b.Path),
            (RegistryKey a, RegistryKey b) => a.Path.CompareTo(b.Path),
            (RegistryValue a, RegistryValue b) => a.Path.CompareTo(b.Path) is var order and not 0
                ? order
                : string.CompareOrdinal(a.Name, b.Name),
            (Service a, Service b) => string.CompareOrdinal(a.Name, b.Name),
            (ScheduledTask a, ScheduledTask b) => string.CompareOrdinal(a.Name, b.Name),
            _ => 0,
        };
    }
}

/// <summary>Orders paths by their parts, so a directory comes right before what is inside it.</summary>
public static class PathOrder
{
    public static int Compare(string a, string b)
    {
        var left = a.AsSpan();
        var right = b.AsSpan();
        var shared = Math.Min(left.Length, right.Length);
        for (var i = 0; i < shared; i++)
        {
            if (left[i] == right[i])
            {
                continue;
            }
            var (x, y) = (IsSeparator(left[i]), IsSeparator(right[i]));
            if (x != y)
            {
                return x ? -1 : 1;
            }
            return left[i].CompareTo(right[i]);
        }
        return left.Length.CompareTo(right.Length);
    }

    private static bool IsSeparator(char c) => c is '/' or '\\';
}

public enum Category
{
    Cache,
    Logs,
    State,
    Settings,
    Data,
    ProgramFiles,
    Shortcut,
    Startup,
    Registry,
    Service,
    ScheduledTask,
}

/// <summary>How strong the evidence is. A priority for the review, never a promise that removal is safe.</summary>
public enum Confidence
{
    Low,
    Medium,
    High,
}

public enum Risk
{
    /// <summary>Re-creatable or application-only files.</summary>
    Low,

    /// <summary>May hold documents, saves, profiles or passwords.</summary>
    PersonalData,

    /// <summary>Other software may use it too.</summary>
    Shared,
}

public static class LeftoverLabels
{
    public static readonly Category[] AllCategories = Enum.GetValues<Category>();

    public static string Label(this Category category) => category switch
    {
        Category.Cache => "Cache",
        Category.Logs => "Logs",
        Category.State => "State",
        Category.Settings => "User settings",
        Category.Data => "Application data",
        Category.ProgramFiles => "Program files",
        Category.Shortcut => "Shortcut",
        Category.Startup => "Startup entry",
        Category.Registry => "Registry",
        Category.Service => "Service",
        _ => "Scheduled task",
    };

    public static string Label(this Confidence confidence) => confidence switch
    {
        Confidence.High => "High confidence",
        Confidence.Medium => "Medium confidence",
        _ => "Low confidence",
    };
}

/// <summary>File identity at scan time; the item is refused when it no longer matches right before removal.</summary>
public readonly record struct Stamp(ulong Device, ulong File, bool IsDir);

public sealed record Leftover
{
    /// <summary>Unique within its session.</summary>
    public uint Id { get; init; }

    public AppId App { get; init; }
    public required Location Location { get; init; }
    public Category Category { get; init; }
    public Confidence Confidence { get; init; }

    /// <summary>Human-readable reasons, strongest first.</summary>
    public IReadOnlyList<string> Evidence { get; init; } = [];

    /// <summary><c>null</c> until it was measured, or when it cannot be.</summary>
    public long? Size { get; init; }

    public Risk Risk { get; init; }

    /// <summary>No other installed application or package claims it.</summary>
    public bool Exclusive { get; init; }

    public bool NeedsElevation { get; init; }

    /// <summary>Why Removexa only reports this item instead of offering to remove it.</summary>
    public string? ReportOnly { get; init; }

    public Stamp? Stamp { get; init; }

    /// <summary>The only items that may be preselected.</summary>
    [JsonIgnore]
    public bool IsRecommended =>
        Confidence == Confidence.High && Exclusive && Risk == Risk.Low && ReportOnly is null;
}

/// <summary>A value of a startup key that started a program of the application.</summary>
public sealed record StartupValue(RegistryPath Path, string Name);

/// <summary>Captured before the uninstall, because the registration is gone afterwards.</summary>
public sealed class Traces
{
    /// <summary>Package ids, desktop file ids and other identifiers that belong to this application alone.</summary>
    public List<string> Identifiers { get; set; } = [];

    /// <summary>Display name and executable names; weaker than identifiers.</summary>
    public List<string> Names { get; set; } = [];

    public string? Publisher { get; set; }

    /// <summary>Directories and configuration files that its package owned exclusively.</summary>
    public List<string> OwnedPaths { get; set; } = [];

    public string? InstallPath { get; set; }
    public List<RegistryPath> RegistryKeys { get; set; } = [];
    public List<StartupValue> StartupValues { get; set; } = [];
    public List<string> Services { get; set; } = [];
    public List<string> ScheduledTasks { get; set; } = [];
    public List<string> Shortcuts { get; set; } = [];

    /// <summary>The part that needs no platform access.</summary>
    public static Traces FromApplication(Application app)
    {
        var identifiers = new List<string> { app.PackageId };
        identifiers.AddRange(app.DesktopEntries.Select(Path.GetFileNameWithoutExtension).OfType<string>());
        var names = new List<string> { app.Name };
        names.AddRange(app.Executables);
        return new Traces
        {
            Identifiers = DistinctIgnoringCase(identifiers),
            Names = DistinctIgnoringCase(names),
            Publisher = app.Publisher,
            InstallPath = app.InstallPath,
            Shortcuts = [.. app.DesktopEntries],
        };
    }

    private static List<string> DistinctIgnoringCase(List<string> list)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return list.Where(item => !string.IsNullOrWhiteSpace(item) && seen.Add(item.ToLowerInvariant())).ToList();
    }
}
