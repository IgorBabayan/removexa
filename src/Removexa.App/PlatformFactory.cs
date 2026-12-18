// The only place that knows which platform project is used.

using Removexa.Core;
using Removexa.Linux;
using Removexa.Platform;
using Removexa.Quarantine;
using Removexa.Scanner;
using Removexa.Windows;

namespace Removexa.App;

public static class PlatformFactory
{
    public static IElevated Elevated(Dirs dirs) =>
        OperatingSystem.IsWindows() ? new UacHelper(dirs.ProgramFiles)
        : OperatingSystem.IsLinux() ? new PolkitHelper()
        : throw new PlatformNotSupportedException();

    public static IReadOnlyList<IRecoveryProvider> RecoveryProviders(Dirs dirs) =>
        OperatingSystem.IsWindows() ? [new SystemRestore(dirs)]
        : OperatingSystem.IsLinux() ? LinuxRecovery.Providers(dirs.SystemRoot, new SystemRunner())
        : throw new PlatformNotSupportedException();

    public static IPlatform Create(Dirs dirs, IElevated elevated, QuarantineManager quarantine, ScanOptionsHolder scanOptions) =>
        OperatingSystem.IsWindows() ? new WindowsPlatform(dirs, elevated, scanOptions)
        : OperatingSystem.IsLinux() ? new LinuxPlatform(dirs, new SystemRunner(), elevated, quarantine, scanOptions)
        : throw new PlatformNotSupportedException();
}
