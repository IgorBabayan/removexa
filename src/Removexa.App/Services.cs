using Avalonia.Media;
using Removexa.Core;
using Removexa.Platform;
using Removexa.Quarantine;
using Removexa.Recovery;
using Removexa.Scanner;

namespace Removexa.App;

/// <summary>What the program wires together for the interface.</summary>
public sealed class Services
{
    public required Engine Engine { get; init; }
    public required RecoveryService Recovery { get; init; }
    public required QuarantineManager Quarantine { get; init; }
    public required Storage.Storage Storage { get; init; }
    public required IUpdater Updater { get; init; }
    public required ScanOptionsHolder ScanOptions { get; init; }
    public required Dirs Dirs { get; init; }

    /// <summary><c>Windows 11</c>, <c>Arch Linux</c>.</summary>
    public required string Host { get; init; }

    public required string Version { get; init; }
    public required string Logs { get; init; }
    public Action<bool> SetVerbose { get; init; } = static _ => { };

    /// <summary>When the process started, as <see cref="System.Diagnostics.Stopwatch.GetTimestamp"/> counts.</summary>
    public long Started { get; init; }

    public IShell Shell { get; set; } = new NoShell();
    public IIconSource Icons { get; set; } = new NoIcons();
}

/// <summary>What only the desktop can do: other programs, dialogs of the system and the clipboard.</summary>
public interface IShell
{
    /// <summary>Opens a folder, or shows a file in the file manager.</summary>
    void Reveal(string path);

    void OpenUrl(string url);

    Task<IReadOnlyList<string>> PickFolders(string title, bool multiple);

    Task<string?> PickSaveFile(string suggestedName);

    Task Copy(string text);

    /// <summary>Starts a program of the system. Throws <see cref="IOException"/> when it cannot.</summary>
    void Start(string program);
}

public sealed class NoShell : IShell
{
    public void Reveal(string path)
    {
    }

    public void OpenUrl(string url)
    {
    }

    public Task<IReadOnlyList<string>> PickFolders(string title, bool multiple) => Task.FromResult<IReadOnlyList<string>>([]);

    public Task<string?> PickSaveFile(string suggestedName) => Task.FromResult<string?>(null);

    public Task Copy(string text) => Task.CompletedTask;

    public void Start(string program)
    {
    }
}

/// <summary>Decoded icons of applications. Loading happens in the background; <see cref="Loaded"/> says when one is there.</summary>
public interface IIconSource
{
    /// <summary>The icon when it is decoded already. The first call for an application starts loading it.</summary>
    IImage? Get(Application app);

    event Action<AppId>? Loaded;

    /// <summary>How many decoded icons are kept.</summary>
    void SetCapacity(int capacity);

    /// <summary>Forgets everything that is not one of these applications.</summary>
    void Retain(IReadOnlySet<AppId> known);
}

public sealed class NoIcons : IIconSource
{
    public IImage? Get(Application app) => null;

#pragma warning disable CS0067 // Nothing is ever loaded here.
    public event Action<AppId>? Loaded;
#pragma warning restore CS0067

    public void SetCapacity(int capacity)
    {
    }

    public void Retain(IReadOnlySet<AppId> known)
    {
    }
}
