// The unified application model.

using System.Text.Json;
using System.Text.Json.Serialization;

namespace Removexa.Core;

/// <summary>Stable identifier of one installation: <c>&lt;source&gt;:&lt;scope&gt;:&lt;package id&gt;</c>.</summary>
[JsonConverter(typeof(AppIdConverter))]
public readonly record struct AppId(string Value) : IComparable<AppId>
{
    public static AppId Create(PackageSource source, Scope scope, string packageId) =>
        new($"{source.Key()}:{(scope == Scope.User ? "user" : "system")}:{packageId}");

    public int CompareTo(AppId other) => string.CompareOrdinal(Value, other.Value);

    public override string ToString() => Value;
}

public sealed class AppIdConverter : JsonConverter<AppId>
{
    public override AppId Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
        new(reader.GetString() ?? throw new JsonException("an application id is a string"));

    public override void Write(Utf8JsonWriter writer, AppId value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.Value);
}

/// <summary>Where an application was installed from.</summary>
public enum PackageSource
{
    Win32,
    Msi,
    Msix,
    Winget,
    Chocolatey,
    Scoop,
    Pacman,
    Apt,
    Dnf,
    Zypper,
    Flatpak,
    Snap,
    AppImage,
    Manual,
}

public enum Scope
{
    User,
    System,
}

/// <summary>Components are hidden unless the advanced view is on.</summary>
public enum AppKind
{
    Application,

    /// <summary>Libraries, runtimes, dependencies, updates and operating system packages.</summary>
    Component,
}

/// <summary>How far the metadata of a record can be trusted.</summary>
public enum Reliability
{
    /// <summary>Read from the package database that owns the installation.</summary>
    Authoritative,

    /// <summary>Written by the installer itself (Windows uninstall keys); can be incomplete or outdated.</summary>
    Declared,

    /// <summary>Taken from desktop integration files only.</summary>
    Inferred,
}

public static class ModelLabels
{
    /// <summary>Used in identifiers; must never change.</summary>
    public static string Key(this PackageSource source) => source switch
    {
        PackageSource.Win32 => "win32",
        PackageSource.Msi => "msi",
        PackageSource.Msix => "msix",
        PackageSource.Winget => "winget",
        PackageSource.Chocolatey => "choco",
        PackageSource.Scoop => "scoop",
        PackageSource.Pacman => "pacman",
        PackageSource.Apt => "dpkg",
        PackageSource.Dnf or PackageSource.Zypper => "rpm",
        PackageSource.Flatpak => "flatpak",
        PackageSource.Snap => "snap",
        PackageSource.AppImage => "appimage",
        _ => "manual",
    };

    public static string Label(this PackageSource source) => source switch
    {
        PackageSource.Win32 => "Win32",
        PackageSource.Msi => "MSI",
        PackageSource.Msix => "MSIX",
        PackageSource.Winget => "Winget",
        PackageSource.Chocolatey => "Chocolatey",
        PackageSource.Scoop => "Scoop",
        PackageSource.Pacman => "Pacman",
        PackageSource.Apt => "APT",
        PackageSource.Dnf => "DNF",
        PackageSource.Zypper => "Zypper",
        PackageSource.Flatpak => "Flatpak",
        PackageSource.Snap => "Snap",
        PackageSource.AppImage => "AppImage",
        _ => "Manual",
    };

    public static string Label(this Scope scope) => scope == Scope.User ? "Current user" : "All users";

    public static string Label(this Reliability reliability) => reliability switch
    {
        Reliability.Authoritative => "Package database",
        Reliability.Declared => "Declared by the installer",
        _ => "Desktop integration only",
    };
}

/// <summary>The official removal mechanism of an installation. Nothing else is ever used to remove it.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(Registered), "registered")]
[JsonDerivedType(typeof(Msi), "msi")]
[JsonDerivedType(typeof(Msix), "msix")]
[JsonDerivedType(typeof(Winget), "winget")]
[JsonDerivedType(typeof(Chocolatey), "chocolatey")]
[JsonDerivedType(typeof(Scoop), "scoop")]
[JsonDerivedType(typeof(Pacman), "pacman")]
[JsonDerivedType(typeof(Apt), "apt")]
[JsonDerivedType(typeof(Dnf), "dnf")]
[JsonDerivedType(typeof(Zypper), "zypper")]
[JsonDerivedType(typeof(Flatpak), "flatpak")]
[JsonDerivedType(typeof(Snap), "snap")]
[JsonDerivedType(typeof(AppImage), "appimage")]
[JsonDerivedType(typeof(Unsupported), "unsupported")]
public abstract record UninstallMethod
{
    /// <summary>The vendor uninstaller registered in the Windows uninstall key.</summary>
    public sealed record Registered(string Command, string? QuietCommand) : UninstallMethod;

