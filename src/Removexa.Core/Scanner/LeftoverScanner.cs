// Targeted leftover search. It looks at the direct children of the known application data directories and at the
// places recorded before the uninstall. It never walks a whole disk, never follows links and never changes anything.

using Removexa.Core;
using Removexa.Platform;

namespace Removexa.Scanner;

/// <summary>Asks the package database who owns a file.</summary>
public interface IOwnership
{
    /// <summary>
    /// The owning package, or <c>null</c> when nobody owns it. Throws <see cref="OwnershipException"/> when the
    /// database could not answer, and then nothing may be assumed.
    /// </summary>
    string? Owner(string path);
}

public sealed class OwnershipException(string message) : Exception(message);

public sealed record ScanOptions
{
    /// <summary>Also reports partial name matches and looks into <see cref="Extra"/>.</summary>
    public bool Extended { get; init; }

    public IReadOnlyList<string> Extra { get; init; } = [];
    public IReadOnlyList<string> Excluded { get; init; } = [];

    /// <summary>Looks inside candidates for profiles, saves, documents and password databases.</summary>
    public bool DetectPersonal { get; init; } = true;

    /// <summary>Entries visited per candidate before its size is reported as unknown.</summary>
    public long MaxEntries { get; init; } = 500_000;

    public int Workers { get; init; } = 2;
}

/// <summary>The current scan options. The settings page replaces them, a running scan keeps the ones it started with.</summary>
public sealed class ScanOptionsHolder
{
    private volatile ScanOptions _value = new();

    public ScanOptions Value
    {
        get => _value;
        set => _value = value;
    }
}

public sealed class LeftoverScanner(Dirs dirs, ScanOptions options, IOwnership ownership)
{
    private sealed class Candidate
    {
        public Category Category;
        public Confidence Confidence;
        public Risk Risk;
        public List<string> Evidence = [];
        public string? SharedWith;
    }

    /// <summary>
    /// Directories inside settings and data folders that only hold re-creatable files. Reported on their own, so they
    /// can go while the settings stay.
    /// </summary>
    private static readonly HashSet<string> CacheNames =
    [
        "cache", "cacheddata", "caches", "code cache", "dawncache", "dawngraphitecache", "dawnwebgpucache", "gpucache",
        "shadercache", "grshadercache", "component_crx_cache",
    ];

    private static readonly HashSet<string> LogNames = ["crash reports", "crashes", "crashpad", "log", "logs"];

    public List<Leftover> Scan(ScanRequest request, Action<ScanProgress> progress)
    {
        var identity = new Identity(request.Traces, request.Others);
        var found = new Dictionary<string, Candidate>(StringComparer.Ordinal);
        long visited = 0;
        Recorded(request, identity, found);
        foreach (var (root, category) in Roots(request))
        {
            if (request.Cancel.IsCancelled)
            {
                break;
            }
            visited += Children(root, category, identity, found);
            progress(new ScanProgress(visited, found.Count));
        }
        SplitCaches(found);
        var result = Finish(request, found);
        result.Sort((a, b) => b.Confidence != a.Confidence
            ? b.Confidence.CompareTo(a.Confidence)
            : a.Location.CompareTo(b.Location));
        progress(new ScanProgress(visited, result.Count));
        return result;
    }

    private List<(string Root, Category Category)> Roots(ScanRequest request)
    {
        var roots = new List<(string, Category)>
        {
            (dirs.Cache, Category.Cache),
            (dirs.Config, Category.Settings),
            (dirs.Data, Category.Data),
            (dirs.State, Category.State),
            (dirs.Home, Category.Settings),
            (dirs.ProgramData, Category.Data),
        };
        if (OperatingSystem.IsWindows())
        {
            // Cache and data are the same directory there; as data it needs the stronger evidence.
            roots.RemoveAt(0);
            roots.AddRange(dirs.ProgramFiles.Select(directory => (directory, Category.ProgramFiles)));
            roots.Add((Path.Combine(dirs.Data, "Programs"), Category.ProgramFiles));
            roots.Add((Path.GetTempPath().TrimEnd('\\', '/'), Category.Cache));
        }
        else
        {
            roots.AddRange(
            [
                (Path.Combine(dirs.Home, ".var/app"), Category.Data),
                (Path.Combine(dirs.Home, "snap"), Category.Data),
                (Path.Combine(dirs.Data, "applications"), Category.Shortcut),
                (Path.Combine(dirs.Config, "autostart"), Category.Startup),
                (Path.Combine(dirs.SystemRoot, "opt"), Category.ProgramFiles),
                (Path.Combine(dirs.SystemRoot, "etc"), Category.Settings),
                (Path.Combine(dirs.SystemRoot, "var/cache"), Category.Cache),
                (Path.Combine(dirs.SystemRoot, "var/log"), Category.Logs),
                (Path.Combine(dirs.SystemRoot, "var/snap"), Category.Data),
            ]);
        }
        // Many applications use `<data directory>/<publisher>/<application>`.
        if (request.Traces.Publisher is { } publisher && Identity.IsSpecific(publisher))
        {
            var wanted = Identity.Normalize(publisher);
            foreach (var root in (string[])[dirs.Config, dirs.Data, dirs.Cache, dirs.State, dirs.ProgramData])
            {
                foreach (var name in Fs.ChildNames(root).Where(name => Identity.Normalize(name) == wanted))
                {
                    roots.Add((Path.Combine(root, name), root == dirs.Config ? Category.Settings : Category.Data));
                }
            }
        }
        if (options.Extended)
        {
            roots.AddRange(options.Extra.Select(directory => (directory, Category.Data)));
        }
        return roots;
    }

