// One local log file. Nothing is ever sent anywhere.

using System.Globalization;
using System.Text;
using Removexa.Core;

namespace Removexa.App;

public static class Logging
{
    private const long MaxBytes = 2_000_000;

    private static readonly object Gate = new();
    private static FileStream? _file;
    private static volatile bool _verbose;

    public static void SetVerbose(bool verbose) => _verbose = verbose;

    internal static bool IsEnabled(LogLevel level, bool verbose) => level >= (verbose ? LogLevel.Debug : LogLevel.Info);

    public static void Start(string directory)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "removexa.log");
        Rotate(path);
        _file = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete, 4096);
        Log.Sink = Write;
    }

    private static void Write(LogLevel level, string message)
    {
        if (!IsEnabled(level, _verbose))
        {
            return;
        }
        var line = string.Create(
            CultureInfo.InvariantCulture,
            $"{DateTimeOffset.UtcNow:yyyy-MM-ddTHH:mm:ss.fffZ} {level.ToString().ToUpperInvariant(),-5} {message.ReplaceLineEndings(" ")}\n");
        lock (Gate)
        {
            try
            {
                _file?.Write(Encoding.UTF8.GetBytes(line));
                _file?.Flush();
            }
            catch (Exception error) when (error is IOException or ObjectDisposedException)
            {
            }
        }
    }

    /// <summary>Keeps the previous file, so the log never takes more than twice the limit.</summary>
    internal static void Rotate(string path)
    {
        var file = new FileInfo(path);
        if (file.Exists && file.Length > MaxBytes)
        {
            File.Move(path, Path.ChangeExtension(path, "old.log"), overwrite: true);
        }
    }
}
