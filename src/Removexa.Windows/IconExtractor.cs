// Extracts icons from programs and keeps them as PNG files, so each one is read from its program only once.

using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Removexa.Core;
using Removexa.Platform;
using Removexa.Quarantine;

namespace Removexa.Windows;

public static partial class IconExtractor
{
    private const int Size = 64;

    [LibraryImport("shell32", EntryPoint = "SHDefExtractIconW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int ExtractIcon(string file, int index, uint flags, out nint large, nint small, uint size);

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo
    {
        public int IsIcon;
        public uint HotspotX;
        public uint HotspotY;
        public nint Mask;
        public nint Color;
    }

    [LibraryImport("user32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetIconInfo(nint icon, out IconInfo info);

    [LibraryImport("user32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyIcon(nint icon);

    [LibraryImport("gdi32")]
    private static partial nint CreateCompatibleDC(nint context);

    [LibraryImport("gdi32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteDC(nint context);

    [LibraryImport("gdi32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteObject(nint handle);

    [LibraryImport("gdi32")]
    private static unsafe partial int GetDIBits(nint context, nint bitmap, uint start, uint lines, byte* bits, byte* info, uint usage);

    /// <summary>The image file for an icon. <paramref name="source"/> is an image file, a program, or <c>&lt;file&gt;,&lt;index&gt;</c>.</summary>
    public static string? File(string source, string cache)
    {
        source = WinCommand.Expand(source.Trim().Trim('"'));
        var (file, index) = Split(source);
        if (Paths.Extension(file) is "png" or "svg" or "jpg" or "jpeg")
        {
            return System.IO.File.Exists(file) ? file : null;
        }
        try
        {
            // A new version of the program has a new time, and with it a new cache entry.
            var modified = System.IO.File.GetLastWriteTimeUtc(file);
            if (!System.IO.File.Exists(file))
            {
                return null;
            }
            var key = Tree.Digest(Encoding.UTF8.GetBytes($"{source}|{modified.Ticks.ToString(CultureInfo.InvariantCulture)}"));
            var cached = Path.Combine(cache, $"{key[..24]}.png");
            if (!System.IO.File.Exists(cached))
            {
                if (Extract(file, index) is not { } pixels)
                {
                    return null;
                }
                Directory.CreateDirectory(cache);
                var temporary = Path.Combine(cache, $"{key[..24]}.{Util.NewId()}.tmp");
                System.IO.File.WriteAllBytes(temporary, Png.Encode(pixels, Size, Size));
                System.IO.File.Move(temporary, cached, overwrite: true);
            }
            return cached;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static (string File, int Index) Split(string source)
    {
        var comma = source.LastIndexOf(',');
        return comma >= 0 && int.TryParse(source.AsSpan(comma + 1).Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var index)
            ? (source[..comma].Trim('"'), index)
            : (source, 0);
    }

    /// <summary>The icon as RGBA pixels of <see cref="Size"/> squared.</summary>
    private static byte[]? Extract(string path, int index)
    {
        if (ExtractIcon(path, index, 0, out var icon, 0, Size) != 0 || icon == 0)
        {
            return null;
        }
        try
        {
            if (!GetIconInfo(icon, out var info))
            {
                return null;
            }
            var context = CreateCompatibleDC(0);
            try
            {
                return Read(context, info.Color, info.Mask);
            }
            finally
            {
                DeleteDC(context);
                DeleteObject(info.Color);
                DeleteObject(info.Mask);
            }
        }
        finally
        {
            DestroyIcon(icon);
        }
    }

    private static unsafe byte[]? Bits(nint context, nint bitmap)
    {
        // BITMAPINFOHEADER, followed by room for the color masks that the function may write.
        var header = stackalloc byte[40 + 12];
        new Span<byte>(header, 52).Clear();
        *(int*)header = 40;
        *(int*)(header + 4) = Size;
        // Negative: the first row is the top one.
        *(int*)(header + 8) = -Size;
        *(short*)(header + 12) = 1;
        *(short*)(header + 14) = 32;
        var pixels = new byte[Size * Size * 4];
        fixed (byte* bits = pixels)
        {
            return GetDIBits(context, bitmap, 0, Size, bits, header, 0) > 0 ? pixels : null;
        }
    }

    private static byte[]? Read(nint context, nint color, nint mask)
    {
        if (Bits(context, color) is not { } pixels)
        {
            return null;
        }
        // Old icons have no alpha channel and describe transparency with the mask.
        var opaque = true;
        for (var i = 3; i < pixels.Length; i += 4)
        {
            if (pixels[i] != 0)
            {
                opaque = false;
                break;
            }
        }
        if (opaque)
        {
            if (Bits(context, mask) is not { } transparency)
            {
                return null;
            }
            for (var i = 0; i < pixels.Length; i += 4)
            {
                pixels[i + 3] = transparency[i] == 0 ? (byte)255 : (byte)0;
            }
        }
        // Windows stores blue first.
        for (var i = 0; i < pixels.Length; i += 4)
        {
            (pixels[i], pixels[i + 2]) = (pixels[i + 2], pixels[i]);
        }
        return pixels;
    }
}
