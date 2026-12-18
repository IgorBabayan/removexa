namespace Removexa.Core;

public enum LogLevel
{
    Debug,
    Info,
    Warn,
    Error,
}

/// <summary>
/// The one log of the process. The libraries only call it; the program decides where the lines go. Nothing is ever
/// sent anywhere.
/// </summary>
public static class Log
{
    /// <summary>Set once at start. Without it, messages are dropped.</summary>
    public static Action<LogLevel, string>? Sink { get; set; }

    public static void Debug(string message) => Sink?.Invoke(LogLevel.Debug, message);

    public static void Info(string message) => Sink?.Invoke(LogLevel.Info, message);

    public static void Warn(string message) => Sink?.Invoke(LogLevel.Warn, message);

    public static void Error(string message) => Sink?.Invoke(LogLevel.Error, message);
}
