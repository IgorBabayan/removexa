// What this computer runs.

namespace Removexa.Platform;

public enum Family
{
    Windows,
    Arch,
    Debian,
    Fedora,
    Suse,
    OtherLinux,
}

/// <param name="Name"><c>Windows 11</c>, <c>Arch Linux</c>, <c>Fedora Linux 43</c>.</param>
public sealed record Host(Family Family, string Name)
{
    public static Host Detect()
    {
        if (OperatingSystem.IsWindows())
        {
            // Windows 11 still calls itself "Windows 10" in ProductName; the build number is the documented difference.
            return new Host(Family.Windows, Environment.OSVersion.Version.Build >= 22_000 ? "Windows 11" : "Windows 10");
        }
        foreach (var file in (string[])["/etc/os-release", "/usr/lib/os-release"])
        {
            try
            {
                return FromOsRelease(File.ReadAllText(file));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
            }
        }
        return FromOsRelease(string.Empty);
    }

    public static Host FromOsRelease(string text)
    {
        string? Value(string key)
        {
            foreach (var line in text.Split('\n'))
            {
                var split = line.IndexOf('=');
                if (split > 0 && line.AsSpan(0, split).Trim().SequenceEqual(key))
                {
                    return line[(split + 1)..].Trim().Trim('"', '\'');
                }
            }
            return null;
        }

        var ids = $"{Value("ID")} {Value("ID_LIKE")}";
        var list = ids.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        bool Has(params string[] names) => list.Any(names.Contains);
        var family = Has("arch") ? Family.Arch
            : Has("debian", "ubuntu") ? Family.Debian
            : Has("fedora", "rhel") ? Family.Fedora
            : ids.Contains("suse", StringComparison.Ordinal) ? Family.Suse
            : Family.OtherLinux;
        var name = Value("NAME") ?? "Linux";
        return new Host(family, Value("VERSION_ID") is { } version ? $"{name} {version}" : name);
    }
}
