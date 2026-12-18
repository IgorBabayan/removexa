// Keeps a limited number of decoded application icons. They are decoded on a background thread when a row becomes
// visible; the ones that were not shown for the longest time are dropped.

using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Removexa.Core;
using SkiaSharp;
using Svg.Skia;

namespace Removexa.App.Controls;

/// <summary>What is kept and what goes, apart from the decoding.</summary>
public sealed class LruCache<TKey, TValue>(int capacity)
    where TKey : notnull
{
    private readonly Dictionary<TKey, (TValue Value, long Used)> _items = [];
    private long _clock;

    public int Capacity { get; set; } = capacity;

    public int Count => _items.Count;

    public bool TryGet(TKey key, out TValue value)
    {
        if (_items.TryGetValue(key, out var item))
        {
            _items[key] = (item.Value, ++_clock);
            value = item.Value;
            return true;
        }
        value = default!;
        return false;
    }

    /// <summary>Returns what was dropped to make room, oldest first.</summary>
    public List<TValue> Set(TKey key, TValue value)
    {
        _items[key] = (value, ++_clock);
        return Trim();
    }

    public List<TValue> Trim()
    {
        var dropped = new List<TValue>();
        if (_items.Count > Capacity)
        {
            foreach (var (key, item) in _items.OrderBy(pair => pair.Value.Used).Take(_items.Count - Capacity).ToList())
            {
                _items.Remove(key);
                dropped.Add(item.Value);
            }
        }
        return dropped;
    }

    public List<TValue> RemoveWhere(Func<TKey, bool> gone)
    {
        var dropped = new List<TValue>();
        foreach (var key in _items.Keys.Where(gone).ToList())
        {
            dropped.Add(_items[key].Value);
            _items.Remove(key);
        }
        return dropped;
    }
}

public sealed class IconCache(IPlatform platform, int capacity) : IIconSource
{
    /// <summary>Rows show icons at 28 pixels and the details at 44; this is enough for a display scaled twice.</summary>
    private const int Pixels = 96;

    /// <summary><c>null</c> is an application without a usable icon, which is worth remembering too.</summary>
    private readonly LruCache<AppId, Bitmap?> _icons = new(capacity);
    private readonly HashSet<AppId> _loading = [];

    public event Action<AppId>? Loaded;

    public IImage? Get(Application app)
    {
        if (app.Icon is null)
        {
            return null;
        }
        if (_icons.TryGet(app.Id, out var icon))
        {
            return icon;
        }
        if (_loading.Add(app.Id))
        {
            _ = LoadAsync(app);
        }
        return null;
    }

    private async Task LoadAsync(Application app)
    {
        var icon = await Task.Run(() => platform.IconFile(app) is { } file ? Decode(file) : null).ConfigureAwait(true);
        _loading.Remove(app.Id);
        Release(_icons.Set(app.Id, icon));
        if (icon is not null)
        {
            Loaded?.Invoke(app.Id);
        }
    }

    public void SetCapacity(int capacity)
    {
        _icons.Capacity = capacity;
        Release(_icons.Trim());
    }

    public void Retain(IReadOnlySet<AppId> known) => Release(_icons.RemoveWhere(id => !known.Contains(id)));

    /// <summary>A row may still draw the bitmap in this frame, so it is freed a moment later.</summary>
    private static void Release(List<Bitmap?> dropped)
    {
        if (dropped.Exists(bitmap => bitmap is not null))
        {
            Dispatcher.UIThread.Post(
                () => dropped.ForEach(bitmap => bitmap?.Dispose()), DispatcherPriority.ApplicationIdle);
        }
    }

    /// <summary>Reads a PNG, JPEG, ICO, WebP or SVG file at the size that is shown.</summary>
    public static Bitmap? Decode(string file)
    {
        try
        {
            if (file.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".svgz", StringComparison.OrdinalIgnoreCase))
            {
                return DecodeSvg(file);
            }
            using var stream = File.OpenRead(file);
            return Bitmap.DecodeToWidth(stream, Pixels, BitmapInterpolationMode.HighQuality);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException
            or InvalidOperationException or NotSupportedException or System.Xml.XmlException)
        {
            // XPM and broken files: the letter stays.
            return null;
        }
    }

    private static Bitmap? DecodeSvg(string file)
    {
        using var svg = new SKSvg();
        if (svg.Load(file) is not { } picture || picture.CullRect is not { Width: > 0, Height: > 0 } box)
        {
            return null;
        }
        using var surface = SKSurface.Create(new SKImageInfo(Pixels, Pixels, SKColorType.Bgra8888, SKAlphaType.Premul));
        var scale = Pixels / Math.Max(box.Width, box.Height);
        surface.Canvas.Clear(SKColors.Transparent);
        surface.Canvas.Translate((Pixels - box.Width * scale) / 2, (Pixels - box.Height * scale) / 2);
        surface.Canvas.Scale(scale);
        surface.Canvas.Translate(-box.Left, -box.Top);
        surface.Canvas.DrawPicture(picture);
        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        using var stream = data.AsStream();
        return new Bitmap(stream);
    }
}
