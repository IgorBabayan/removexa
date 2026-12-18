using Removexa.Scanner;

namespace Removexa.Tests;

/// <summary>A directory that is deleted after the test. Its path has no links in it, like the real base directories.</summary>
public sealed class TempDir : IDisposable
{
    public string Root { get; } = Removexa.Platform.Dirs.Canonical(Directory.CreateTempSubdirectory("removexa-test-").FullName);

    public string Path(string relative) => System.IO.Path.Combine(Root, relative);

    /// <summary>Writes a file with 100 bytes, and the directories above it.</summary>
    public string Write(string relative, string? text = null)
    {
        var path = Path(relative);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        if (text is null)
        {
            File.WriteAllBytes(path, new byte[100]);
        }
        else
        {
            File.WriteAllText(path, text);
        }
        return path;
    }

    public string Dir(string relative)
    {
        var path = Path(relative);
        Directory.CreateDirectory(path);
        return path;
    }

    /// <summary>A home directory at <c>home/me</c> and a system root at the top.</summary>
    public Dirs Dirs(string home = "home/me", string systemRoot = "")
    {
        var user = Path(home);
        var root = systemRoot.Length == 0 ? Root : Path(systemRoot);
        return new Dirs
        {
            Home = user,
            Config = System.IO.Path.Combine(user, ".config"),
            Data = System.IO.Path.Combine(user, ".local/share"),
            Cache = System.IO.Path.Combine(user, ".cache"),
            State = System.IO.Path.Combine(user, ".local/state"),
            SystemRoot = root,
            ProgramData = System.IO.Path.Combine(root, "var/lib"),
        };
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }
}

public static class Samples
{
    public static readonly Dirs UnixDirs = new()
    {
        Home = "/home/me",
        Config = "/home/me/.config",
        Data = "/home/me/.local/share",
        Cache = "/home/me/.cache",
        State = "/home/me/.local/state",
        SystemRoot = "/",
        ProgramData = "/var/lib",
    };

    public static Application App(string id, PackageSource source = PackageSource.Snap, Scope scope = Scope.System) =>
        new(source, scope, id, id);

    public static Leftover Leftover(uint id, AppId app, Confidence confidence) => new()
    {
        Id = id,
        App = app,
        Location = new Location.OnDisk($"/tmp/leftover-{id}"),
        Category = Category.Cache,
        Confidence = confidence,
        Evidence = ["test"],
        Size = 10,
        Risk = Risk.Low,
        Exclusive = true,
    };

    public static Leftover PathLeftover(uint id, string path, bool needsElevation = false) => new()
    {
        Id = id,
        App = AppId.Create(PackageSource.Snap, Scope.User, "x"),
        Location = new Location.OnDisk(path),
        Category = Category.Cache,
        Confidence = Confidence.High,
        Risk = Risk.Low,
        Exclusive = true,
        NeedsElevation = needsElevation,
        Stamp = Fs.TryStat(path)?.Stamp,
    };

    public sealed class NoOwner : IOwnership
    {
        public string? Owner(string path) => null;
    }
}

/// <summary>Skips a test on the other operating system.</summary>
public sealed class LinuxFactAttribute : FactAttribute
{
    public LinuxFactAttribute([System.Runtime.CompilerServices.CallerFilePath] string? file = null,
        [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
        : base(file, line)
    {
        if (!OperatingSystem.IsLinux())
        {
            Skip = "Runs on Linux only";
        }
    }
}

public sealed class WindowsFactAttribute : FactAttribute
{
    public WindowsFactAttribute([System.Runtime.CompilerServices.CallerFilePath] string? file = null,
        [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
        : base(file, line)
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip = "Runs on Windows only";
        }
    }
}
