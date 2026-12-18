// Previews and runs removals with the package manager that installed the application. The preview runs as the user,
// and the helper repeats it as root right before the removal: only what was confirmed is removed.

using Removexa.Core;
using Removexa.Platform;
using Removexa.Scanner;

namespace Removexa.Linux;

public sealed record RemovalPlan(List<string> Removes, List<string> Notes);

public static class Removal
{
    private const string DnfKeepDependencies = "--setopt=clean_requirements_on_remove=False";

    private static string Package(UninstallMethod method)
    {
        var name = method switch
        {
            UninstallMethod.Pacman pacman => pacman.Package,
            UninstallMethod.Apt apt => apt.Package,
            UninstallMethod.Dnf dnf => dnf.Package,
            UninstallMethod.Zypper zypper => zypper.Package,
            UninstallMethod.Snap snap => snap.Name,
            UninstallMethod.Flatpak flatpak => flatpak.App,
            _ => throw new PlatformException(PlatformErrorKind.Unsupported, $"Not a package: {method.Summary()}"),
        };
        return Packages.IsValidName(name) ? name : throw PlatformException.Other($"Invalid package name: {name}");
    }

    public static RemovalPlan Plan(IRunner runner, UninstallMethod method, CancelToken cancel)
    {
        var name = Package(method);
        var plan = new RemovalPlan([], []);
        switch (method)
        {
            case UninstallMethod.Pacman:
                {
                    var output = runner.Query("pacman", ["-Rp", "--print-format", "%n", name], cancel);
                    if (!output.Success)
                    {
                        throw Blocked(output.Stderr, "breaks dependency", output.ErrorLine());
                    }
                    plan.Removes.AddRange(output.Stdout.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0));
                    plan.Notes.Add("Changed configuration files in /etc are kept as .pacsave");
                    break;
                }
            case UninstallMethod.Apt:
                {
                    var output = runner.Query("apt-get", ["--simulate", "--no-auto-remove", "remove", name], cancel);
                    if (!output.Success)
                    {
                        throw PlatformException.Other(output.ErrorLine());
                    }
                    // "Remv vlc [3.0.20-3build6]"
                    plan.Removes.AddRange(output.Stdout.Split('\n')
                        .Where(line => line.StartsWith("Remv ", StringComparison.Ordinal))
                        .Select(line => line[5..].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault())
                        .OfType<string>());
                    plan.Notes.Add("Configuration files in /etc are kept");
                    break;
                }
            case UninstallMethod.Dnf or UninstallMethod.Zypper:
                {
                    var output = runner.Query("rpm", ["-e", "--test", name], cancel);
                    if (!output.Success)
                    {
                        throw Blocked(output.Stderr, "is needed by", output.ErrorLine());
                    }
                    plan.Removes.Add(name);
                    plan.Notes.Add("Changed configuration files in /etc are kept as .rpmsave");
                    break;
                }
            case UninstallMethod.Snap:
                plan.Removes.Add(name);
                plan.Notes.Add("Snap keeps an automatic snapshot of its data for 31 days by default");
                break;
            case UninstallMethod.Flatpak:
                plan.Removes.Add(name);
                plan.Notes.Add("Its data in ~/.var/app is kept and offered for review afterwards");
                break;
        }
        if (plan.Removes.Count > 1)
        {
            plan.Notes.Insert(0, $"Dependent packages that are removed too: {(plan.Removes.Count - 1).Text()}");
        }
        return plan;
    }

    private static PlatformException Blocked(string stderr, string marker, string fallback)
    {
        var lines = stderr.Split('\n')
            .Select(line => line.Trim())
            .Select(line => line.StartsWith(":: ", StringComparison.Ordinal) ? line[3..] : line)
            .Where(line => line.Contains(marker, StringComparison.Ordinal))
            .ToList();
        if (lines.Count == 0)
        {
            return PlatformException.Other(fallback);
        }
        var more = Math.Max(0, lines.Count - 3);
        var text = $"Other packages need it: {string.Join("; ", lines.Take(lines.Count - more))}";
        return PlatformException.Other(more > 0 ? $"{text}; and {more.Text()} more" : text);
    }

    /// <summary>Removes exactly the confirmed packages. Nothing is purged, and unused dependencies stay.</summary>
    public static int? Execute(
        string root, IRunner runner, UninstallMethod method, IReadOnlyList<string> confirmed, Action<string> line)
    {
        var name = Package(method);
        if (method is UninstallMethod.Pacman && Paths.Exists(Path.Combine(root, "var/lib/pacman/db.lck")))
        {
            throw new PlatformException(
                PlatformErrorKind.Locked, "another pacman is running (/var/lib/pacman/db.lck exists)");
        }
        var now = new SortedSet<string>(Plan(runner, method, new CancelToken()).Removes, StringComparer.Ordinal);
        var expected = new SortedSet<string>(confirmed, StringComparer.Ordinal);
        if (!now.SetEquals(expected))
        {
            now.SymmetricExceptWith(expected);
            throw new PlatformException(PlatformErrorKind.PlanChanged, string.Join(", ", now));
        }
        string program;
        string[] arguments;
        switch (method)
        {
            case UninstallMethod.Pacman:
                (program, arguments) = ("pacman", ["-R", "--noconfirm", name]);
                break;
            case UninstallMethod.Apt:
                (program, arguments) = ("apt-get", ["--assume-yes", "--no-auto-remove", "remove", name]);
                break;
            case UninstallMethod.Dnf:
                (program, arguments) = ("dnf", ["--assumeyes", DnfKeepDependencies, "remove", name]);
                break;
            case UninstallMethod.Zypper:
                (program, arguments) = ("zypper", ["--non-interactive", "remove", "--no-clean-deps", name]);
                break;
            case UninstallMethod.Snap:
                (program, arguments) = ("snap", ["remove", name]);
                break;
            case UninstallMethod.Flatpak flatpak:
                if (!Packages.IsValidName(flatpak.Branch))
                {
                    throw PlatformException.Other("Invalid Flatpak branch");
                }
                (program, arguments) = ("flatpak",
                [
                    "uninstall", flatpak.System ? "--system" : "--user", "--assumeyes", "--noninteractive",
                    $"{name}//{flatpak.Branch}",
                ]);
                break;
            default:
                throw new PlatformException(PlatformErrorKind.Unsupported, method.Summary());
        }
        string? locked = null;
        var code = runner.Run(program, arguments, text =>
        {
            var lower = text.ToLowerInvariant();
            if (lower.Contains("could not get lock", StringComparison.Ordinal)
                || lower.Contains("unable to lock", StringComparison.Ordinal)
                || lower.Contains("is locked by", StringComparison.Ordinal))
            {
                locked = text;
            }
            line(text);
        });
        return locked is not null && code != 0 ? throw new PlatformException(PlatformErrorKind.Locked, locked) : code;
    }

    /// <summary>Asks the original package database, never the exit code of the removal.</summary>
    public static bool IsInstalled(IRunner runner, UninstallMethod method)
    {
        var cancel = new CancelToken();
        if (method is UninstallMethod.AppImage image)
        {
            return Paths.Exists(image.Path);
        }
        var name = Package(method);
        bool Found(string program, params string[] arguments) => runner.Query(program, arguments, cancel).Success;
        switch (method)
        {
            case UninstallMethod.Pacman:
                return Found("pacman", "-Qq", name);
            case UninstallMethod.Apt:
                {
                    var output = runner.Query("dpkg-query", ["-W", "-f=${db:Status-Status}", name], cancel);
                    return output.Success && output.Stdout.Trim() is not ("config-files" or "not-installed");
                }
            case UninstallMethod.Dnf or UninstallMethod.Zypper:
                return Found("rpm", "-q", name);
            case UninstallMethod.Snap:
                return Found("snap", "list", name);
            case UninstallMethod.Flatpak flatpak:
                return Found("flatpak", "info", flatpak.System ? "--system" : "--user", name, flatpak.Branch);
            default:
                throw new PlatformException(PlatformErrorKind.Unsupported, method.Summary());
        }
    }

    private static readonly string[] Unowned =
        ["No package owns", "no path found matching", "is not owned by any package"];

    /// <summary>
    /// The installed package that owns a path, in any native database that is in use. Throws
    /// <see cref="OwnershipException"/> when a database could not answer.
    /// </summary>
    public static string? Owner(string root, IRunner runner, string path)
    {
        var queries = new List<(string Program, string[] Arguments)>();
        if (Pacman.IsUsed(root))
        {
            queries.Add(("pacman", ["-Qoq", path]));
        }
        if (Dpkg.IsUsed(root))
        {
            queries.Add(("dpkg", ["--search", path]));
        }
        if (queries.Count == 0 && runner.Exists("rpm"))
        {
            queries.Add(("rpm", ["-qf", "--qf", @"%{NAME}\n", path]));
        }
        if (queries.Count == 0)
        {
            throw new OwnershipException("no supported package database was found");
        }
        foreach (var (program, arguments) in queries)
        {
            CommandOutput output;
            try
            {
                output = runner.Query(program, arguments, new CancelToken());
            }
            catch (PlatformException error)
            {
                throw new OwnershipException(error.Message);
            }
            var first = output.Stdout.Split('\n')[0];
            if (output.Success && first.Length > 0)
            {
                var split = program == "dpkg" ? first.LastIndexOf(": ", StringComparison.Ordinal) : -1;
                return split >= 0 ? first[..split] : first;
            }
            // "No owner" and "failed" share one exit code, so only the known message counts as an answer.
            var text = output.Stdout + output.Stderr;
            if (!Unowned.Any(message => text.Contains(message, StringComparison.Ordinal)))
            {
                throw new OwnershipException(output.ErrorLine());
            }
        }
        return null;
    }
}
