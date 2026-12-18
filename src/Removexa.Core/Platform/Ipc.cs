// Protocol between the unprivileged application and the privileged helper: one JSON request, then JSON lines back.
// There is deliberately no request that runs an arbitrary command or touches an arbitrary path, and the helper
// validates every field again.

using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Removexa.Core;

namespace Removexa.Platform;

public sealed record Envelope(uint Protocol, Request Request);

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(CreateRecoveryPoint), "create_recovery_point")]
[JsonDerivedType(typeof(ListRecoveryPoints), "list_recovery_points")]
[JsonDerivedType(typeof(RemovePackage), "remove_package")]
[JsonDerivedType(typeof(Quarantine), "quarantine")]
[JsonDerivedType(typeof(Restore), "restore")]
[JsonDerivedType(typeof(Purge), "purge")]
public abstract record Request
{
    public sealed record CreateRecoveryPoint(RecoveryKind Recovery, string Description) : Request;

    public sealed record ListRecoveryPoints(RecoveryKind Recovery) : Request;

    public sealed record RemovePackage(UninstallMethod Method, IReadOnlyList<string> Confirmed, RecoveryRef Recovery)
        : Request;

    public sealed record Quarantine(string Session, AppId App, string AppName, IReadOnlyList<Leftover> Items)
        : Request;

    public sealed record Restore(string Session, uint Item, bool Overwrite) : Request;

    public sealed record Purge(string Session, uint Item) : Request;
}

/// <summary>A quarantined object, as listed to the user.</summary>
public sealed record QuarantineEntry
{
    public required string Session { get; init; }
    public uint Item { get; init; }
    public AppId App { get; init; }
    public string AppName { get; init; } = string.Empty;
    public required Location Origin { get; init; }
    public long Size { get; init; }

    /// <summary>Unix time in seconds.</summary>
    public long StoredAt { get; init; }

    /// <summary>Held by the helper in the protected system quarantine.</summary>
    public bool System { get; init; }

    /// <summary>Directory with the backup.</summary>
    public string Backup { get; init; } = string.Empty;
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(Output), "output")]
[JsonDerivedType(typeof(Item), "item")]
[JsonDerivedType(typeof(Done), "done")]
public abstract record HelperEvent
{
    public sealed record Output(string Line) : HelperEvent;

    public sealed record Item(CleanupOutcome Outcome, QuarantineEntry? Entry) : HelperEvent;

    /// <summary>The last message. Exactly one of the two is set.</summary>
    public sealed record Done(Reply? Reply, Failure? Failure) : HelperEvent;
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(Point), "recovery_point")]
[JsonDerivedType(typeof(Points), "recovery_points")]
[JsonDerivedType(typeof(Uninstalled), "uninstalled")]
[JsonDerivedType(typeof(Finished), "done")]
public abstract record Reply
{
    public sealed record Point(RecoveryPoint Value) : Reply;

    public sealed record Points(IReadOnlyList<RecoveryPoint> Values) : Reply;

    public sealed record Uninstalled(int? ExitCode, bool RebootRequired) : Reply;

    public sealed record Finished : Reply;

    public UninstallReport IntoReport() => this is Uninstalled uninstalled
        ? new UninstallReport(uninstalled.ExitCode, uninstalled.RebootRequired)
        : throw PlatformException.Other("The helper sent an unexpected reply");
}

public enum FailureKind
{
    Denied,
    Locked,
    PlanChanged,
    Throttled,
    NoSpace,
    Unverified,

    /// <summary>Restoring would replace something that exists.</summary>
    Conflict,
    Refused,
    Other,
}

/// <summary>Errors that keep their meaning across the process boundary.</summary>
public sealed record Failure(FailureKind Kind, string Text = "", RecoveryPoint? Existing = null)
{
    public static Failure Refused(string text) => new(FailureKind.Refused, text);

    public static Failure Other(string text) => new(FailureKind.Other, text);

    public static Failure Conflict(string text) => new(FailureKind.Conflict, text);

    public static Failure Unverified(string text) => new(FailureKind.Unverified, text);

    public static Failure From(PlatformException error) => error.Kind switch
    {
        PlatformErrorKind.Locked => new Failure(FailureKind.Locked, error.Detail),
        PlatformErrorKind.PlanChanged => new Failure(FailureKind.PlanChanged, error.Detail),
        PlatformErrorKind.Denied => new Failure(FailureKind.Denied),
        _ => Other(error.Message),
    };

    public static Failure From(RecoveryException error) => error.Kind switch
    {
        RecoveryErrorKind.Throttled => new Failure(FailureKind.Throttled, Existing: error.Existing),
        RecoveryErrorKind.NoSpace => new Failure(FailureKind.NoSpace, error.Detail),
        RecoveryErrorKind.Unverified => new Failure(FailureKind.Unverified, error.Detail),
        RecoveryErrorKind.Denied => new Failure(FailureKind.Denied),
        _ => Other(error.Message),
    };

