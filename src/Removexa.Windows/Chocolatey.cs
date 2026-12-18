// Chocolatey packages, from the `.nuspec` files that it keeps for every installed package.

using Removexa.Core;

namespace Removexa.Windows;

public static class Chocolatey
{
    public static string? Root()
    {
        var root = Environment.GetEnvironmentVariable("ChocolateyInstall")
            ?? (Environment.GetEnvironmentVariable("ProgramData") is { } data ? Path.Combine(data, "chocolatey") : null);
        return root is not null && Directory.Exists(Path.Combine(root, "lib")) ? root : null;
    }

    public static List<Application> List(string root)
    {
        var apps = new List<Application>();
        IEnumerable<string> packages;
        try
        {
            packages = Directory.EnumerateDirectories(Path.Combine(root, "lib")).ToList();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return apps;
        }
        foreach (var directory in packages)
        {
            var id = Path.GetFileName(directory);
            try
            {
                if (Parse(id, File.ReadAllText(Path.Combine(directory, $"{id}.nuspec"))) is { } app)
                {
                    apps.Add(AttachRegistration(root, app));
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
            }
        }
        return apps;
    }

    /// <summary>The text of the first element with this name. Enough for the flat, machine-written metadata block.</summary>
    internal static string? Element(string xml, string name)
    {
        var start = xml.IndexOf($"<{name}>", StringComparison.Ordinal);
        if (start < 0)
        {
            return null;
        }
        start += name.Length + 2;
        var end = xml.IndexOf($"</{name}>", start, StringComparison.Ordinal);
        if (end < 0)
        {
            return null;
        }
        var text = xml[start..end].Trim()
            .Replace("&lt;", "<", StringComparison.Ordinal)
            .Replace("&gt;", ">", StringComparison.Ordinal)
            .Replace("&quot;", "\"", StringComparison.Ordinal)
            .Replace("&apos;", "'", StringComparison.Ordinal)
            .Replace("&amp;", "&", StringComparison.Ordinal);
        return text.Length > 0 ? text : null;
    }

    /// <summary>Package ids that are safe as an argument and as a directory name.</summary>
    internal static bool IsValidId(string id) =>
        id.Length > 0 && id[0] != '-' && id.All(c => char.IsAsciiLetterOrDigit(c) || "._-".Contains(c));

    internal static Application? Parse(string id, string nuspec)
    {
        if (!IsValidId(id))
        {
            return null;
        }
        var title = Element(nuspec, "title") is { } text && text.EndsWith("(Install)", StringComparison.Ordinal)
            ? text[..^"(Install)".Length].Trim()
            : Element(nuspec, "title");
        var app = new Application(PackageSource.Chocolatey, Scope.System, id, title ?? id)
        {
            Version = Element(nuspec, "version"),
            Publisher = Element(nuspec, "authors"),
            Description = Element(nuspec, "summary"),
            Method = new UninstallMethod.Chocolatey(id),
        };
        // A package that only depends on its ".install" variant, and shared helpers.
        var isVirtual = nuspec.Contains($"\"{id}.install\"", StringComparison.Ordinal)
            || nuspec.Contains($"\"{id}.portable\"", StringComparison.Ordinal);
        if (isVirtual || id.EndsWith(".extension", StringComparison.Ordinal))
        {
            app.Kind = AppKind.Component;
        }
        if (id == "chocolatey")
        {
            app.Kind = AppKind.Component;
            app.Protected = "Every other Chocolatey package needs it";
        }
        return app;
    }

    /// <summary>Chocolatey records which uninstall keys a package created. This is what connects both lists.</summary>
    private static Application AttachRegistration(string root, Application app)
    {
        if (app.Version is not { } version)
        {
            return app;
        }
        string xml;
        try
        {
            xml = File.ReadAllText(Path.Combine(root, ".chocolatey", $"{app.PackageId}.{version}", ".registry"));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return app;
        }
        if (RegistrationKey(xml) is { } key)
        {
            app.RegistryKey = key;
        }
        return app;
    }

    internal static string? RegistrationKey(string xml)
    {
        var parts = xml.Split("KeyPath");
        if (parts.Length < 2)
        {
            return null;
        }
        var rest = parts[1];
        string? value = null;
        var data = rest.IndexOf("<![CDATA[", StringComparison.Ordinal);
        if (data >= 0)
        {
            var end = rest.IndexOf("]]>", data, StringComparison.Ordinal);
            value = end >= 0 ? rest[(data + 9)..end] : rest[(data + 9)..];
        }
        else if (rest.Split('"') is { Length: > 1 } quoted)
        {
            value = quoted[1];
        }
        var path = value?.Trim()
            .Replace("HKEY_LOCAL_MACHINE", "HKLM", StringComparison.Ordinal)
            .Replace("HKEY_CURRENT_USER", "HKCU", StringComparison.Ordinal);
        return path?.Contains(@"\Uninstall\", StringComparison.Ordinal) == true ? path : null;
    }
}
