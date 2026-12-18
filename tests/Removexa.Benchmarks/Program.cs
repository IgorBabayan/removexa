// dotnet run -c Release --project tests/Removexa.Benchmarks [search|scan|inventory]
//
// search:    latency over 10,000 synthetic records (target: below 50 ms)
// scan:      throughput over 400 application folders with 40,000 files
// inventory: reads the real package databases of this computer. Read-only, Linux only

using System.Diagnostics;
using Removexa.Core;
using Removexa.Linux;
using Removexa.Platform;
using Removexa.Quarantine;
using Removexa.Scanner;

var wanted = args.Length > 0 ? args : ["search", "scan", "inventory"];
foreach (var name in wanted)
{
    switch (name)
    {
        case "search":
            Search();
            break;
        case "scan":
            Scan();
            break;
        case "inventory" when OperatingSystem.IsLinux():
            Inventory();
            break;
        case "inventory":
            Console.WriteLine("inventory: only on Linux");
            break;
        default:
            Console.Error.WriteLine($"unknown benchmark: {name}");
            return 2;
    }
}
return 0;

static void Measure<T>(string name, int runs, Func<T> run)
{
    var times = new TimeSpan[runs];
    for (var i = 0; i < runs; i++)
    {
        var start = Stopwatch.GetTimestamp();
        GC.KeepAlive(run());
        times[i] = Stopwatch.GetElapsedTime(start);
    }
    Array.Sort(times);
    Console.WriteLine(
        $"{name,-36} median {times[runs / 2].TotalMilliseconds,9:0.000} ms   p99 {times[runs * 99 / 100].TotalMilliseconds,9:0.000} ms");
}

static void Search()
{
    const int Records = 10_000;
    var apps = Enumerable.Range(0, Records).Select(i => new Application(
        PackageSource.Pacman, Scope.System, $"package-{i}", $"Application {i}")
    {
        Publisher = $"Publisher {i % 400}",
        Size = i % 7 != 0 ? (long)i * 7919 % 2_000_000_000 : null,
    }).ToList();

    Measure("build index", 20, () => new SearchIndex(apps));
    var index = new SearchIndex(apps);
    (string Name, Filters Filters)[] queries =
    [
        ("empty search, by name", new Filters()),
        ("empty search, by size", new Filters { Sort = SortKey.Size }),
        ("empty search, by publisher", new Filters { Sort = SortKey.Publisher }),
        ("one match", new Filters { Text = "application 9999" }),
        ("no match", new Filters { Text = "does not exist" }),
        ("two words", new Filters { Text = "publisher 99", Sort = SortKey.Size }),
    ];
    foreach (var (name, filters) in queries)
    {
        Measure(name, 200, () => index.Query(filters));
    }
}

static void Scan()
{
    var home = Dirs.Canonical(Directory.CreateTempSubdirectory("removexa-bench-").FullName);
    try
    {
        var dirs = new Dirs
        {
            Home = home,
            Config = Path.Combine(home, "config"),
            Data = Path.Combine(home, "data"),
            Cache = Path.Combine(home, "cache"),
            State = Path.Combine(home, "state"),
            SystemRoot = Path.Combine(home, "root"),
            ProgramData = Path.Combine(home, "root/var/lib"),
        };
        foreach (var parent in new[] { dirs.Config, dirs.Cache })
        {
            for (var app = 0; app < 200; app++)
            {
                var folder = Path.Combine(parent, $"application-{app}");
                Directory.CreateDirectory(folder);
                for (var file = 0; file < 100; file++)
                {
                    File.WriteAllText(Path.Combine(folder, file.ToString(System.Globalization.CultureInfo.InvariantCulture)), "x");
                }
            }
        }
        var application = new Application(PackageSource.Pacman, Scope.System, "application-77", "Application 77");
        var request = new ScanRequest
        {
            App = application,
            Traces = Traces.FromApplication(application),
            Cancel = new CancelToken(),
        };
        var scanner = new LeftoverScanner(dirs, new ScanOptions(), new Nobody());
        Measure("targeted scan for one application", 50, () => scanner.Scan(request, _ => { }).Count);
        Measure("measure 40,000 files", 10, () => Removexa.Scanner.Measure.Size(home, [], long.MaxValue, new CancelToken()));
    }
    finally
    {
        Directory.Delete(home, recursive: true);
    }
}

[System.Runtime.Versioning.SupportedOSPlatform("linux")]
static void Inventory()
{
    var dirs = Dirs.Detect() ?? throw new InvalidOperationException("the home directory is unknown");
    var temp = Directory.CreateTempSubdirectory("removexa-bench-").FullName;
    try
    {
        var elevated = new PolkitHelper();
        var quarantine = new QuarantineManager(new Store(Path.Combine(temp, "quarantine"), dirs, system: false), elevated);
        var platform = new LinuxPlatform(dirs, new SystemRunner(), elevated, quarantine, new ScanOptionsHolder());
        List<Application> apps = [];
        Measure("read the installed applications", 10, () => apps = platform.Installed(new CancelToken()));
        Console.WriteLine($"{apps.Count} packages, {apps.Count(app => app.Kind == AppKind.Application)} applications");
    }
    finally
    {
        Directory.Delete(temp, recursive: true);
    }
}

internal sealed class Nobody : IOwnership
{
    public string? Owner(string path) => null;
}