    public PlatformException ToPlatform() => Kind switch
    {
        FailureKind.Locked => new PlatformException(PlatformErrorKind.Locked, Text),
        FailureKind.PlanChanged => new PlatformException(PlatformErrorKind.PlanChanged, Text),
        FailureKind.Denied => new PlatformException(PlatformErrorKind.Denied),
        _ => PlatformException.Other(ToString()),
    };

    public RecoveryException ToRecovery() => Kind switch
    {
        FailureKind.Throttled => new RecoveryException(RecoveryErrorKind.Throttled, existing: Existing),
        FailureKind.NoSpace => new RecoveryException(RecoveryErrorKind.NoSpace, Text),
        FailureKind.Unverified => new RecoveryException(RecoveryErrorKind.Unverified, Text),
        FailureKind.Denied => new RecoveryException(RecoveryErrorKind.Denied),
        _ => new RecoveryException(RecoveryErrorKind.Failed, ToString()),
    };

    public override string ToString() => Kind switch
    {
        FailureKind.Denied => "The administrator request was declined",
        FailureKind.Locked => $"The package manager is busy: {Text}",
        FailureKind.PlanChanged => $"The proposed change is different from the one you confirmed: {Text}",
        FailureKind.Throttled => "The system created no new recovery point",
        FailureKind.NoSpace => $"Not enough free space: {Text}",
        FailureKind.Refused => $"The helper refused the request: {Text}",
        _ => Text,
    };
}

public sealed class FailureException(Failure failure) : Exception(failure.ToString())
{
    public Failure Failure { get; } = failure;

    public FailureException(FailureKind kind, string text = "")
        : this(new Failure(kind, text))
    {
    }
}

/// <summary>Runs one privileged request.</summary>
public interface IElevated
{
    /// <summary>Why elevation cannot work here, for example in a portable copy without an installed helper. <c>null</c> when it can.</summary>
    string? Unavailable();

    /// <summary>Throws <see cref="FailureException"/> when the request was refused or failed.</summary>
    Reply Call(Request request, Action<HelperEvent> onEvent);
}

public static class Ipc
{
    /// <summary>Both sides ship together; a mismatch means a broken installation.</summary>
    public const uint Protocol = 1;

    private const int MaxMessage = 16 * 1024 * 1024;

    public static void Write<T>(Stream output, T message, JsonTypeInfo<T> type)
    {
        var line = new MemoryStream();
        JsonSerializer.Serialize(line, message, type);
        line.WriteByte((byte)'\n');
        output.Write(line.GetBuffer(), 0, (int)line.Length);
        output.Flush();
    }

    /// <summary>Reads events until the helper is done.</summary>
    public static Reply ReadReply(MessageReader input, Action<HelperEvent> onEvent)
    {
        while (true)
        {
            HelperEvent? message;
            try
            {
                message = input.Read(CoreJson.Default.HelperEvent);
            }
            catch (IOException error)
            {
                throw new FailureException(FailureKind.Other, $"The connection to the helper failed: {error.Message}");
            }
            switch (message)
            {
                case HelperEvent.Done { Reply: { } reply }:
                    return reply;
                case HelperEvent.Done done:
                    throw new FailureException(done.Failure ?? Failure.Other("The helper sent an empty answer"));
                case null:
                    throw new FailureException(FailureKind.Other, "The helper ended without an answer");
                default:
                    onEvent(message);
                    break;
            }
        }
    }
}

/// <summary>Reads JSON lines. Oversized messages are an error, not an allocation.</summary>
public sealed class MessageReader(Stream input, int limit = 16 * 1024 * 1024)
{
    private readonly byte[] _buffer = new byte[1 << 16];
    private int _start;
    private int _end;

    /// <summary><c>null</c> at the end of the stream. Anything that is not a valid message is an <see cref="IOException"/>.</summary>
    public T? Read<T>(JsonTypeInfo<T> type)
        where T : class
    {
        var line = new MemoryStream();
        while (true)
        {
            if (_start == _end)
            {
                (_start, _end) = (0, input.Read(_buffer, 0, _buffer.Length));
                if (_end <= 0)
                {
                    _end = 0;
                    if (line.Length == 0)
                    {
                        return null;
                    }
                    break;
                }
            }
            var available = _buffer.AsSpan(_start, _end - _start);
            var newline = available.IndexOf((byte)'\n');
            var take = newline < 0 ? available.Length : newline;
            if (line.Length + take > limit)
            {
                throw new IOException("message is too large");
            }
            line.Write(available[..take]);
            _start += take;
            if (newline >= 0)
            {
                _start++;
                break;
            }
        }
        try
        {
            return JsonSerializer.Deserialize(line.GetBuffer().AsSpan(0, (int)line.Length), type)
                ?? throw new IOException("an empty message");
        }
        catch (Exception error) when (error is JsonException or NotSupportedException)
        {
            throw new IOException($"invalid message: {error.Message}", error);
        }
    }
}
