using Removexa.Core;
using Removexa.Platform;
using Removexa.Quarantine;
using Removexa.Scanner;

namespace Removexa.Linux;

public sealed class LinuxPlatform(
    Dirs dirs, IRunner runner, IElevated elevated, QuarantineManager quarantine, ScanOptionsHolder scanOptions) : IPlatform
{
    private sealed class Owners(string root, IRunner runner) : IOwnership
    {
        public string? Owner(string path) => Removal.Owner(root, runner, path);
    }

    /// <summary>
    /// Every native database that is in use. The database decides, not the program: <c>rpm</c> is installed on many
    /// Debian systems as a plain tool, and its empty database says nothing there.
    /// </summary>
    private List<(string Name, Func<NativePackages> Read)> Native(DesktopIndex desktop, IconFinder icons, CancelToken cancel)
    {
        var root = dirs.SystemRoot;
        var sources = new List<(string, Func<NativePackages>)>();
        if (Pacman.IsUsed(root))
        {
            sources.Add(("Pacman", () => Pacman.List(root, desktop, icons, cancel)));
        }
        if (Dpkg.IsUsed(root))
        {
            sources.Add(("APT", () => Dpkg.List(root, desktop, icons, cancel)));
        }
        if (sources.Count == 0 && runner.Exists("rpm"))
        {
            var zypper = runner.Exists("zypper");
            sources.Add((zypper ? "Zypper" : "DNF", () => Rpm.List(root, runner, zypper, desktop, icons, cancel)));
        }
        return sources;
    }

    /// <summary>The files of every package that the removal takes, not only of the application itself.</summary>
    private List<string> Files(UninstallMethod method, IReadOnlyList<string> removes, CancelToken cancel) =>
        removes.SelectMany(package => method switch
        {
            UninstallMethod.Pacman => Pacman.Files(dirs.SystemRoot, package),
            UninstallMethod.Apt => Dpkg.Files(dirs.SystemRoot, package),
            UninstallMethod.Dnf or UninstallMethod.Zypper => Rpm.Files(runner, package, cancel),
            _ => [],
        }).ToList();

    /// <summary>The application directories in a file list: <c>/opt/discord</c> for <c>/opt/discord/resources/app.asar</c>.</summary>
    internal static List<string> ApplicationDirectories(IEnumerable<string> files, Dirs dirs)
    {
        var found = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            // The topmost ancestor that the policy accepts is the application's own directory.
            var top = Paths.Ancestors(file.TrimEnd('/'))
                .TakeWhile(path => Policy.CheckSystemPath(path, dirs) is null)
                .LastOrDefault();
            if (top is not null)
            {
                found.Add(top);
            }
        }
        return [.. found];
    }

    public void Discover(CancelToken cancel, Action<Discovered> report)
    {
        var desktop = DesktopIndex.Load(dirs);
        var icons = new IconFinder(dirs);
        void Source(string name, Func<IReadOnlyList<Application>> read)
        {
            try
            {
                report(new Discovered(name, read(), null));
            }
            catch (PlatformException error)
            {
                report(new Discovered(name, null, error));
            }
        }

        var others = new List<Task>();
        if (runner.Exists("flatpak"))
        {
            others.Add(Task.Run(() => Source("Flatpak", () => Flatpak.List(dirs, runner, icons, cancel))));
        }
        if (runner.Exists("snap"))
        {
            others.Add(Task.Run(() => Source("Snap", () => Snap.List(dirs.SystemRoot, runner, cancel))));
        }
        // Only when every database answered is it known which desktop entries have no owner.
        HashSet<string>? owned = new(StringComparer.Ordinal);
        foreach (var (name, read) in Native(desktop, icons, cancel))
        {
            Source(name, () =>
            {
                try
                {
                    var packages = read();
                    owned?.UnionWith(packages.OwnedEntries);
                    return packages.Apps;
                }
                catch (PlatformException)
                {
                    owned = null;
                    throw;
                }
            });
        }
        Task.WaitAll([.. others]);
        Source("AppImage", () => AppImages.List(dirs, scanOptions.Value.Extra, desktop, icons, owned));
    }

    public Preview Analyze(Application app, CancelToken cancel)
    {
        var traces = Traces.FromApplication(app);
        if (app.Method is UninstallMethod.AppImage image)
        {
            return new Preview
            {
                Removes = [image.Path],
                Notes = ["The file moves to quarantine, from where it can be restored"],
                Processes = LinuxProcesses.Find(app, new HashSet<string>()),
                Traces = traces,
            };
        }
        if (app.Method is not UninstallMethod.Flatpak && elevated.Unavailable() is { } reason)
        {
            throw new PlatformException(PlatformErrorKind.Unsupported, reason);
        }
        var plan = Removal.Plan(runner, app.Method, cancel);
        var files = Files(app.Method, plan.Removes, cancel);
        traces.OwnedPaths = ApplicationDirectories(files, dirs);
        if (app.Method is UninstallMethod.Snap snap)
        {
            traces.OwnedPaths.Add(Path.Combine("/var/snap", snap.Name));
            traces.InstallPath = null;
        }
        traces.Services = files
            .Where(file => file.Contains("/systemd/system/", StringComparison.Ordinal)
                && file.EndsWith(".service", StringComparison.Ordinal))
            .Select(file => file[(file.LastIndexOf('/') + 1)..])
            .ToList();
        var executables = files.Where(file => !file.EndsWith('/')).ToHashSet(StringComparer.Ordinal);
        return new Preview
        {
            Removes = plan.Removes,
            Notes = plan.Notes,
            Processes = LinuxProcesses.Find(app, executables),
            Traces = traces,
        };
    }

    public void CloseProcess(RunningProcess process) => LinuxProcesses.Close(process);

    public UninstallReport Uninstall(UninstallRequest request, Action<string> output)
    {
        switch (request.App.Method)
        {
            // Flatpak asks for its own authorization, and for the user's own installation none is needed.
            case UninstallMethod.Flatpak flatpak:
                return new UninstallReport(Removal.Execute(dirs.SystemRoot, runner, flatpak, request.Confirmed, output));
            case UninstallMethod.AppImage image:
                try
                {
                    var entry = quarantine.Store.StoreAppImage(Util.NewId(), request.App.Id, request.App.Name, image.Path);
                    output($"Moved {image.Path} to {entry.Backup}");
                    return new UninstallReport();
                }
                catch (FailureException failure)
                {
                    throw failure.Failure.ToPlatform();
                }
            default:
                try
                {
                    var call = new Request.RemovePackage(request.App.Method, request.Confirmed, request.Recovery);
                    return elevated.Call(call, message =>
                    {
                        if (message is HelperEvent.Output line)
                        {
                            output(line.Line);
                        }
                    }).IntoReport();
                }
                catch (FailureException failure)
                {
                    throw failure.Failure.ToPlatform();
                }
        }
    }

    public bool IsInstalled(Application app) => Removal.IsInstalled(runner, app.Method);

    public IReadOnlyList<Leftover> Scan(ScanRequest request, Action<ScanProgress> progress) =>
        new LeftoverScanner(dirs, scanOptions.Value, new Owners(dirs.SystemRoot, runner)).Scan(request, progress);

    public long? FreeSpace() => Disk.FreeSpace(dirs.SystemRoot);
}
