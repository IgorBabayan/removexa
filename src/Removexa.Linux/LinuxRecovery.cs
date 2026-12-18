// Snapshot providers. Removexa uses an existing configuration and never creates or changes one.

using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using Removexa.Core;
using Removexa.Platform;

namespace Removexa.Linux;

public static partial class LinuxRecovery
{
    /// <summary>Opt-in for systems that have Btrfs but neither Snapper nor Timeshift: <c>btrfs_snapshot_dir = /.snapshots</c>.</summary>
    internal const string Config = "etc/removexa/recovery.conf";

    private static readonly string[] SystemMounts =
        ["/usr", "/etc", "/var", "/var/lib", "/opt", "/boot", "/boot/efi", "/efi", "/home"];

    public static IReadOnlyList<IRecoveryProvider> Providers(string root, IRunner runner) =>
        [new Snapper(root, runner), new Timeshift(root, runner), new Btrfs(root, runner)];

    private static RecoveryException Failed(PlatformException error) => new(RecoveryErrorKind.Failed, error.Message);

    private static CommandOutput Query(IRunner runner, string program, params string[] arguments)
    {
        try
        {
            return runner.Query(program, arguments, new CancelToken());
        }
        catch (PlatformException error)
        {
            throw Failed(error);
        }
    }

    private static string? TryRead(string path)
    {
        try
        {
            return File.ReadAllText(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Mount points with system files that a snapshot of <c>/</c> leaves out. Without <c>/usr</c> a snapshot is worthless here.</summary>
    private static List<string> SeparateMounts(string root) =>
        (TryRead(Path.Combine(root, "proc/self/mounts")) ?? string.Empty)
            .Split('\n')
            .Select(line => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .Where(fields => fields.Length > 1 && SystemMounts.Contains(fields[1]))
            .Select(fields => fields[1])
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToList();

    /// <param name="found">What makes the provider ready, when it is.</param>
    /// <param name="missing">What is missing and how to set it up, when it is not.</param>
    private static ProviderStatus Status(RecoveryKind kind, string root, bool installed, string? found, string? missing)
    {
        var separate = SeparateMounts(root);
        var incomplete = separate.Find(point => point is "/usr" or "/var" or "/var/lib" or "/etc");
        var (ready, detail) = (found, incomplete) switch
        {
            ({ }, { } point) => (false,
                $"{point} is a separate file system, so a snapshot of / would not cover installed packages"),
            ({ } text, null) => (true, text),
            _ => (false, missing ?? string.Empty),
        };
        var limitations = new List<string>
        {
            "Files in your home directory are not part of a root snapshot in most setups",
        };
        if (separate.Count > 0)
        {
            limitations.Add($"Not covered, because they are separate file systems: {string.Join(", ", separate)}");
        }
        string[] steps = kind switch
        {
            RecoveryKind.Snapper =>
            [
                "Compare first: snapper -c root status <number>..0",
                "Undo the changes: sudo snapper -c root undochange <number>..0",
                "Or, with a bootable layout, return to the snapshot: sudo snapper rollback <number>, then restart",
            ],
            RecoveryKind.Timeshift =>
            [
                "Open Timeshift, select the snapshot and choose Restore",
                "Or run: sudo timeshift --restore --snapshot '<name>'",
            ],
            _ =>
            [
                "Start from another system or a live medium",
                "Replace the root subvolume with a writable snapshot of the saved one: btrfs subvolume snapshot",
            ],
        };
        return new ProviderStatus
        {
            Kind = kind,
            Installed = installed,
            Ready = ready,
            Detail = detail,
            Coverage = ready ? ["/"] : [],
            NeedsElevation = true,
            FreeSpace = Disk.FreeSpace(root),
            Limitations = limitations,
            RestoreSteps = steps,
        };
    }

    private static RecoveryPoint Point(RecoveryKind kind, string id, string description, long createdAt) => new()
    {
        Reference = new RecoveryRef(kind, id),
        Description = description,
        CreatedAt = createdAt,
        Coverage = ["/"],
    };

    /// <summary>Returns the point from a fresh listing, because only that proves that it exists.</summary>
    private static RecoveryPoint Verify(IRecoveryProvider provider, string id) =>
        provider.List().FirstOrDefault(point => point.Reference.Id == id)
        ?? throw new RecoveryException(RecoveryErrorKind.Unverified, $"snapshot {id} is not in the list of snapshots");

    /// <summary><c>2026-12-17 19:01:05</c> or <c>2026-12-17_19-01-05</c>, taken as local time without an offset.</summary>
    internal static long? ParseTime(string text)
    {
        var numbers = new List<long>();
        var start = -1;
        for (var i = 0; i <= text.Length; i++)
        {
            var digit = i < text.Length && char.IsAsciiDigit(text[i]);
            if (digit && start < 0)
            {
                start = i;
            }
            else if (!digit && start >= 0)
            {
                if (long.TryParse(text.AsSpan(start, i - start), NumberStyles.None, CultureInfo.InvariantCulture, out var number))
                {
                    numbers.Add(number);
                }
                start = -1;
            }
        }
        if (numbers.Count < 3 || Util.UnixFromDate(numbers[0], numbers[1], numbers[2]) is not { } midnight)
        {
            return null;
        }
        long Part(int index) => index < numbers.Count ? numbers[index] : 0;
        return midnight + Part(3) * 3600 + Part(4) * 60 + Part(5);
    }

    internal sealed class Snapper(string root, IRunner runner) : IRecoveryProvider
    {
        private const string NotSetUp = "Snapper has no configuration for the root file system. Create one with: "
            + "sudo snapper -c root create-config /";

        /// <summary>The configuration that covers <c>/</c>.</summary>
        private string? Configuration()
        {
            // The files are readable by root only on some systems; their names are enough to tell "not set up" apart.
            var directory = Path.Combine(root, "etc/snapper/configs");
            return Fs.ChildNames(directory).Order(StringComparer.Ordinal).FirstOrDefault(name =>
                TryRead(Path.Combine(directory, name)) is { } text
                    ? text.Split('\n').Any(line => line.Trim() is var trimmed
                        && trimmed.StartsWith("SUBVOLUME=", StringComparison.Ordinal)
                        && trimmed["SUBVOLUME=".Length..].Trim('"') == "/")
                    : name == "root");
        }

        public ProviderStatus Status()
        {
            var installed = runner.Exists("snapper");
            var configuration = installed ? Configuration() : null;
            return LinuxRecovery.Status(
                RecoveryKind.Snapper,
                root,
                installed,
                configuration is null ? null : $"Uses the Snapper configuration \"{configuration}\"",
                installed ? NotSetUp : "Snapper is not installed. It needs a Btrfs or thin LVM root file system");
        }

        public RecoveryPoint Create(string description)
        {
            var configuration = Configuration() ?? throw new RecoveryException(RecoveryErrorKind.NotConfigured, NotSetUp);
            var output = Query(
                runner, "snapper", "-c", configuration, "create", "--type", "single", "--cleanup-algorithm", "number",
                "--print-number", "--description", description);
            var number = output.Stdout.Trim();
            if (!output.Success || number.Length == 0 || !number.All(char.IsAsciiDigit))
            {
                throw new RecoveryException(RecoveryErrorKind.Failed, output.ErrorLine());
            }
            return Verify(this, number) with { CreatedAt = Util.UnixNow() };
        }

        public IReadOnlyList<RecoveryPoint> List()
        {
            var configuration = Configuration() ?? throw new RecoveryException(RecoveryErrorKind.NotConfigured, NotSetUp);
            var output = Query(
                runner, "snapper", "--csvout", "--separator", "\t", "--iso", "-c", configuration, "list", "--columns",
                "number,date,description");
            if (!output.Success)
            {
                throw new RecoveryException(RecoveryErrorKind.Failed, output.ErrorLine());
            }
            var points = new List<RecoveryPoint>();
            foreach (var line in output.Stdout.Split('\n').Skip(1))
            {
                var fields = line.Split('\t', 3);
                // Number 0 is the running system, not a snapshot.
                if (fields.Length >= 2 && fields[0] is { Length: > 0 } id and not "0")
                {
                    var description = fields.Length > 2 ? fields[2].Trim('"') : string.Empty;
                    points.Add(Point(RecoveryKind.Snapper, id, description, ParseTime(fields[1]) ?? 0));
                }
            }
            return points;
        }
    }

    internal sealed class Timeshift(string root, IRunner runner) : IRecoveryProvider
    {
        public ProviderStatus Status()
        {
            var installed = runner.Exists("timeshift");
            string? found = null;
            var missing = "Timeshift is installed but has no backup device. Open Timeshift once and finish its setup";
            if (!installed)
            {
                missing = "Timeshift is not installed. It works on every file system";
            }
            else
            {
                try
                {
                    using var json = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "etc/timeshift/timeshift.json")));
                    string? Text(string name) =>
                        json.RootElement.ValueKind == JsonValueKind.Object
                        && json.RootElement.TryGetProperty(name, out var value)
                        && value.ValueKind == JsonValueKind.String
                            ? value.GetString()
                            : null;
                    if (Text("backup_device_uuid") is { Length: > 0 })
                    {
                        found = $"Uses the existing Timeshift setup ({(Text("btrfs_mode") == "true" ? "Btrfs" : "rsync")})";
                    }
                }
                catch (UnauthorizedAccessException)
                {
                    missing = "The Timeshift configuration is not readable, so it cannot be checked";
                }
                catch (Exception error) when (error is IOException or JsonException)
                {
                }
            }
            return LinuxRecovery.Status(RecoveryKind.Timeshift, root, installed, found, missing);
        }

        public RecoveryPoint Create(string description)
        {
            var before = List();
            // A first rsync snapshot copies the whole system, so this is not limited in time.
            var last = string.Empty;
            int? code;
            try
            {
                code = runner.Run("timeshift", ["--create", "--scripted", "--comments", description], line => last = line);
            }
            catch (PlatformException error)
            {
                throw Failed(error);
            }
            if (code != 0)
            {
                throw new RecoveryException(RecoveryErrorKind.Failed, last);
            }
            var created = List().LastOrDefault(point => before.All(old => old.Reference != point.Reference));
            return created is null
                ? throw new RecoveryException(RecoveryErrorKind.Unverified, "Timeshift finished, but lists no new snapshot")
                : created with { CreatedAt = Util.UnixNow() };
        }

        public IReadOnlyList<RecoveryPoint> List()
        {
            var output = Query(runner, "timeshift", "--list", "--scripted");
            if (!output.Success)
            {
                throw new RecoveryException(RecoveryErrorKind.Failed, output.ErrorLine());
            }
            // "0    >  2026-12-17_19-01-05  O  Removexa: before removing VLC"
            var points = new List<RecoveryPoint>();
            foreach (var line in output.Stdout.Split('\n'))
            {
                var fields = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                var index = Array.FindIndex(fields, field => field.Length == 19 && field[10] == '_');
                if (index >= 0 && ParseTime(fields[index]) is { } time)
                {
                    var description = string.Join(' ', fields.Skip(index + 1).SkipWhile(tag => tag.Length == 1));
                    points.Add(Point(RecoveryKind.Timeshift, fields[index], description, time));
                }
            }
            return points;
        }
    }

    internal sealed partial class Btrfs(string root, IRunner runner) : IRecoveryProvider
    {
        private const long BtrfsMagic = 0x9123_683e;

        /// <summary>The first inode of every Btrfs subvolume.</summary>
        private const ulong SubvolumeRoot = 256;

        [LibraryImport("libc", EntryPoint = "statfs", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
        private static unsafe partial int StatFs(string path, byte* buffer);

        private static unsafe bool IsBtrfs(string path)
        {
            // The type of the file system is the first field, and a machine word wide, on every architecture.
            var buffer = stackalloc byte[256];
            return StatFs(path, buffer) == 0
                && (nint.Size == 8 ? *(long*)buffer : *(int*)buffer) == BtrfsMagic;
        }

        /// <summary>The snapshot directory. Throws with the reason when plain snapshots are not set up.</summary>
        private string Check()
        {
            RecoveryException NotConfigured(string text) => new(RecoveryErrorKind.NotConfigured, text);

            var text = TryRead(Path.Combine(root, Config)) ?? throw NotConfigured(
                $"Not configured. To allow plain Btrfs snapshots, add \"btrfs_snapshot_dir = /.snapshots\" to /{Config}");
            var value = text.Split('\n')
                .Select(line => line.Split('=', 2))
                .FirstOrDefault(pair => pair.Length == 2 && pair[0].Trim() == "btrfs_snapshot_dir")
                ?? throw NotConfigured($"/{Config} has no btrfs_snapshot_dir");
            var directory = value[1].Trim();
            if (!directory.StartsWith('/') || !Directory.Exists(directory))
            {
                throw NotConfigured($"{directory} from /{Config} is not an existing directory");
            }
            if (!IsBtrfs(root) || Fs.TryStat(root)?.Inode != SubvolumeRoot)
            {
                throw NotConfigured("The root file system is not a Btrfs subvolume");
            }
            return IsBtrfs(directory) ? directory : throw NotConfigured($"{directory} is not on Btrfs");
        }

        public ProviderStatus Status()
        {
            var installed = runner.Exists("btrfs");
            string? found = null;
            var missing = "The Btrfs tools are not installed";
            if (installed)
            {
                try
                {
                    found = $"Read-only snapshots of / in {Check()}";
                }
                catch (RecoveryException error)
                {
                    missing = error.Detail;
                }
            }
            return LinuxRecovery.Status(RecoveryKind.Btrfs, root, installed, found, missing);
        }

        public RecoveryPoint Create(string description)
        {
            var directory = Check();
            var name = $"removexa-{Util.NewId()}";
            var output = Query(runner, "btrfs", "subvolume", "snapshot", "-r", root, Path.Combine(directory, name));
            return output.Success
                ? Verify(this, name)
                : throw new RecoveryException(RecoveryErrorKind.Failed, output.ErrorLine());
        }

        public IReadOnlyList<RecoveryPoint> List()
        {
            var directory = Check();
            var points = new List<RecoveryPoint>();
            foreach (var name in Fs.ChildNames(directory))
            {
                if (!name.StartsWith("removexa-", StringComparison.Ordinal)
                    || !long.TryParse(name["removexa-".Length..].Split('-')[0], NumberStyles.None, CultureInfo.InvariantCulture, out var time))
                {
                    continue;
                }
                // An ordinary directory with this name is not a snapshot.
                try
                {
                    if (runner.Query("btrfs", ["subvolume", "show", Path.Combine(directory, name)], new CancelToken()).Success)
                    {
                        points.Add(Point(RecoveryKind.Btrfs, name, "Removexa", time));
                    }
                }
                catch (PlatformException)
                {
                }
            }
            return points.OrderBy(point => point.CreatedAt).ToList();
        }
    }
}
