using Avalonia.Media;
using Removexa.Storage;

namespace Removexa.App.Theme;

/// <summary>The colors of one theme. Views take them from the application resources under the same names.</summary>
public sealed record Palette
{
    public bool Dark { get; init; }
    public Color Background { get; init; }
    public Color Sidebar { get; init; }
    public Color Surface { get; init; }
    public Color Hover { get; init; }
    public Color Border { get; init; }
    public Color Text { get; init; }
    public Color Muted { get; init; }
    public Color Accent { get; init; }
    public Color AccentBackground { get; init; }
    public Color SelectedRow { get; init; }

    /// <summary>Text and icons of errors and destructive operations, never anything else.</summary>
    public Color Danger { get; init; }

    public Color DangerButton { get; init; }
    public Color DangerButtonHover { get; init; }
    public Color Warning { get; init; }
    public Color OnFill { get; init; }
    public double RowHeight { get; init; }

    /// <param name="systemIsDark">What the desktop asks for; only used with <see cref="ThemeChoice.System"/>.</param>
    public static Palette Create(Settings settings, bool systemIsDark)
    {
        var dark = settings.Theme switch
        {
            ThemeChoice.Dark => true,
            ThemeChoice.Light => false,
            _ => systemIsDark,
        };
        Color Pick(uint darkValue, uint lightValue) => Color.FromUInt32(0xFF000000 | (dark ? darkValue : lightValue));
        var accent = settings.Accent switch
        {
            Storage.Accent.Blue => Pick(0x6CB0FF, 0x1F64C0),
            Storage.Accent.Violet => Pick(0xB39DFF, 0x6546C7),
            _ => Pick(0x4ED6BC, 0x0B7A69),
        };
        static Color Alpha(Color color, double opacity) => new((byte)Math.Round(opacity * 255), color.R, color.G, color.B);
        return new Palette
        {
            Dark = dark,
            Background = Pick(0x111318, 0xF7F8FA),
            Sidebar = Pick(0x171A21, 0xEEF0F4),
            Surface = Pick(0x1E222B, 0xFFFFFF),
            Hover = Pick(0x252A35, 0xE6E9EF),
            Border = Pick(0x2D333D, 0xD8DCE4),
            Text = Pick(0xE7EAF0, 0x1B1F27),
            Muted = Pick(0x929AA9, 0x596273),
            Accent = accent,
            AccentBackground = Alpha(accent, dark ? 0.18 : 0.14),
            SelectedRow = Alpha(accent, dark ? 0.12 : 0.10),
            Danger = Pick(0xEF626A, 0xB92532),
            DangerButton = Pick(0xC93A45, 0xC22F3B),
            DangerButtonHover = Pick(0xD84A55, 0xAA2732),
            Warning = Pick(0xE8B65C, 0x8A5A00),
            OnFill = Colors.White,
            RowHeight = settings.Density == Density.Compact ? 38 : 48,
        };
    }

    /// <summary>Every color with the resource name that the styles use.</summary>
    public IEnumerable<(string Name, Color Color)> Named() =>
    [
        ("Background", Background), ("Sidebar", Sidebar), ("Surface", Surface), ("Hover", Hover), ("Border", Border),
        ("Text", Text), ("Muted", Muted), ("Accent", Accent), ("AccentBackground", AccentBackground),
        ("SelectedRow", SelectedRow), ("Danger", Danger), ("DangerButton", DangerButton),
        ("DangerButtonHover", DangerButtonHover), ("Warning", Warning), ("OnFill", OnFill),
    ];

    /// <summary>The contrast of two opaque colors, as WCAG 2 defines it.</summary>
    public static double Contrast(Color a, Color b)
    {
        static double Luminance(Color color)
        {
            static double Linear(byte channel)
            {
                var value = channel / 255.0;
                return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
            }

            return 0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);
        }

        var (first, second) = (Luminance(a), Luminance(b));
        return (Math.Max(first, second) + 0.05) / (Math.Min(first, second) + 0.05);
    }
}
