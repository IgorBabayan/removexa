using Avalonia.Media;
using Removexa.Core;

namespace Removexa.App.ViewModels;

public enum AppPage
{
    Applications,
    Operation,
    Leftovers,
    History,
    Recovery,
    Quarantine,
    Settings,
}

/// <summary>A color by its meaning. The views turn it into the brush of the current theme.</summary>
public enum Tone
{
    Text,
    Muted,
    Accent,
    Warning,
    Danger,
}

/// <summary>The icons of the interface, by the name of their file in <c>assets/icons</c>.</summary>
public enum IconKind
{
    None,
    LayoutGrid,
    ScanSearch,
    History,
    ShieldCheck,
    Archive,
    Settings,
    Package,
    HardDrive,
    RefreshCw,
    ChevronDown,
    ChevronRight,
    Check,
    Minus,
    X,
    Trash2,
    FolderOpen,
    Search,
    PanelRight,
    CircleCheck,
    TriangleAlert,
    CircleAlert,
    Info,
    LoaderCircle,
    ArrowUp,
    ArrowDown,
    ShieldAlert,
    RotateCcw,
    Download,
    Plus,
    ExternalLink,
    Copy,
}

/// <summary>A message with an icon, in a color that says how serious it is.</summary>
public sealed record Notice(IconKind Icon, string Text, Tone Tone);

/// <summary>One line of the details: a label and its value.</summary>
public sealed record Fact(string Label, string Value);

/// <summary>A short label in a color, such as a status.</summary>
public sealed record Badge(string Text, Tone Tone);

/// <summary>One number of a page with what it counts.</summary>
public sealed record Stat(IconKind Icon, string Value, string Label, Tone Tone = Tone.Text);

public static class Ui
{
    private static readonly uint[] AvatarColors =
        [0x4C5B7A, 0x5865F2, 0x23699E, 0xC56A1E, 0x555C68, 0x1F8F55, 0x7A4E9E, 0xA34A5B];

    /// <summary><c>2026-12-17 19:01</c> in the time zone of this computer.</summary>
    public static string LocalTime(long unix)
    {
        var moment = DateTimeOffset.FromUnixTimeSeconds(unix);
        return Util.FormatDateTime(unix, (int)TimeZoneInfo.Local.GetUtcOffset(moment).TotalSeconds);
    }

    /// <summary><c>2:05</c></summary>
    public static string Elapsed(long seconds) => $"{(seconds / 60).Text()}:{seconds % 60:00}";

    /// <summary>The first letter of a name, for applications without an icon.</summary>
    public static string Letter(string name) =>
        name.FirstOrDefault(char.IsLetterOrDigit) is var c and not '\0' ? char.ToUpperInvariant(c).ToString() : "?";

    /// <summary>A color that depends on the name, so the same application always has the same one.</summary>
    public static Color AvatarColor(string name)
    {
        var hash = 7u;
        foreach (var value in System.Text.Encoding.UTF8.GetBytes(name))
        {
            hash = unchecked(hash * 31 + value);
        }
        return Color.FromUInt32(0xFF000000 | AvatarColors[hash % AvatarColors.Length]);
    }

    public static string SignedSize(long bytes) => bytes < 0 ? $"-{Util.FormatSize(-bytes)}" : Util.FormatSize(bytes);

    public static Tone StatusTone(ItemStatus status) => status switch
    {
        ItemStatus.Failed => Tone.Danger,
        ItemStatus.Skipped or ItemStatus.RebootRequired => Tone.Warning,
        ItemStatus.Uninstalled or ItemStatus.Completed or ItemStatus.AwaitingReview => Tone.Accent,
        _ => Tone.Muted,
    };
}
