// Which paths may ever be removed. The scanner, the quarantine and the privileged helper all ask here, so a mistake
// in one of them cannot reach a protected location.

namespace Removexa.Platform;

public enum RefusalKind
{
    NotPlain,
    Outside,
    Protected,
}

/// <summary>Why a location may not be removed.</summary>
public sealed record Refusal(RefusalKind Kind, string Path)
{
    public override string ToString() => Kind switch
    {
        RefusalKind.NotPlain => $"{Path} is not a plain absolute path",
        RefusalKind.Outside => $"{Path} is outside the application data locations",
        _ => $"{Path} is a protected location",
    };
}

public static class Policy
{
    /// <summary>System directories whose direct children can belong to one application.</summary>
    private static readonly string[] SystemParents =
    [
        "opt", "etc", "etc/opt", "var/lib", "var/cache", "var/log", "var/opt", "var/snap", "usr/local/share",
    ];

    /// <summary>Children of <see cref="SystemParents"/> that the operating system or a package manager owns.</summary>
    private static readonly HashSet<string> SystemNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "NetworkManager", "X11", "accountsservice", "alsa", "alternatives", "apparmor", "apparmor.d", "applications",
        "apt", "audit", "bash_completion.d", "bluetooth", "btrfs", "ca-certificates", "containerd", "containers",
        "cron.d", "cron.daily", "cups", "dbus", "dbus-1", "debconf", "default", "dkms", "dnf", "docker", "dpkg",
        "environment.d", "flatpak", "fonts", "fstab", "fwupd", "gdm", "gdm3", "group", "grub", "grub.d", "gshadow",
        "hostname", "hosts", "icons", "init.d", "initramfs-tools", "iptables", "iwd", "journal", "kernel",
        "ld.so.cache", "ld.so.conf", "ld.so.conf.d", "libvirt", "lightdm", "locale", "locale.conf", "localtime",
        "logrotate.d", "machine-id", "machines", "man", "misc", "mkinitcpio.conf", "mkinitcpio.d", "modprobe.d",
        "modules-load.d", "nix", "nsswitch.conf", "opt", "os-release", "pacman", "pacman.conf", "pacman.d", "pam",
        "pam.d", "passwd", "pki", "polkit-1", "portables", "private", "profile", "profile.d", "resolv.conf", "rpm",
        "sddm", "security", "selinux", "shadow", "shells", "skel", "snap", "snapd", "snapper", "ssh", "ssl", "subgid",
        "subuid", "sudoers", "sudoers.d", "sysctl.d", "systemd", "timeshift", "tmpfiles.d", "udev", "udisks2", "ufw",
        "upower", "wtmp", "xdg", "zypp", "removexa",
    };

    /// <summary>Children of the home directory that hold personal files or credentials.</summary>
    private static readonly HashSet<string> HomeNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ".aws", ".bash_history", ".bash_profile", ".bashrc", ".cache", ".config", ".docker", ".gitconfig", ".gnupg",
        ".kube", ".local", ".password-store", ".pki", ".profile", ".ssh", ".var", ".zshrc", "appdata", "contacts",
        "desktop", "documents", "downloads", "dropbox", "favorites", "links", "music", "onedrive", "pictures",
        "projects", "public", "saved games", "searches", "snap", "src", "templates", "videos",
    };

    /// <summary>Children of the configuration and data directories that belong to the desktop, not to one application.</summary>
    private static readonly HashSet<string> SharedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "applications", "autostart", "common files", "comms", "connecteddevicesplatform", "d3dscache", "dbus-1",
        "dconf", "environment.d", "flatpak", "fontconfig", "fonts", "gtk-2.0", "gtk-3.0", "gtk-4.0", "gvfs-metadata",
        "icons", "kdeglobals", "keyrings", "kwalletd", "microsoft", "mime", "mimeapps.list", "modifiablewindowsapps",
        "package cache", "packages", "pipewire", "programs", "pulse", "recently-used.xbel",
        "regid.1991-06.com.microsoft", "removexa", "ssh", "systemd", "temp", "themes", "thumbnails", "trash",
        "user-dirs.dirs", "usoprivate", "usoshared", "virtualstore", "windows defender", "windows nt", "windowsapps",
        "windowspowershell", "wireplumber", "xdg-desktop-portal",
    };

    /// <summary>A path that needs no cleaning: absolute, without <c>.</c>, <c>..</c>, doubled separators or control characters.</summary>
    public static bool IsPlain(string path)
    {
        if (path.Length == 0 || path.Any(char.IsControl))
        {
            return false;
        }
        string rest;
        char separator;
        if (OperatingSystem.IsWindows())
        {
            // Only "C:\..." counts. A forward slash would be read as a separator and is not how Windows writes paths.
            if (path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\' || path.Contains('/'))
            {
                return false;
            }
            (rest, separator) = (path[3..], '\\');
        }
        else
        {
            if (path[0] != '/')
            {
                return false;
            }
            (rest, separator) = (path[1..], '/');
        }
        return rest.Length == 0 || rest.Split(separator).All(part => part is not ("" or "." or ".."));
    }

    /// <summary>The first part below <paramref name="parent"/>, when <paramref name="path"/> lies below it.</summary>
    private static string? FirstBelow(string path, string parent) => Paths.Below(path, parent)?[0];

    private static Refusal? CheckName(string path, string name, HashSet<string> list) =>
        list.Contains(name) ? new Refusal(RefusalKind.Protected, path) : null;

    private static bool IsShortcut(string path) => Paths.Extension(path) == "lnk";

    private static bool IsInStartMenu(string path) =>
        Paths.Parts(path).Exists(part => part.Equals("Start Menu", StringComparison.OrdinalIgnoreCase));

    /// <summary>Locations that only an administrator can change. <c>null</c> means that the path may be removed.</summary>
    public static Refusal? CheckSystemPath(string path, Dirs dirs)
    {
        if (!IsPlain(path))
        {
            return new Refusal(RefusalKind.NotPlain, path);
        }
        if (OperatingSystem.IsWindows())
        {
            // Below the Start Menu only shortcuts may go, never whole groups.
            if (Paths.StartsWith(path, dirs.ProgramData) && IsInStartMenu(path))
            {
                return IsShortcut(path) ? null : new Refusal(RefusalKind.Protected, path);
            }
            foreach (var parent in dirs.ProgramFiles.Append(dirs.ProgramData))
            {
                if (FirstBelow(path, parent) is { } name)
                {
                    return CheckName(path, name, SharedNames);
                }
            }
            return new Refusal(RefusalKind.Outside, path);
        }
        // The longest matching parent decides: `/etc/opt/<name>`, not `/etc/<opt>`.
        string? first = null;
        var longest = -1;
        foreach (var relative in SystemParents)
        {
            var parent = Path.Combine(dirs.SystemRoot, relative);
            if (parent.Length > longest && FirstBelow(path, parent) is { } name)
            {
                (first, longest) = (name, parent.Length);
            }
        }
        return first is null ? new Refusal(RefusalKind.Outside, path) : CheckName(path, first, SystemNames);
    }

    /// <summary>Locations that the current user owns. <c>null</c> means that the path may be removed.</summary>
    public static Refusal? CheckUserPath(string path, Dirs dirs)
    {
        if (!IsPlain(path))
        {
            return new Refusal(RefusalKind.NotPlain, path);
        }
        var own = dirs.AppData();
        if (Paths.StartsWith(path, own) || Paths.StartsWith(own, path))
        {
            return new Refusal(RefusalKind.Protected, path);
        }
        // Entries inside these shared directories can belong to one application.
        string[] shared =
        [
            Path.Combine(dirs.Data, "applications"),
            Path.Combine(dirs.Config, "autostart"),
            Path.Combine(dirs.Data, "Programs"),
            Path.Combine(dirs.Home, ".var", "app"),
            Path.Combine(dirs.Home, "snap"),
        ];
        if (shared.Any(parent => Paths.Below(path, parent) is not null))
        {
            return null;
        }
        if (IsShortcut(path)
            && (IsInStartMenu(path) || Paths.Parent(path) == Path.Combine(dirs.Home, "Desktop")))
        {
            return Paths.StartsWith(path, dirs.Home) ? null : new Refusal(RefusalKind.Outside, path);
        }
        foreach (var root in (string[])[dirs.Config, dirs.Data, dirs.Cache, dirs.State])
        {
            if (path == root)
            {
                return new Refusal(RefusalKind.Protected, path);
            }
            if (FirstBelow(path, root) is { } name)
            {
                return CheckName(path, name, SharedNames);
            }
        }
        return FirstBelow(path, dirs.Home) is { } child
            ? CheckName(path, child, HomeNames)
            : new Refusal(RefusalKind.Outside, path);
    }

    private static readonly string[] SingleKeys =
    [
        @"software\microsoft\windows\currentversion\uninstall\",
        @"software\microsoft\windows\currentversion\app paths\",
    ];

    private static readonly string[] Vendors =
    [
        "amd", "ati technologies", "classes", "clients", "intel", "microsoft", "nvidia corporation", "odbc", "openssh",
        "partner", "policies", "realtek", "registeredapplications", "windows", "wow6432node",
    ];

    /// <summary>
    /// Registry keys that applications create for themselves: <c>SOFTWARE\&lt;vendor or app&gt;\...</c>, and their
    /// uninstall entry. <paramref name="key"/> has no hive prefix.
    /// </summary>
    public static Refusal? CheckRegistryKey(string key)
    {
        var refusal = new Refusal(RefusalKind.Protected, key);
        var lower = key.ToLowerInvariant();
        var parts = lower.Split('\\');
        if (lower.Any(char.IsControl) || parts.Any(string.IsNullOrWhiteSpace))
        {
            return refusal;
        }
        foreach (var prefix in SingleKeys)
        {
            if (lower.StartsWith(prefix, StringComparison.Ordinal))
            {
                return lower[prefix.Length..].Contains('\\') ? refusal : null;
            }
        }
        return parts is ["software", var vendor, ..] && !Vendors.Contains(vendor) ? null : refusal;
    }

    /// <summary>Single values may only go from the startup keys.</summary>
    public static Refusal? CheckRegistryValue(string key) =>
        key.ToLowerInvariant() is @"software\microsoft\windows\currentversion\run"
            or @"software\microsoft\windows\currentversion\runonce"
            ? null
            : new Refusal(RefusalKind.Protected, key);
}
