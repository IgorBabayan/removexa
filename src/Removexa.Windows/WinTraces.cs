// Registry keys, startup entries, services, tasks and shortcuts of an application: recorded before the uninstall,
// looked up again afterwards.

using System.Text;
using Removexa.Core;
using Removexa.Platform;
using Removexa.Quarantine;
using Removexa.Scanner;

namespace Removexa.Windows;

public static class WinTraces
{
    internal static readonly string[] Run =
    [
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run",
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce",
    ];

    private const string AppPaths = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths";
    private const string Services = @"SYSTEM\CurrentControlSet\Services";

    private static readonly (Hive Hive, bool Wow64)[] Views =
        [(Hive.CurrentUser, false), (Hive.LocalMachine, false), (Hive.LocalMachine, true)];

    /// <summary>An installation directory that is precise enough to recognise commands by it. <c>C:\Program Files</c> is not.</summary>
    private static string? Specific(Application app, Dirs dirs) =>
        app.InstallPath is { } path
        && (Policy.CheckUserPath(path, dirs) is null || Policy.CheckSystemPath(path, dirs) is null)
            ? path
            : null;

    /// <summary>Whether a command line starts a program below the directory.</summary>
    internal static bool StartsBelow(string command, string directory)
    {
        var line = WinCommand.Expand(command).ToLowerInvariant().TrimStart().TrimStart('"', '\\', '?');
        var parent = directory.TrimEnd('\\').ToLowerInvariant();
        return line.StartsWith(parent, StringComparison.Ordinal) && line.Length > parent.Length && line[parent.Length] == '\\';
    }

    public static Traces Capture(Application app, Dirs dirs)
    {
        var traces = Traces.FromApplication(app);
        if (Arp.PathOf(app) is { } registration)
        {
            traces.RegistryKeys.Add(registration);
        }
        var install = Specific(app, dirs);
        if (install is null)
        {
            // Too general to be treated as a directory of this application.
            traces.InstallPath = null;
            return traces;
        }
        foreach (var (hive, wow64) in Views)
        {
            foreach (var program in app.Executables)
            {
                var path = new RegistryPath(hive, $@"{AppPaths}\{program}.exe", wow64);
                using var key = RegistryStore.Open(path);
                if (key?.GetValue(null) is string target && StartsBelow(target, install))
                {
                    traces.RegistryKeys.Add(path);
                }
            }
            foreach (var run in Run)
            {
                var path = new RegistryPath(hive, run, wow64);
                using var key = RegistryStore.Open(path);
                if (key is null)
                {
                    continue;
                }
                foreach (var name in key.GetValueNames())
                {
                    if (key.GetValue(name) is string command && StartsBelow(command, install))
                    {
                        traces.StartupValues.Add(new StartupValue(path, name));
                    }
                }
            }
        }
        traces.Services = ServicesBelow(install);
        traces.ScheduledTasks = TasksBelow(install);
        traces.Shortcuts = ShortcutsBelow(dirs, install);
        return traces;
    }

