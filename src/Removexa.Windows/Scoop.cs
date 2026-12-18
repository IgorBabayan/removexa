// Scoop applications, from the manifests in its directory layout.

using System.Text.Json;
using Removexa.Core;

namespace Removexa.Windows;

public static class Scoop
{
    public static string UserRoot(string home) =>
        Environment.GetEnvironmentVariable("SCOOP") ?? Path.Combine(home, "scoop");

    public static string GlobalRoot(string programData) =>
        Environment.GetEnvironmentVariable("SCOOP_GLOBAL") ?? Path.Combine(programData, "scoop");

    public static List<Application> List(string root, bool global)
    {
        var apps = new List<Application>();
        IEnumerable<string> directories;
        try
        {
            directories = Directory.EnumerateDirectories(Path.Combine(root, "apps")).ToList();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return apps;
        }
        foreach (var directory in directories)
        {
            var name = Path.GetFileName(directory);
            var current = Path.Combine(directory, "current");
            // Scoop itself has no manifest; a broken installation has none either and cannot be removed safely.
            JsonDocument manifest;
            try
            {
                manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(current, "manifest.json")));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
            {
                continue;
            }
            using (manifest)
            {
                if (!Chocolatey.IsValidId(name) || manifest.RootElement.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }
                var json = manifest.RootElement;
                var app = new Application(PackageSource.Scoop, global ? Scope.System : Scope.User, name, name)
                {
                    Version = Text(json, "version"),
                    Description = Text(json, "description"),
                    Executables = json.TryGetProperty("bin", out var bin) ? Programs(bin) : [],
                    InstallPath = directory,
                    Method = global
                        ? new UninstallMethod.Unsupported(
                            $"It was installed globally. Run in an administrator terminal: scoop uninstall --global {name}")
                        : new UninstallMethod.Scoop(name, global),
                };
                // Scoop writes this file once, at the end of the installation.
                var installed = new FileInfo(Path.Combine(current, "install.json"));
                if (installed.Exists)
                {
                    app.InstalledAt = new DateTimeOffset(installed.LastWriteTimeUtc).ToUnixTimeSeconds();
                }
                app.Icon = app.Executables.Select(program => Path.Combine(current, $"{program}.exe")).FirstOrDefault(File.Exists);
                if (json.TryGetProperty("shortcuts", out var shortcuts)
                    && shortcuts.ValueKind == JsonValueKind.Array
                    && shortcuts.GetArrayLength() > 0
                    && shortcuts[0] is { ValueKind: JsonValueKind.Array } first
                    && first.GetArrayLength() > 1
                    && first[1].ValueKind == JsonValueKind.String
                    && first[1].GetString() is { } shortcut)
                {
                    app.Name = shortcut[(shortcut.LastIndexOfAny(['\\', '/']) + 1)..];
                }
                apps.Add(app);
            }
        }
        return apps;
    }

    private static string? Text(JsonElement json, string name) =>
        json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary><c>bin</c> is a string, a list of strings, or a list of <c>[file, alias]</c>.</summary>
    internal static List<string> Programs(JsonElement bin)
    {
        static string? Stem(JsonElement value)
        {
            if (value.ValueKind != JsonValueKind.String || value.GetString() is not { } path)
            {
                return null;
            }
            var name = path[(path.LastIndexOfAny(['\\', '/']) + 1)..];
            var dot = name.LastIndexOf('.');
            return dot > 0 ? name[..dot] : name.Length > 0 ? name : null;
        }

        if (bin.ValueKind != JsonValueKind.Array)
        {
            return Stem(bin) is { } single ? [single] : [];
        }
        var programs = new List<string>();
        foreach (var item in bin.EnumerateArray())
        {
            var stem = Stem(item)
                ?? (item.ValueKind == JsonValueKind.Array && item.GetArrayLength() > 0 ? Stem(item[0]) : null);
            if (stem is not null)
            {
                programs.Add(stem);
            }
        }
        return programs;
    }
}