    /// <summary>Places that were known before the uninstall.</summary>
    private void Recorded(ScanRequest request, Identity identity, Dictionary<string, Candidate> found)
    {
        var traces = request.Traces;
        var known = new List<(string Path, string Reason)>();
        if (traces.InstallPath is { } install)
        {
            known.Add((install, "It is the recorded installation directory"));
        }
        known.AddRange(traces.OwnedPaths.Select(path => (path, "It belonged to the package before the uninstall")));
        known.AddRange(traces.Shortcuts.Select(path => (path, "It is the menu entry of the application")));
        foreach (var (path, reason) in known)
        {
            if (!Paths.Exists(path))
            {
                continue;
            }
            var category = SystemCategory(path);
            // A directory such as /opt/<vendor> can be recorded for several applications.
            var sharedWith = request.Others
                .FirstOrDefault(other => other.InstallPath is { } used
                    && (Paths.StartsWith(used, path) || Paths.StartsWith(path, used)))
                ?.Name;
            // The folder name of an installation is checked as well, shortcuts are exact already.
            if (sharedWith is null && category != Category.Shortcut)
            {
                sharedWith = identity.ClaimedBy(Paths.FileName(path));
            }
            found[path] = new Candidate
            {
                Category = category,
                Confidence = sharedWith is null ? Confidence.High : Confidence.Low,
                Risk = category == Category.Data ? Risk.PersonalData : Risk.Low,
                Evidence = [reason],
                SharedWith = sharedWith,
            };
        }
    }

    private Category SystemCategory(string path)
    {
        bool Below(string parent) => Paths.StartsWith(path, Path.Combine(dirs.SystemRoot, parent));
        if (Paths.Extension(path) is "desktop" or "lnk")
        {
            return Category.Shortcut;
        }
        // Scoop moves the data of an application here when it is uninstalled.
        if (Paths.Parent(path) is { } parent && Paths.FileName(parent) == "persist")
        {
            return Category.Data;
        }
        return Below("etc") ? Category.Settings
            : Below("var/cache") ? Category.Cache
            : Below("var/log") ? Category.Logs
            : Below("var") ? Category.Data
            : Category.ProgramFiles;
    }

    /// <summary>Compares the names in one directory with the identity. Returns how many entries it looked at.</summary>
    private long Children(string root, Category category, Identity identity, Dictionary<string, Candidate> found)
    {
        var inHome = root == dirs.Home;
        var names = Fs.ChildNames(root);
        foreach (var name in names)
        {
            // In the home directory itself only hidden entries are application data.
            if (inHome && !name.StartsWith('.'))
            {
                continue;
            }
            var path = Path.Combine(root, name);
            if (options.Excluded.Any(excluded => Paths.StartsWith(path, excluded)))
            {
                continue;
            }
            if (identity.Matches(name, options.Extended) is not { } match)
            {
                continue;
            }
            var (confidence, reason) = match.Kind switch
            {
                // Settings and data are the user's even when they certainly belong to the application.
                MatchKind.Identifier => (
                    category is Category.Settings or Category.Data or Category.State or Category.ProgramFiles
                        ? Confidence.Medium
                        : Confidence.High,
                    $"Its name is the exact application identifier \"{match.Text}\""),
                MatchKind.Name => (Confidence.Medium, $"Its name matches the application name \"{match.Text}\""),
                _ => (Confidence.Low, $"Its name contains \"{match.Text}\""),
            };
            if (!found.TryGetValue(path, out var candidate))
            {
                candidate = new Candidate
                {
                    Category = category,
                    Confidence = confidence,
                    Risk = category == Category.Data ? Risk.PersonalData : Risk.Low,
                    SharedWith = identity.ClaimedBy(name),
                };
                found[path] = candidate;
            }
            candidate.Evidence.Add(reason);
            candidate.Evidence.Add($"It is in {root}");
        }
        return names.Count;
    }

