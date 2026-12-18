// Draws the icons of the interface. They are outlines from Lucide (assets/icons), kept as vector shapes so they
// stay sharp on every display and take the color of the text around them.

using System.Globalization;
using System.Text;
using System.Xml;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using Removexa.App.ViewModels;

namespace Removexa.App.Controls;

public static class IconShapes
{
    private static readonly Dictionary<IconKind, Geometry?> Known = [];

    /// <summary><c>Trash2</c> is <c>trash-2</c>.</summary>
    public static string FileName(IconKind kind)
    {
        var name = new StringBuilder();
        foreach (var c in kind.ToString())
        {
            if (name.Length > 0 && (char.IsUpper(c) || char.IsDigit(c)))
            {
                name.Append('-');
            }
            name.Append(char.ToLowerInvariant(c));
        }
        return name.ToString();
    }

    public static Geometry? Get(IconKind kind)
    {
        if (kind == IconKind.None)
        {
            return null;
        }
        if (!Known.TryGetValue(kind, out var geometry))
        {
            try
            {
                using var file = AssetLoader.Open(new Uri($"avares://removexa/Assets/icons/{FileName(kind)}.svg"));
                geometry = Parse(file);
            }
            catch (Exception error) when (error is FileNotFoundException or XmlException or FormatException)
            {
                Core.Log.Warn($"the icon {kind} could not be read: {error.Message}");
                geometry = null;
            }
            Known[kind] = geometry;
        }
        return geometry;
    }

    /// <summary>Reads the shapes that the icons use: path, circle, rect, line and polyline, in a 24 by 24 box.</summary>
    public static Geometry Parse(Stream svg)
    {
        var group = new GeometryGroup { FillRule = FillRule.NonZero };
        using var reader = XmlReader.Create(svg, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        double Number(string name) =>
            reader.GetAttribute(name) is { } text ? double.Parse(text, CultureInfo.InvariantCulture) : 0;
        while (reader.Read())
        {
            if (reader.NodeType != XmlNodeType.Element)
            {
                continue;
            }
            switch (reader.LocalName)
            {
                case "path" when reader.GetAttribute("d") is { } data:
                    group.Children.Add(StreamGeometry.Parse(data));
                    break;
                case "circle":
                    group.Children.Add(new EllipseGeometry
                    {
                        Center = new Point(Number("cx"), Number("cy")),
                        RadiusX = Number("r"),
                        RadiusY = Number("r"),
                    });
                    break;
                case "rect":
                    var radius = reader.GetAttribute("rx") is null ? Number("ry") : Number("rx");
                    group.Children.Add(new RectangleGeometry(
                        new Rect(Number("x"), Number("y"), Number("width"), Number("height")), radius, radius));
                    break;
                case "line":
                    group.Children.Add(new LineGeometry(new Point(Number("x1"), Number("y1")), new Point(Number("x2"), Number("y2"))));
                    break;
                case "polyline" when reader.GetAttribute("points") is { } points:
                    var numbers = points.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries)
                        .Select(text => double.Parse(text, CultureInfo.InvariantCulture)).ToArray();
                    var corners = new List<Point>();
                    for (var i = 0; i + 1 < numbers.Length; i += 2)
                    {
                        corners.Add(new Point(numbers[i], numbers[i + 1]));
                    }
                    group.Children.Add(new PolylineGeometry(corners, isFilled: false));
                    break;
            }
        }
        return group;
    }
}

public sealed class IconView : Control
{
    public static readonly StyledProperty<IconKind> KindProperty = AvaloniaProperty.Register<IconView, IconKind>(nameof(Kind));

    public static readonly StyledProperty<IBrush?> ForegroundProperty = TextElement.ForegroundProperty.AddOwner<IconView>();

    /// <summary>Turns the icon while something is in progress.</summary>
    public static readonly StyledProperty<bool> SpinProperty = AvaloniaProperty.Register<IconView, bool>(nameof(Spin));

    /// <summary>Follows the setting. Without animations a spinner stands still.</summary>
    public static bool Animations { get; set; } = true;

    private DispatcherTimer? _timer;
    private double _angle;

    static IconView()
    {
        AffectsRender<IconView>(KindProperty, ForegroundProperty);
        WidthProperty.OverrideDefaultValue<IconView>(16);
        HeightProperty.OverrideDefaultValue<IconView>(16);
    }

    public IconKind Kind
    {
        get => GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    public IBrush? Foreground
    {
        get => GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    public bool Spin
    {
        get => GetValue(SpinProperty);
        set => SetValue(SpinProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SpinProperty || change.Property == IsVisibleProperty)
        {
            UpdateTimer();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        UpdateTimer();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _timer?.Stop();
        _timer = null;
    }

    /// <summary>The timer only exists while a visible icon turns, so an idle window draws nothing.</summary>
    private void UpdateTimer()
    {
        var wanted = Spin && Animations && IsEffectivelyVisible && TopLevel.GetTopLevel(this) is not null;
        if (wanted && _timer is null)
        {
            _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(50), DispatcherPriority.Render, (_, _) =>
            {
                _angle = (_angle + 18) % 360;
                InvalidateVisual();
            });
            _timer.Start();
        }
        else if (!wanted && _timer is not null)
        {
            _timer.Stop();
            _timer = null;
            _angle = 0;
            InvalidateVisual();
        }
    }

    public override void Render(DrawingContext context)
    {
        if (IconShapes.Get(Kind) is not { } geometry || Foreground is not { } brush)
        {
            return;
        }
        var size = Math.Min(Bounds.Width, Bounds.Height);
        var scale = size / 24;
        var transform = Matrix.CreateTranslation(-12, -12)
            * Matrix.CreateRotation(Math.PI * _angle / 180)
            * Matrix.CreateScale(scale, scale)
            * Matrix.CreateTranslation(Bounds.Width / 2, Bounds.Height / 2);
        using (context.PushTransform(transform))
        {
            // Lucide draws with a width of 2 in its box; thin lines would vanish at 14 pixels.
            context.DrawGeometry(null, new Pen(brush, 2, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), geometry);
        }
    }
}
