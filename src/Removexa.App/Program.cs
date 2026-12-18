// Entry point: wires the platform, the engine and the interface together.

using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Removexa.Core;
using Removexa.Platform;
using Removexa.Quarantine;
using Removexa.Recovery;
using Removexa.Scanner;

namespace Removexa.App;

public static class Program
{
    /// <summary>The version of the build, without the commit that the SDK may add.</summary>
    public static string Version { get; } =
        (typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0")
        .Split('+')[0];

    [STAThread]
    public static int Main(string[] args)
    {
        var started = Stopwatch.GetTimestamp();
        if (args is ["--version", ..])
        {
            Console.WriteLine($"removexa {Version}");
            return 0;
        }
        try
        {
            Run(args, started);
            return 0;
        }
        catch (Exception error) when (error is StartupException or IOException or UnauthorizedAccessException
            or Microsoft.Data.Sqlite.SqliteException or PlatformNotSupportedException)
        {
            Log.Error($"Removexa could not start: {error.Message}");
            Console.Error.WriteLine($"Removexa could not start: {error.Message}");
            return 1;
        }
    }

    private static void Run(string[] args, long started)
    {
        var dirs = Dirs.Detect() ?? throw new StartupException("the home directory is unknown");
        var data = dirs.AppData();
        Directory.CreateDirectory(data);
        // Two copies at once would both reconcile and expire the same sessions and backups.
        using var instance = Lock(Path.Combine(data, "lock")) ?? throw new StartupException("it is already running");
        var logs = Path.Combine(data, "logs");
        Logging.Start(logs);
        var host = Host.Detect();
        Log.Info($"start: version {Version}, host {host.Name}");

        using var storage = Storage.Storage.Open(Path.Combine(data, "removexa.db"));
        var settings = storage.Settings();
        var scanOptions = new ScanOptionsHolder();
        var elevated = PlatformFactory.Elevated(dirs);
        var root = settings.QuarantineDir ?? Path.Combine(data, "quarantine");
        var quarantine = new QuarantineManager(new Store(root, dirs, system: false), elevated);
        var recovery = new RecoveryService(PlatformFactory.RecoveryProviders(dirs), elevated);
        var engine = new Engine(PlatformFactory.Create(dirs, elevated, quarantine, scanOptions), recovery, quarantine, storage);
        App.Services = new Services
        {
            Engine = engine,
            Recovery = recovery,
            Quarantine = quarantine,
            Storage = storage,
            Updater = new GitHubUpdater(host, dirs, Version),
            ScanOptions = scanOptions,
            Dirs = dirs,
            Host = host.Name,
            Version = Version,
            Logs = logs,
            SetVerbose = Logging.SetVerbose,
            Started = started,
        };
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        Log.Info("exit");
    }

    /// <summary><c>null</c> when another copy holds the file.</summary>
    internal static FileStream? Lock(string path)
    {
        try
        {
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>The name of the desktop entry, so the desktop shows the window with its icon and groups it right.</summary>
    public const string AppId = "io.github.igorbabayan.removexa";

    /// <summary>Also used by the previewer of the IDE.</summary>
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UsePlatformDetect()
        .With(new X11PlatformOptions { WmClass = AppId });
}

public sealed class StartupException(string message) : Exception(message);
