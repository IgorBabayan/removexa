using System.Buffers.Binary;
using System.Text;

namespace Removexa.Windows;

/// <summary>
/// Reads where a shortcut points, from the documented file format (MS-SHLLINK). Nothing is resolved or searched, so
/// a shortcut to a file that has moved never opens a window.
/// </summary>
public static class ShellLink
{
    private const int HeaderSize = 0x4C;
    private const uint HasLinkTargetIdList = 0x1;
    private const uint HasLinkInfo = 0x2;
    private const uint VolumeIdAndLocalBasePath = 0x1;

    public static string? Target(string file)
    {
        try
        {
            return Target(File.ReadAllBytes(file));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The local path that the shortcut stores; <c>null</c> for anything else (network places, advertised shortcuts).</summary>
    public static string? Target(ReadOnlySpan<byte> data)
    {
        if (data.Length < HeaderSize || BinaryPrimitives.ReadUInt32LittleEndian(data) != HeaderSize)
        {
            return null;
        }
        var flags = BinaryPrimitives.ReadUInt32LittleEndian(data[20..]);
        var position = HeaderSize;
        if ((flags & HasLinkTargetIdList) != 0)
        {
            if (data.Length < position + 2)
            {
                return null;
            }
            position += 2 + BinaryPrimitives.ReadUInt16LittleEndian(data[position..]);
        }
        if ((flags & HasLinkInfo) == 0 || data.Length < position + 28)
        {
            return null;
        }
        var info = data[position..];
        var size = BinaryPrimitives.ReadUInt32LittleEndian(info);
        if (size > info.Length || size < 28)
        {
            return null;
        }
        info = info[..(int)size];
        var headerSize = BinaryPrimitives.ReadUInt32LittleEndian(info[4..]);
        if ((BinaryPrimitives.ReadUInt32LittleEndian(info[8..]) & VolumeIdAndLocalBasePath) == 0)
        {
            return null;
        }
        // Newer shortcuts store the path a second time as UTF-16, which is the one that keeps every character.
        if (headerSize >= 0x24 && info.Length >= 0x24)
        {
            var wide = Wide(info, BinaryPrimitives.ReadUInt32LittleEndian(info[28..]));
            var suffix = Wide(info, BinaryPrimitives.ReadUInt32LittleEndian(info[32..]));
            if (wide is { Length: > 0 })
            {
                return wide + suffix;
            }
        }
        var path = Narrow(info, BinaryPrimitives.ReadUInt32LittleEndian(info[16..]));
        return path is { Length: > 0 } ? path + Narrow(info, BinaryPrimitives.ReadUInt32LittleEndian(info[24..])) : null;
    }

    private static string? Narrow(ReadOnlySpan<byte> info, uint offset)
    {
        if (offset == 0 || offset >= info.Length)
        {
            return null;
        }
        var text = info[(int)offset..];
        var end = text.IndexOf((byte)0);
        return end < 0 ? null : Encoding.Latin1.GetString(text[..end]);
    }

    private static string? Wide(ReadOnlySpan<byte> info, uint offset)
    {
        if (offset == 0 || offset >= info.Length)
        {
            return null;
        }
        var text = info[(int)offset..];
        for (var i = 0; i + 1 < text.Length; i += 2)
        {
            if (text[i] == 0 && text[i + 1] == 0)
            {
                return Encoding.Unicode.GetString(text[..i]);
            }
        }
        return null;
    }
}
