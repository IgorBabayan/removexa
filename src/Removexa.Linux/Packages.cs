// Linux support. The package databases are the source of truth; desktop entries only add names, icons and the
// decision whether a package is an application at all.

using Removexa.Core;

namespace Removexa.Linux;

public static class Packages
{
    /// <summary>Packages whose removal breaks the running system. Package managers protect some of them, not all.</summary>
    private static readonly HashSet<string> Protected =
    [
        "apt", "base", "base-files", "base-passwd", "bash", "btrfs-progs", "coreutils", "dash", "dbus", "dnf", "dnf5",
        "dpkg", "e2fsprogs", "efibootmgr", "filesystem", "gcc-libs", "glibc", "grub", "gdm", "init", "initramfs-tools",
        "libc6", "lightdm", "linux", "linux-cachyos", "linux-generic", "linux-hardened", "linux-lts", "linux-zen",
        "login", "mkinitcpio", "mount", "networkmanager", "network-manager", "openssl", "pacman", "plasma-desktop",
        "plasma-workspace", "polkit", "removexa", "rpm", "sddm", "shadow", "snapper", "sudo", "systemd", "timeshift",
        "util-linux", "wayland", "xorg-server", "xwayland", "zypper", "gnome-shell", "gnome-session", "mutter", "kwin",
        "cinnamon", "mate-panel", "xfce4-panel",
    ];

    internal static void Protect(Application app)
    {
        var name = app.PackageId.Split(':')[0].ToLowerInvariant();
        if (Protected.Contains(name)
            || name.StartsWith("linux-image", StringComparison.Ordinal)
            || name.StartsWith("kernel", StringComparison.Ordinal))
        {
            app.Protected = "The system or the desktop needs this package";
            app.Kind = AppKind.Component;
        }
    }

    /// <summary>
    /// Package names as every supported package manager allows them. In particular, nothing that starts with a dash
    /// and could be read as an option.
    /// </summary>
    public static bool IsValidName(string name) =>
        name.Length is > 0 and <= 255
        && char.IsAsciiLetterOrDigit(name[0])
        && name.All(c => char.IsAsciiLetterOrDigit(c) || "@._+-:".Contains(c));

    /// <summary>Paths below <paramref name="prefix"/> that end with <c>.desktop</c>, from a newline-separated file list.</summary>
    internal static List<string> DesktopFiles(ReadOnlySpan<byte> list, ReadOnlySpan<byte> prefix, string root)
    {
        var found = new List<string>();
        var position = 0;
        while (position < list.Length)
        {
            var start = list[position..].IndexOf(prefix);
            if (start < 0)
            {
                break;
            }
            start += position;
            var end = list[start..].IndexOf((byte)'\n');
            end = end < 0 ? list.Length : start + end;
            var path = list[start..end];
            if (path.EndsWith(".desktop"u8))
            {
                found.Add(Path.Combine(root, System.Text.Encoding.UTF8.GetString(path).TrimStart('/')));
            }
            position = end + 1;
        }
        return found;
    }
}
