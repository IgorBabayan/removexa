using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;
using Avalonia.Styling;
using Removexa.App.ViewModels;

namespace Removexa.App.Theme;

/// <summary>
/// One brush per color for the whole run. A new theme changes the colors of these brushes, so everything that is
/// drawn with them follows without being built again.
/// </summary>
public static class ThemeBrushes
{
    private static readonly Dictionary<string, SolidColorBrush> Brushes = [];

    public static Palette Palette { get; private set; } = Palette.Create(new Storage.Settings(), systemIsDark: true);

    public static SolidColorBrush Get(string name)
    {
        if (!Brushes.TryGetValue(name, out var brush))
        {
            brush = new SolidColorBrush(Colors.Transparent);
            Brushes[name] = brush;
        }
        return brush;
    }

    public static void Apply(Palette palette, Avalonia.Application app)
    {
        Palette = palette;
        foreach (var (name, color) in palette.Named())
        {
            Get(name).Color = color;
            app.Resources[name] = Get(name);
        }
        app.Resources["RowHeight"] = palette.RowHeight;
        // The controls of the Fluent theme follow the same accent and brightness.
        app.Resources["SystemAccentColor"] = palette.Accent;
        app.Resources["SystemAccentColorDark1"] = palette.Accent;
        app.Resources["SystemAccentColorLight1"] = palette.Accent;
        app.RequestedThemeVariant = palette.Dark ? ThemeVariant.Dark : ThemeVariant.Light;
    }

    public static SolidColorBrush Of(Tone tone) => Get(tone switch
    {
        Tone.Muted => "Muted",
        Tone.Accent => "Accent",
        Tone.Warning => "Warning",
        Tone.Danger => "Danger",
        _ => "Text",
    });
}

/// <summary>The brush of a <see cref="Tone"/>.</summary>
public sealed class ToneBrush : IValueConverter
{
    public static ToneBrush Instance { get; } = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        ThemeBrushes.Of(value is Tone tone ? tone : Tone.Text);

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>A fixed color as a brush, for the letters that stand in for missing icons.</summary>
public sealed class ColorBrush : IValueConverter
{
    public static ColorBrush Instance { get; } = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is Color color ? new ImmutableSolidColorBrushHolder(color).Brush : null;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    /// <summary>The eight colors are shared by every row.</summary>
    private readonly struct ImmutableSolidColorBrushHolder(Color color)
    {
        private static readonly Dictionary<Color, IBrush> Known = [];

        public IBrush Brush
        {
            get
            {
                if (!Known.TryGetValue(color, out var brush))
                {
                    brush = new Avalonia.Media.Immutable.ImmutableSolidColorBrush(color);
                    Known[color] = brush;
                }
                return brush;
            }
        }
    }
}

/// <summary>True for a checked box, false for an empty or partly checked one.</summary>
public sealed class IsTrue : IValueConverter
{
    public static IsTrue Instance { get; } = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is true;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>True for a checked or partly checked box.</summary>
public sealed class NotFalse : IValueConverter
{
    public static NotFalse Instance { get; } = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not false;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>The color of a step of the progress line.</summary>
public sealed class StepBrush : IValueConverter
{
    public static StepBrush Instance { get; } = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => ThemeBrushes.Get(value switch
    {
        StepState.Failed => "Danger",
        StepState.Done or StepState.Active => "Accent",
        _ => "Muted",
    });

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