    /// <summary>Lists caches and logs inside settings and data directories as items of their own.</summary>
    private static void SplitCaches(Dictionary<string, Candidate> found)
    {
        var inner = new List<(string Path, Candidate Candidate)>();
        foreach (var (path, candidate) in found)
        {
            if (candidate.Category is not (Category.Settings or Category.Data)
                || candidate.Confidence == Confidence.Low
                || candidate.SharedWith is not null)
            {
                continue;
            }
            foreach (var name in Fs.ChildNames(path))
            {
                var lower = name.ToLowerInvariant();
                Category category;
                if (CacheNames.Contains(lower))
                {
                    category = Category.Cache;
                }
                else if (LogNames.Contains(lower))
                {
                    category = Category.Logs;
                }
                else
                {
                    continue;
                }
                var first = candidate.Evidence.FirstOrDefault() ?? string.Empty;
                var certain = first.Contains("identifier", StringComparison.Ordinal)
                    || first.Contains("before the uninstall", StringComparison.Ordinal);
                inner.Add((Path.Combine(path, name), new Candidate
                {
                    Category = category,
                    Confidence = certain ? Confidence.High : candidate.Confidence,
                    Risk = Risk.Low,
                    Evidence = [$"It only holds re-creatable files of {path}", .. candidate.Evidence],
                }));
            }
        }
        foreach (var (path, candidate) in inner)
        {
            found.TryAdd(path, candidate);
        }
    }

    /// <summary>Ownership, protection and size. Runs in parallel because it has to read the candidates.</summary>
    private List<Leftover> Finish(ScanRequest request, Dictionary<string, Candidate> found)
    {
        var all = found.Keys.ToArray();
        var work = found.ToArray();
        var result = new List<Leftover>(work.Length);
        Parallel.For(
            0,
            work.Length,
            new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(options.Workers, 1, 16) },
            (index, loop) =>
            {
                if (request.Cancel.IsCancelled)
                {
                    loop.Stop();
                    return;
                }
                if (Judge(request, work[index].Key, work[index].Value, all) is { } leftover)
                {
                    lock (result)
                    {
                        result.Add(leftover);
                    }
                }
            });
        return result;
    }

    private Leftover? Judge(ScanRequest request, string path, Candidate candidate, string[] all)
    {
        if (Fs.TryStat(path) is not { } stat)
        {
            return null;
        }
        bool needsElevation;
        string? reportOnly = null;
        if (Policy.CheckUserPath(path, dirs) is null)
        {
            needsElevation = false;
        }
        else
        {
            needsElevation = true;
            reportOnly = Policy.CheckSystemPath(path, dirs)?.ToString();
        }
        var exclusive = candidate.SharedWith is null;
        if (candidate.SharedWith is { } other)
        {
            candidate.Evidence.Insert(0, $"{other} is still installed and may use it");
        }
        if (needsElevation && reportOnly is null)
        {
            try
            {
                // Everything below a directory another package owns may be in use.
                if (ownership.Owner(path) is { } owner)
                {
                    exclusive = false;
                    reportOnly = $"The installed package \"{owner}\" owns it";
                }
            }
            catch (OwnershipException error)
            {
                exclusive = false;
                reportOnly = $"Its ownership could not be checked: {error.Message}";
            }
        }
        if (!exclusive)
        {
            candidate.Risk = Risk.Shared;
            candidate.Confidence = Confidence.Low;
        }
        if (options.DetectPersonal
            && candidate.Risk == Risk.Low
            && candidate.Category is not (Category.Cache or Category.Logs)
            && Personal.Find(path, stat.IsLink) is { } reason)
        {
            candidate.Risk = Risk.PersonalData;
            candidate.Evidence.Add(reason);
        }
        var nested = all.Where(inner => inner != path && Paths.StartsWith(inner, path)).ToHashSet(StringComparer.Ordinal);
        return new Leftover
        {
            App = request.App.Id,
            Size = Measure.Size(path, nested, options.MaxEntries, request.Cancel),
            Location = new Location.OnDisk(path),
            Category = candidate.Category,
            Confidence = candidate.Confidence,
            Evidence = candidate.Evidence,
            Risk = candidate.Risk,
            Exclusive = exclusive,
            NeedsElevation = needsElevation,
            ReportOnly = reportOnly,
            Stamp = stat.Stamp,
        };
    }
}