    public sealed record Msi(string ProductCode) : UninstallMethod;

    public sealed record Msix(string FullName) : UninstallMethod;

    public sealed record Winget(string Id) : UninstallMethod;

    public sealed record Chocolatey(string Id) : UninstallMethod;

    public sealed record Scoop(string Name, bool Global) : UninstallMethod;

    public sealed record Pacman(string Package) : UninstallMethod;

    public sealed record Apt(string Package) : UninstallMethod;

    public sealed record Dnf(string Package) : UninstallMethod;

    public sealed record Zypper(string Package) : UninstallMethod;

    public sealed record Flatpak(string App, string Branch, bool System) : UninstallMethod;

    public sealed record Snap(string Name) : UninstallMethod;

    /// <summary>The AppImage file itself, plus the desktop entry that integrates it.</summary>
    public sealed record AppImage(string Path, string? DesktopEntry) : UninstallMethod;

    public sealed record Unsupported(string Reason) : UninstallMethod;

    [JsonIgnore]
    public bool IsSupported => this is not Unsupported;

    /// <summary>One line for the details panel.</summary>
    public string Summary() => this switch
    {
        Registered { QuietCommand: not null } => "Vendor uninstaller (silent mode available)",
        Registered => "Vendor uninstaller",
        Msi => "Windows Installer",
        Msix => "Windows package manager API",
        Winget => "winget uninstall",
        Chocolatey => "choco uninstall",
        Scoop => "scoop uninstall",
        Pacman => "pacman -R",
        Apt => "apt-get remove",
        Dnf => "dnf remove",
        Zypper => "zypper remove",
        Flatpak => "flatpak uninstall",
        Snap => "snap remove",
        AppImage => "Move the AppImage to quarantine",
        Unsupported unsupported => unsupported.Reason,
        _ => string.Empty,
    };
}

/// <summary>One installed application. Unknown metadata stays <c>null</c>; it is never estimated.</summary>
public sealed class Application
{
    public AppId Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Version { get; set; }
    public string? Publisher { get; set; }
    public string? Description { get; set; }

    /// <summary>An image file, or on Windows <c>&lt;file&gt;,&lt;index&gt;</c> of an icon resource.</summary>
    public string? Icon { get; set; }

    public long? Size { get; set; }

    /// <summary>Unix time in seconds.</summary>
    public long? InstalledAt { get; set; }

    public string? InstallPath { get; set; }
    public PackageSource Source { get; set; }
    public string PackageId { get; set; } = string.Empty;
    public Scope Scope { get; set; }

    public UninstallMethod Method { get; set; } =
        new UninstallMethod.Unsupported("No trusted removal method is known");

    public bool NeedsElevation { get; set; }
    public AppKind Kind { get; set; }

    /// <summary>Why the application must not be removed, when it must not.</summary>
    public string? Protected { get; set; }

    public List<string> DesktopEntries { get; set; } = [];

    /// <summary>File names of the programs it starts, without a path.</summary>
    public List<string> Executables { get; set; } = [];

    /// <summary>Windows uninstall key, as <c>HKLM\...</c> or <c>HKCU\...</c>.</summary>
    public string? RegistryKey { get; set; }

    /// <summary>Other package managers that list the same installation.</summary>
    public List<PackageSource> AlsoFrom { get; set; } = [];

    public Reliability Reliability { get; set; }

    public Application()
    {
    }

    public Application(PackageSource source, Scope scope, string packageId, string name)
    {
        Id = AppId.Create(source, scope, packageId);
        Name = name;
        Source = source;
        PackageId = packageId;
        Scope = scope;
        NeedsElevation = scope == Scope.System;
    }

    /// <summary>The reason shown to the user, or <c>null</c> when it can be removed.</summary>
    public string? RemovalBlocker() =>
        Protected ?? (Method as UninstallMethod.Unsupported)?.Reason;

    [JsonIgnore]
    public bool IsRemovable => Protected is null && Method.IsSupported;

    public Application Clone()
    {
        var copy = (Application)MemberwiseClone();
        copy.DesktopEntries = [.. DesktopEntries];
        copy.Executables = [.. Executables];
        copy.AlsoFrom = [.. AlsoFrom];
        return copy;
    }
}