    private static List<string> ServicesBelow(string directory)
    {
        var found = new List<string>();
        using var key = RegistryStore.Open(new RegistryPath(Hive.LocalMachine, Services, false));
        if (key is null)
        {
            return found;
        }
        foreach (var name in key.GetSubKeyNames())
        {
            try
            {
                using var service = key.OpenSubKey(name);
                if (service?.GetValue("ImagePath") is string image && StartsBelow(image, directory))
                {
                    found.Add(name);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException
                or System.Security.SecurityException)
            {
            }
        }
        return found;
    }

    private static string TasksRoot() => Path.Combine(WinCommand.SystemDirectory(), "Tasks");

    /// <summary>Task definitions are XML files. Those of the system are not readable for users and are skipped.</summary>
    private static List<string> TasksBelow(string directory)
    {
        var root = TasksRoot();
        var found = new List<string>();
        var stack = new Stack<string>();
        stack.Push(root);
        while (stack.TryPop(out var folder))
        {
            try
            {
                foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos())
                {
                    if ((entry.Attributes & FileAttributes.Directory) != 0)
                    {
                        stack.Push(entry.FullName);
                    }
                    else if (TaskCommands(File.ReadAllBytes(entry.FullName)).Any(command => StartsBelow(command, directory)))
                    {
                        found.Add(Path.GetRelativePath(root, entry.FullName));
                    }
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
            }
        }
        return found;
    }

    /// <summary>The programs that a task definition starts.</summary>
    internal static IEnumerable<string> TaskCommands(byte[] bytes)
    {
        var text = bytes is [0xff, 0xfe, ..] ? Encoding.Unicode.GetString(bytes) : Encoding.UTF8.GetString(bytes);
        return text.Split("<Command>").Skip(1).Select(rest => rest.Split("</Command>")[0]);
    }

    private static List<string> ShortcutsBelow(Dirs dirs, string directory)
    {
        var roots = new List<string>
        {
            Path.Combine(dirs.Config, @"Microsoft\Windows\Start Menu"),
            Path.Combine(dirs.ProgramData, @"Microsoft\Windows\Start Menu"),
            Path.Combine(dirs.Home, "Desktop"),
        };
        if (Environment.GetEnvironmentVariable("PUBLIC") is { } shared)
        {
            roots.Add(Path.Combine(shared, "Desktop"));
        }
        var found = new List<string>();
        var stack = new Stack<(string Folder, int Depth)>(roots.Select(root => (root, 0)));
        while (stack.TryPop(out var next))
        {
            try
            {
                foreach (var entry in new DirectoryInfo(next.Folder).EnumerateFileSystemInfos())
                {
                    if ((entry.Attributes & FileAttributes.Directory) != 0)
                    {
                        if (next.Depth < 4)
                        {
                            stack.Push((entry.FullName, next.Depth + 1));
                        }
                    }
                    else if (Paths.Extension(entry.Name) == "lnk"
                        && ShellLink.Target(entry.FullName) is { } target
                        && StartsBelow(target, directory))
                    {
                        found.Add(entry.FullName);
                    }
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
            }
        }
        return found;
    }

    /// <summary>Everything outside the file system that is still there.</summary>
    public static List<Leftover> Scan(ScanRequest request)
    {
        var traces = request.Traces;
        var identity = new Identity(traces, request.Others);
        var found = new List<Leftover>();
        void Add(Location location, Category category, Confidence confidence, string reason, string? shared = null, string? reportOnly = null)
        {
            var (hive, refused) = location switch
            {
                Location.RegistryKey key => ((Hive?)key.Path.Hive, Policy.CheckRegistryKey(key.Path.Key)),
                Location.RegistryValue value => (value.Path.Hive, Policy.CheckRegistryValue(value.Path.Key)),
                _ => (null, null),
            };
            found.Add(new Leftover
            {
                App = request.App.Id,
                Location = location,
                Category = category,
                Confidence = shared is null ? confidence : Confidence.Low,
                Evidence = shared is null ? [reason] : [$"{shared} is still installed and may use it", reason],
                Risk = shared is null ? Risk.Low : Risk.Shared,
                Exclusive = shared is null,
                NeedsElevation = hive != Hive.CurrentUser,
                ReportOnly = refused?.ToString() ?? reportOnly,
            });
        }

        foreach (var path in traces.RegistryKeys.Where(RegistryStore.Exists))
        {
            Add(new Location.RegistryKey(path), Category.Registry, Confidence.High,
                "It was the registration of the application before the uninstall");
        }
        foreach (var (path, name) in traces.StartupValues)
        {
            var location = new Location.RegistryValue(path, name);
            if (RegistryStore.CanExport(location))
            {
                Add(location, Category.Startup, Confidence.High, "It started a program of the application");
            }
        }
        foreach (var (hive, wow64) in Views)
        {
            using var software = RegistryStore.Open(new RegistryPath(hive, "SOFTWARE", wow64));
            if (software is null)
            {
                continue;
            }
            foreach (var vendor in software.GetSubKeyNames())
            {
                var key = $@"SOFTWARE\{vendor}";
                var isPublisher = traces.Publisher is { } publisher
                    && Identity.Normalize(publisher) == Identity.Normalize(vendor);
                var candidates = new List<(string Key, string Name)>();
                if (isPublisher)
                {
                    using var children = RegistryStore.Open(new RegistryPath(hive, key, wow64));
                    candidates.AddRange((children?.GetSubKeyNames() ?? []).Select(name => ($@"{key}\{name}", name)));
                }
                else
                {
                    candidates.Add((key, vendor));
                }
                foreach (var (candidate, name) in candidates)
                {
                    if (identity.Matches(name, partial: false) is not { Kind: not MatchKind.Partial } match)
                    {
                        continue;
                    }
                    var (confidence, reason) = match.Kind == MatchKind.Identifier
                        ? (Confidence.High, $"Its name is the exact application identifier \"{match.Text}\"")
                        : (Confidence.Medium, $"Its name matches the application name \"{match.Text}\"");
                    var path = new RegistryPath(hive, candidate, wow64);
                    // Both views show the same key where Windows shares it.
                    if (!(wow64 && RegistryStore.Exists(path with { Wow64 = false })))
                    {
                        Add(new Location.RegistryKey(path), Category.Registry, confidence, reason, identity.ClaimedBy(name));
                    }
                }
            }
        }
        foreach (var name in traces.Services)
        {
            if (RegistryStore.Exists(new RegistryPath(Hive.LocalMachine, $@"{Services}\{name}", false)))
            {
                Add(new Location.Service(name), Category.Service, Confidence.High,
                    "Its program was inside the installation directory",
                    reportOnly: "Removexa cannot restore services, so it only reports them. To delete it: "
                        + $"sc.exe delete \"{name}\"");
            }
        }
        foreach (var name in traces.ScheduledTasks)
        {
            if (File.Exists(Path.Combine(TasksRoot(), name)))
            {
                Add(new Location.ScheduledTask(name), Category.ScheduledTask, Confidence.High,
                    "Its program was inside the installation directory",
                    reportOnly: "Removexa cannot restore tasks, so it only reports them. Delete it in the Task Scheduler");
            }
        }
        return found;
    }
}
