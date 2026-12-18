using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;

namespace Removexa.App;

/// <summary>Other programs, dialogs of the system and the clipboard, through the main window.</summary>
public sealed class DesktopShell(TopLevel window) : IShell
{
    public void Reveal(string path) => _ = RevealAsync(path);

    private async Task RevealAsync(string path)
    {
        try
        {
            // A file is shown in its folder; opening it could run it.
            var folder = Directory.Exists(path) ? path : Path.GetDirectoryName(path);
            if (folder is not null && Directory.Exists(folder))
            {
                await window.Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(folder)).ConfigureAwait(true);
            }
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Core.Log.Warn($"the folder could not be opened: {error.Message}");
        }
    }

    public void OpenUrl(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps)
        {
            _ = window.Launcher.LaunchUriAsync(uri);
        }
    }

    public async Task<IReadOnlyList<string>> PickFolders(string title, bool multiple)
    {
        var folders = await window.StorageProvider
            .OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = multiple })
            .ConfigureAwait(true);
        return folders.Select(folder => folder.TryGetLocalPath()).OfType<string>().ToList();
    }

    public async Task<string?> PickSaveFile(string suggestedName)
    {
        var file = await window.StorageProvider
            .SaveFilePickerAsync(new FilePickerSaveOptions { SuggestedFileName = suggestedName, DefaultExtension = "txt" })
            .ConfigureAwait(true);
        return file?.TryGetLocalPath();
    }

    public Task Copy(string text) => window.Clipboard?.SetTextAsync(text) ?? Task.CompletedTask;

    public void Start(string program)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(program) { UseShellExecute = false });
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            throw new IOException(error.Message, error);
        }
    }
}
