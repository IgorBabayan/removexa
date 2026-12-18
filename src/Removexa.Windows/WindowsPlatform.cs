// Windows support. `Win32_Product` is never used, because querying it makes Windows Installer check and repair every
// MSI package.

using Removexa.Core;
using Removexa.Platform;
using Removexa.Scanner;

namespace Removexa.Windows;

public sealed class WindowsPlatform(Dirs dirs, IElevated elevated, ScanOptionsHolder scanOptions) : IPlatform
{
    /// <summary>The scanner compares other installations itself; there is no package database to ask on Windows.</summary>
    private sealed class NoPackageDatabase : IOwnership
    {
        public string? Owner(string path) => null;
    }

    private string IconCache() => Path.Combine(dirs.AppData(), "icons");

    public void Discover(CancelToken cancel, Action<Discovered> report)
    {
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

        var store = Task.Run(() => Source("MSIX", Msix.List));
        // Package managers first: their records absorb the uninstall keys they created.
        Source("Windows", () =>
        [
            .. Chocolatey.Root() is { } root ? Chocolatey.List(root) : [],
            .. Arp.List(),
        ]);
        Source("Scoop", () =>
        [
            .. Scoop.List(Scoop.UserRoot(dirs.Home), global: false),
            .. Scoop.List(Scoop.GlobalRoot(dirs.ProgramData), global: true),
        ]);
        store.Wait();
    }

    public Preview Analyze(Application app, CancelToken cancel)
    {
        if (elevated.Unavailable() is { } reason)
        {
            throw new PlatformException(PlatformErrorKind.Unsupported, reason);
        }
        var notes = new List<string>();
        switch (app.Method)
        {
            case UninstallMethod.Registered registered:
                try
                {
                    WinCommand.Parse(registered.Command, File.Exists);
                }
                catch (FormatException error)
                {
                    throw PlatformException.Other(error.Message);
                }
                notes.Add("The uninstaller of the vendor opens and may ask questions");
                if (registered.QuietCommand is not null)
                {
                    notes.Add("It also registered a silent mode");
                }
                break;
            case UninstallMethod.Winget when !WinRemoval.WingetIsInstalled():
                throw new PlatformException(PlatformErrorKind.Missing, "winget (App Installer)");
            case UninstallMethod.Scoop scoop:
                notes.Add($@"Scoop keeps its settings in persist\{scoop.Name}");
                break;
        }
        var traces = WinTraces.Capture(app, dirs);
        if (app.Method is UninstallMethod.Scoop installed)
        {
            traces.OwnedPaths.Add(Path.Combine(Scoop.UserRoot(dirs.Home), "persist", installed.Name));
        }
        return new Preview
        {
            Removes = [app.PackageId],
            Notes = notes,
            Processes = traces.InstallPath is { } path ? WinProcesses.Find(path) : [],
            Traces = traces,
        };
    }

    public void CloseProcess(RunningProcess process) => WinProcesses.Close(process);

    public UninstallReport Uninstall(UninstallRequest request, Action<string> output)
    {
        if (request.App.Method is not UninstallMethod.Chocolatey)
        {
            return WinRemoval.Run(request.App, request.Silent, output);
        }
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

    public bool IsInstalled(Application app) => WinRemoval.IsInstalled(app);

    public IReadOnlyList<Leftover> Scan(ScanRequest request, Action<ScanProgress> progress)
    {
        var found = new LeftoverScanner(dirs, scanOptions.Value, new NoPackageDatabase()).Scan(request, progress);
        found.AddRange(WinTraces.Scan(request));
        found.Sort((a, b) => b.Confidence != a.Confidence
            ? b.Confidence.CompareTo(a.Confidence)
            : a.Location.CompareTo(b.Location));
        return found;
    }

    public long? FreeSpace() => Disk.FreeSpace(dirs.SystemRoot);

    public string? IconFile(Application app) => app.Icon is { } icon ? IconExtractor.File(icon, IconCache()) : null;
}
