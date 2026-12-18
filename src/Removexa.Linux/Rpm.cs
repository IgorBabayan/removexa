// Fedora (DNF) and openSUSE (Zypper). Both keep their state in the RPM database, which only `rpm` can read.

using System.Globalization;
using Removexa.Core;
using Removexa.Platform;

namespace Removexa.Linux;

public static class Rpm
{
    internal const string Format = @"%{NAME}\t%{VERSION}-%{RELEASE}\t%{SIZE}\t%{INSTALLTIME}\t%{VENDOR}\t%{SUMMARY}\n";
    internal const string FileList = @"[%{=NAME}\t%{FILENAMES}\n]";

    public static NativePackages List(
        string root, IRunner runner, bool zypper, DesktopIndex desktop, IconFinder icons, CancelToken cancel)
    {
        string Query(IReadOnlyList<string> arguments)
        {
            var output = runner.Query("rpm", arguments, cancel);
            return output.Success ? output.Stdout : throw PlatformException.Other(output.ErrorLine());
        }

        var packages = Query(["-qa", "--qf", Format]);

        // First the packages that own any desktop entry, then the file lists of only those: two calls in total.
        var owned = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        if (desktop.System.Count > 0)
        {
            // The exit code only says that some file has no owner.
            var output = runner.Query("rpm", ["-qf", "--qf", @"%{NAME}\n", .. desktop.System.Keys], cancel).Stdout;
            var owners = output.Split('\n').Where(Packages.IsValidName).Distinct().Order(StringComparer.Ordinal).ToList();
            if (owners.Count > 0)
            {
                foreach (var line in Query(["-q", "--qf", FileList, .. owners]).Split('\n'))
                {
                    var split = line.IndexOf('\t');
                    if (split > 0 && line.EndsWith(".desktop", StringComparison.Ordinal))
                    {
                        var name = line[..split];
                        if (!owned.TryGetValue(name, out var files))
                        {
                            owned[name] = files = [];
                        }
                        files.Add(Path.Combine(root, line[(split + 1)..].TrimStart('/')));
                    }
                }
            }
        }

        var apps = new List<Application>();
        foreach (var line in packages.Split('\n'))
        {
            if (ParseLine(line, zypper) is not { } app)
            {
                continue;
            }
            var own = owned.GetValueOrDefault(app.PackageId) ?? [];
            var entries = own.Select(desktop.System.GetValueOrDefault).OfType<DesktopEntry>().ToList();
            DesktopDescription.Describe(app, entries, icons);
            app.Kind = entries.Exists(entry => entry.Visible) ? AppKind.Application : AppKind.Component;
            Packages.Protect(app);
            apps.Add(app);
        }
        return new NativePackages(apps, owned.Values.SelectMany(files => files).ToHashSet(StringComparer.Ordinal));
    }

    internal static Application? ParseLine(string line, bool zypper)
    {
        var fields = line.Split('\t');
        string? Field(int index) =>
            index < fields.Length && fields[index] is { Length: > 0 } value && value != "(none)" ? value : null;

        static long? Number(string? value) =>
            long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : null;

        // Public keys are stored as packages too.
        if (Field(0) is not { } name || name == "gpg-pubkey")
        {
            return null;
        }
        return new Application(zypper ? PackageSource.Zypper : PackageSource.Dnf, Scope.System, name, name)
        {
            Version = Field(1),
            Size = Number(Field(2)),
            InstalledAt = Number(Field(3)),
            Publisher = Field(4),
            Description = Field(5),
            Method = zypper ? new UninstallMethod.Zypper(name) : new UninstallMethod.Dnf(name),
        };
    }

    public static List<string> Files(IRunner runner, string package, CancelToken cancel)
    {
        try
        {
            return runner.Query("rpm", ["-ql", package], cancel).Stdout
                .Split('\n')
                .Where(line => line.StartsWith('/'))
                .ToList();
        }
        catch (PlatformException)
        {
            return [];
        }
    }
}
