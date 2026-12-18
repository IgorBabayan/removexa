// System Restore. Creating a point needs administrator rights, so `SystemRestore.Create` runs in the helper.

using System.Globalization;
using Removexa.Core;
using Removexa.Platform;
using Removexa.Quarantine;

namespace Removexa.Windows;

public sealed class SystemRestore(Dirs dirs) : IRecoveryProvider
{
    private const string Settings = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore";
    private const string PolicyKey = @"SOFTWARE\Policies\Microsoft\Windows NT\SystemRestore";

    private const string ListScript =
        "Get-ComputerRestorePoint | ForEach-Object { \"$($_.SequenceNumber)`t$($_.CreationTime)`t$($_.Description)\" }";

    private const string CreateScript =
        "Checkpoint-Computer -Description $env:REMOVEXA_DESCRIPTION -RestorePointType APPLICATION_UNINSTALL "
        + "-WarningAction SilentlyContinue";

    private static int? Setting(string key, string name)
    {
        using var opened = RegistryStore.Open(new RegistryPath(Hive.LocalMachine, key, false));
        return opened?.GetValue(name) as int?;
    }

    /// <summary>What makes System Restore ready, or what has to be done first.</summary>
    internal static (bool Ready, string Detail) Readiness(int? disabledByPolicy, int? protection) =>
        disabledByPolicy == 1
            ? (false, "Your organization turned System Restore off by policy")
            : protection is null or 0
                ? (false, "System Protection is off. Turn it on for the system drive: Start > \"Create a restore point\" > Configure")
                : (true, "System Protection is on");

    public ProviderStatus Status()
    {
        var (ready, detail) = Readiness(Setting(PolicyKey, "DisableSR"), Setting(Settings, "RPSessionInterval"));
        return new ProviderStatus
        {
            Kind = RecoveryKind.SystemRestore,
            Installed = true,
            Ready = ready,
            Coverage = ready ? [dirs.SystemRoot] : [],
            Detail = detail,
            NeedsElevation = true,
            FreeSpace = Disk.FreeSpace(dirs.SystemRoot),
            Limitations =
            [
                "System Restore covers programs, drivers and the registry. Personal files are not included",
                "Microsoft Store applications are restored only in part",
                "Windows creates at most one restore point in 24 hours by default",
            ],
            RestoreSteps =
            [
                "Start > \"Create a restore point\" > System Restore",
                "Choose the restore point by its name and follow the wizard. Windows restarts",
            ],
        };
    }

    public RecoveryPoint Create(string description)
    {
        static long Number(RecoveryPoint point) =>
            long.TryParse(point.Reference.Id, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : 0;

        var newest = List().Select(Number).DefaultIfEmpty(0).Max();
        CommandOutput output;
        try
        {
            // A restore point copies changed system files, which can take a few minutes.
            output = PowerShell.Run(CreateScript, TimeSpan.FromMinutes(15), ("REMOVEXA_DESCRIPTION", description));
        }
        catch (PlatformException error)
        {
            throw new RecoveryException(RecoveryErrorKind.Failed, $"System Restore: {error.Message}");
        }
        if (!output.Success)
        {
            throw Classify(output.Stderr.Length > 0 ? output.Stderr : output.Stdout);
        }
        var points = List();
        // When Windows skips a point because of its time limit, it still reports success. Only a new number in the
        // list is proof.
        return points.FirstOrDefault(point => Number(point) > newest && point.Description == description)
            ?? throw new RecoveryException(
                RecoveryErrorKind.Throttled, existing: points.OrderByDescending(point => point.CreatedAt).FirstOrDefault());
    }

    internal static RecoveryException Classify(string error)
    {
        var line = error.Split('\n').Select(text => text.Trim()).FirstOrDefault(text => text.Length > 0) ?? "unknown error";
        return error.Contains("disabled", StringComparison.OrdinalIgnoreCase)
            ? new RecoveryException(RecoveryErrorKind.NotConfigured, "System Protection is off for the system drive")
            : error.Contains("disk", StringComparison.OrdinalIgnoreCase) && error.Contains("full", StringComparison.OrdinalIgnoreCase)
                ? new RecoveryException(RecoveryErrorKind.NoSpace, "System Restore has no room left for another point")
                : new RecoveryException(RecoveryErrorKind.Failed, $"System Restore: {line}");
    }

    public IReadOnlyList<RecoveryPoint> List()
    {
        CommandOutput output;
        try
        {
            output = PowerShell.Run(ListScript, TimeSpan.FromMinutes(2));
        }
        catch (PlatformException error)
        {
            throw new RecoveryException(RecoveryErrorKind.Failed, $"System Restore: {error.Message}");
        }
        return output.Success
            ? ParseList(output.Stdout)
            : throw new RecoveryException(RecoveryErrorKind.Failed, $"System Restore: {output.ErrorLine()}");
    }

    /// <summary>Lines of <c>number, time, description</c>, separated by tabs.</summary>
    internal static List<RecoveryPoint> ParseList(string text)
    {
        var points = new List<RecoveryPoint>();
        foreach (var line in text.Split('\n'))
        {
            var fields = line.TrimEnd('\r').Split('\t', 3);
            if (fields.Length == 3 && fields[0].Length > 0 && fields[0].All(char.IsAsciiDigit))
            {
                points.Add(new RecoveryPoint
                {
                    Reference = new RecoveryRef(RecoveryKind.SystemRestore, fields[0]),
                    Description = fields[2],
                    CreatedAt = ParseCimTime(fields[1]) ?? Util.UnixNow(),
                });
            }
        }
        return points;
    }

    /// <summary><c>yyyymmddHHMMSS.mmmmmm+UUU</c>, with the UTC offset in minutes. System Restore always writes UTC.</summary>
    internal static long? ParseCimTime(string text)
    {
        long? Number(int start, int length) =>
            text.Length >= start + length
            && long.TryParse(text.AsSpan(start, length), NumberStyles.None, CultureInfo.InvariantCulture, out var value)
                ? value
                : null;

        if (Number(0, 4) is not { } year || Number(4, 2) is not { } month || Number(6, 2) is not { } day
            || Util.UnixFromDate(year, month, day) is not { } midnight
            || Number(8, 2) is not { } hours || Number(10, 2) is not { } minutes || Number(12, 2) is not { } seconds)
        {
            return null;
        }
        var offset = text.Length > 21
            && long.TryParse(text.AsSpan(21), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value)
                ? value
                : 0;
        return midnight + hours * 3600 + minutes * 60 + seconds - offset * 60;
    }
}
