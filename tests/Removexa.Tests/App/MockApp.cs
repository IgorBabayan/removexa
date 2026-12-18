// An isolated backend for interface tests: no subprocess, no system path, everything below a temporary directory.

using Avalonia.Headless;
using Removexa.App;
using Removexa.App.ViewModels;
using Removexa.Quarantine;
using Removexa.Recovery;
using Removexa.Scanner;

[assembly: AvaloniaTestApplication(typeof(Removexa.Tests.App.TestAppBuilder))]

namespace Removexa.Tests.App;

public static class TestAppBuilder
{
    public static Avalonia.AppBuilder BuildAvaloniaApp() => Avalonia.SkiaApplicationExtensions
        .UseSkia(Avalonia.AppBuilder.Configure<Removexa.App.App>())
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

public sealed class Control
{
    /// <summary>Package ids that are gone.</summary>
    public HashSet<string> Removed { get; } = [];

    /// <summary>Package ids whose uninstaller fails.</summary>
    public HashSet<string> Failing { get; } = [];

    public List<string> Uninstalls { get; } = [];
    public bool ProviderReady { get; init; } = true;
    public Update? Update { get; set; }
}

public sealed class RecordingShell : IShell
{
    public List<string> Revealed { get; } = [];
    public List<string> Copied { get; } = [];
    public List<string> Folders { get; } = [];
    public string? SaveTarget { get; set; }

    public void Reveal(string path) => Revealed.Add(path);

    public void OpenUrl(string url) => Revealed.Add(url);

    public Task<IReadOnlyList<string>> PickFolders(string title, bool multiple) => Task.FromResult<IReadOnlyList<string>>(Folders);

    public Task<string?> PickSaveFile(string suggestedName) => Task.FromResult(SaveTarget);

    public Task Copy(string text)
    {
        Copied.Add(text);
        return Task.CompletedTask;
    }

    public void Start(string program) => Revealed.Add(program);
}

public sealed class MockApp : IDisposable
{
    private readonly TempDir _temp = new();
    private readonly Removexa.Storage.Storage _storage;

    public Control Control { get; }
    public Services Services { get; }
    public MainViewModel Main { get; }
    public RecordingShell Shell { get; } = new();

    public static List<Application> Applications()
    {
        static Application App(string name, string version, string publisher, PackageSource source, long? megabytes, long days)
        {
            var id = name.ToLowerInvariant().Replace(' ', '-');
            return new Application(source, Scope.System, id, name)
            {
                Version = version,
                Publisher = publisher,
                Size = megabytes * 1_000_000,
                InstalledAt = Util.UnixNow() - days * 86_400,
                Method = new UninstallMethod.Snap(id),
            };
        }

        var library = App("glibc", "2.42", "", PackageSource.Pacman, 50, 10);
        library.Kind = AppKind.Component;
        library.Protected = "The system or the desktop needs this package";
        var manual = App("Own Tool", "1.0", "", PackageSource.Manual, null, 3);
        manual.Method = new UninstallMethod.Unsupported("No package manager knows it");
        return
        [
            App("Zed", "0.218.3", "Zed Industries", PackageSource.Pacman, 185, 12),
            App("Discord", "1.0.9218", "Discord Inc.", PackageSource.Pacman, 438, 80),
            App("Steam", "2.10.91", "Valve Corporation", PackageSource.Pacman, 1240, 200),
            App("VLC media player", "3.0.21", "VideoLAN", PackageSource.Flatpak, 168, 5),
            App("OBS Studio", "32.0.2", "OBS Project", PackageSource.Flatpak, 392, 33),
            App("Spotify", "1.2.81", "Spotify AB", PackageSource.Snap, 284, 90),
            App("7-Zip", "25.01", "Igor Pavlov", PackageSource.Pacman, null, 400),
            library,
            manual,
        ];
    }

    private sealed class Backend(Control control, Dirs dirs) : IPlatform
    {
        /// <summary>Creates a real file below the temporary home, so that the real quarantine can take it.</summary>
        private static Leftover Leftover(Application app, uint id, string path, Category category, Confidence confidence, Risk risk)
        {
            Directory.CreateDirectory(path);
            File.WriteAllBytes(Path.Combine(path, "file"), new byte[4000 * (id + 1)]);
            return new Leftover
            {
                Id = id,
                App = app.Id,
                Location = new Location.OnDisk(path),
                Category = category,
                Confidence = confidence,
                Evidence =
                [
                    $"Its name is the exact application identifier \"{app.PackageId}\"",
                    $"It is in {Path.GetDirectoryName(path)}",
                ],
                Size = 4000 * (id + 1),
                Risk = risk,
                Exclusive = true,
                Stamp = Fs.Stamp(path),
            };
        }

        public Preview Analyze(Application app, CancelToken cancel) => new()
        {
            Removes = app.Name == "VLC media player" ? [app.PackageId, "vlc-plugin-extra"] : [app.PackageId],
            Notes = ["Configuration files in /etc are kept"],
            Processes = app.Name == "Discord" ? [new RunningProcess(4242, "Discord")] : [],
            Traces = Traces.FromApplication(app),
        };

        public void CloseProcess(RunningProcess process)
        {
        }

        public UninstallReport Uninstall(UninstallRequest request, Action<string> output)
        {
            var id = request.App.PackageId;
            lock (control)
            {
                control.Uninstalls.Add(id);
                output($"removing {id}...");
                if (control.Failing.Contains(id))
                {
                    throw new PlatformException(PlatformErrorKind.Locked, "another package manager is running");
                }
                control.Removed.Add(id);
            }
            output("done");
            return new UninstallReport(0);
        }

