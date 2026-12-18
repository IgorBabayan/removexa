using System.Globalization;
using System.Security.Cryptography;

namespace Removexa.Core;

/// <summary>Shared flag that long operations poll between steps.</summary>
public sealed class CancelToken
{
    private volatile bool _cancelled;

    public void Cancel() => _cancelled = true;

    public bool IsCancelled => _cancelled;
}

public static class Util
{
    public static long UnixNow() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    /// <summary>Sortable identifier that is safe as a file name: <c>&lt;unix seconds&gt;-&lt;random hex&gt;</c>.</summary>
    public static string NewId() =>
        string.Create(CultureInfo.InvariantCulture, $"{UnixNow()}-{RandomNumberGenerator.GetInt32(int.MaxValue):x8}");

    /// <summary>Ids arrive over IPC and end up in paths, so only the shape that <see cref="NewId"/> makes is accepted.</summary>
    public static bool IsValidId(string id)
    {
        if (id.Length is 0 or > 64)
        {
            return false;
        }
        foreach (var c in id)
        {
            if (!(c is >= '0' and <= '9' or >= 'a' and <= 'f' or '-'))
            {
                return false;
            }
        }
        return true;
    }

    private static readonly string[] Units = ["B", "KB", "MB", "GB", "TB"];

    /// <summary><c>1.24 GB</c>, with decimal units like the file managers of both platforms.</summary>
    public static string FormatSize(long bytes)
    {
        double value = bytes;
        var unit = 0;
        while (value >= 999.5 && unit + 1 < Units.Length)
        {
            value /= 1000.0;
            unit++;
        }
        var format = unit == 0 ? "0" : value < 10.0 ? unit >= 3 ? "0.00" : "0.0" : "0";
        return unit == 0
            ? string.Create(CultureInfo.InvariantCulture, $"{bytes} B")
            : value.ToString(format, CultureInfo.InvariantCulture) + " " + Units[unit];
    }

    /// <summary><c>2026-12-17</c> in UTC.</summary>
    public static string FormatDate(long unix) =>
        DateTimeOffset.FromUnixTimeSeconds(unix).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary><c>2026-12-17 19:01</c>, shifted by the given UTC offset.</summary>
    public static string FormatDateTime(long unix, int offsetSeconds) =>
        DateTimeOffset.FromUnixTimeSeconds(unix + offsetSeconds)
            .ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    /// <summary>Unix time of midnight UTC; <c>null</c> when the date does not exist.</summary>
    public static long? UnixFromDate(long year, long month, long day)
    {
        if (year is < 1 or > 9999 || month is < 1 or > 12 || day < 1
            || day > DateTime.DaysInMonth((int)year, (int)month))
        {
            return null;
        }
        return new DateTimeOffset((int)year, (int)month, (int)day, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
    }

    /// <summary><c>3 items</c>, <c>1 item</c>.</summary>
    public static string Plural(int count, string noun) =>
        string.Create(CultureInfo.InvariantCulture, $"{count} {noun}{(count == 1 ? "" : "s")}");

    /// <summary>Invariant text of a number, for messages and command lines.</summary>
    public static string Text(this long value) => value.ToString(CultureInfo.InvariantCulture);

    public static string Text(this int value) => value.ToString(CultureInfo.InvariantCulture);

    public static string Text(this uint value) => value.ToString(CultureInfo.InvariantCulture);
}