        public bool IsInstalled(Application app)
        {
            lock (control)
            {
                return !control.Removed.Contains(app.PackageId);
            }
        }

        public void Discover(CancelToken cancel, Action<Discovered> report)
        {
            lock (control)
            {
                report(new Discovered("Mock", Applications().Where(app => !control.Removed.Contains(app.PackageId)).ToList(), null));
            }
        }

        public IReadOnlyList<Leftover> Scan(ScanRequest request, Action<ScanProgress> progress)
        {
            var (app, id) = (request.App, request.App.PackageId);
            progress(new ScanProgress(120, 4));
            var settings = Path.Combine(dirs.Config, id);
            var data = Leftover(app, 3, Path.Combine(dirs.Data, id), Category.Data, Confidence.Medium, Risk.PersonalData);
            var config = Leftover(app, 2, settings, Category.Settings, Confidence.Medium, Risk.Low);
            return
            [
                Leftover(app, 0, Path.Combine(dirs.Cache, id), Category.Cache, Confidence.High, Risk.Low),
                Leftover(app, 1, Path.Combine(settings, "GPUCache"), Category.Cache, Confidence.High, Risk.Low),
                config,
                data,
            ];
        }

        public long? FreeSpace() => 90_000_000_000;
    }

    private sealed class Provider(bool ready) : IRecoveryProvider
    {
        public ProviderStatus Status() => new()
        {
            Kind = RecoveryKind.Snapper,
            Installed = ready,
            Ready = ready,
            Detail = ready ? "Uses the Snapper configuration \"root\"" : "Snapper is not installed",
            Coverage = ["/"],
            NeedsElevation = true,
            FreeSpace = 90_000_000_000,
            Limitations = ["Files in your home directory are not part of a root snapshot in most setups"],
            RestoreSteps = ["Compare first: snapper -c root status <number>..0"],
        };

        public RecoveryPoint Create(string description) =>
            throw new RecoveryException(RecoveryErrorKind.Failed, "only the helper creates points");

        public IReadOnlyList<RecoveryPoint> List() => [];
    }

    private sealed class Helper : IElevated
    {
        private static RecoveryPoint Point(string description) => new()
        {
            Reference = new RecoveryRef(RecoveryKind.Snapper, "142"),
            Description = description,
            CreatedAt = Util.UnixNow(),
            Coverage = ["/"],
        };

        public string? Unavailable() => null;

        public Reply Call(Request request, Action<HelperEvent> onEvent) => request switch
        {
            Request.CreateRecoveryPoint create => new Reply.Point(Point(create.Description)),
            Request.ListRecoveryPoints => new Reply.Points([Point("Removexa")]),
            _ => throw new FailureException(Failure.Refused("not part of the test")),
        };
    }

    private sealed class Updater(Control control, string file) : IUpdater
    {
        public Update? Check() => control.Update;

        public string Download(Update update) => update.Version == "9.9.9"
            ? file
            : throw new UpdateException("The signature of the download is not valid");
    }

    public MockApp(Control? control = null)
    {
        Control = control ?? new Control();
        var dirs = _temp.Dirs(home: "home", systemRoot: "root");
        var data = dirs.AppData();
        Directory.CreateDirectory(data);
        _storage = Removexa.Storage.Storage.Open(Path.Combine(data, "removexa.db"));
        var helper = new Helper();
        var quarantine = new QuarantineManager(new Store(Path.Combine(data, "quarantine"), dirs, system: false), helper);
        var recovery = new RecoveryService([new Provider(Control.ProviderReady)], helper);
        Services = new Services
        {
            Engine = new Engine(new Backend(Control, dirs), recovery, quarantine, _storage),
            Recovery = recovery,
            Quarantine = quarantine,
            Storage = _storage,
            Updater = new Updater(Control, Path.Combine(data, "removexa-update")),
            ScanOptions = new ScanOptionsHolder(),
            Dirs = dirs,
            Host = "Test Linux",
            Version = "0.1.0",
            Logs = Path.Combine(data, "logs"),
            Shell = Shell,
        };
        Main = new MainViewModel(Services);
    }

    public Dirs Dirs => Services.Dirs;

    /// <summary>Starts like the program does and waits until the lists are read.</summary>
    public static async Task<MockApp> StartAsync(Control? control = null)
    {
        var app = new MockApp(control);
        app.Main.Start();
        await app.Main.SettleAsync();
        return app;
    }

    public List<string> Names => Main.Applications.VisibleNames();

    public void Select(string text)
    {
        Main.Applications.SearchText = text;
        Main.Applications.ClearSelection();
        Main.Applications.SelectAllMatching();
        Assert.Equal((1, 1), (Names.Count, Main.Applications.Selection.Count));
    }

    /// <summary>Analyzes the selection, confirms the dialog and waits for the engine.</summary>
    public async Task UninstallAsync()
    {
        await Main.UninstallSelectedAsync();
        Assert.IsType<UninstallDialog>(Main.Dialog);
        Main.ConfirmUninstall();
        await Main.SettleAsync();
    }

    /// <summary>Waits for something that another thread brings about.</summary>
    public static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 1000 && !condition(); i++)
        {
            await Task.Delay(5);
        }
        Assert.True(condition(), "the expected state was not reached");
    }

    public void Dispose()
    {
        _storage.Dispose();
        _temp.Dispose();
    }
}
