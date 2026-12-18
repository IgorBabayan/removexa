// The privileged helper. It reads one request, checks every part of it against its own view of the system, performs
// it and exits. It trusts nothing that the application sent, because any program of the user can start it and ask
// for authorization.

using Removexa.Core;
using Removexa.Platform;

namespace Removexa.Helper;

internal static class Program
{
    private static int Main(string[] arguments)
    {
        Stream input;
        Stream output;
        HelperSystem system;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                (input, output) = WindowsSystem.Connect(arguments);
                system = WindowsSystem.Create();
            }
            else if (OperatingSystem.IsLinux())
            {
                (input, output) = LinuxSystem.Connect(arguments);
                system = LinuxSystem.Create();
            }
            else
            {
                throw new InvalidOperationException("this system is not supported");
            }
        }
        catch (InvalidOperationException error)
        {
            Console.Error.WriteLine($"removexa-helper: {error.Message}");
            return 2;
        }

        void Send(HelperEvent message)
        {
            // The operation goes on when the application is gone; stopping a package manager halfway is worse.
            try
            {
                Ipc.Write(output, message, CoreJson.Default.HelperEvent);
            }
            catch (Exception error) when (error is IOException or ObjectDisposedException)
            {
            }
        }

        HelperEvent.Done result;
        try
        {
            var envelope = new MessageReader(input).Read(CoreJson.Default.Envelope);
            result = envelope switch
            {
                null => Refused("no request"),
                { Protocol: not Ipc.Protocol } => Refused("the helper belongs to another version of Removexa"),
                _ => new HelperEvent.Done(new Handler(system).Handle(envelope.Request, Send), null),
            };
        }
        catch (IOException error)
        {
            result = Refused($"invalid request: {error.Message}");
        }
        catch (FailureException failure)
        {
            result = new HelperEvent.Done(null, failure.Failure);
        }
        catch (Exception error) when (error is UnauthorizedAccessException or InvalidOperationException)
        {
            result = new HelperEvent.Done(null, Failure.Other(error.Message));
        }
        Send(result);
        return result.Reply is null ? 1 : 0;
    }

    private static HelperEvent.Done Refused(string reason) => new(null, Failure.Refused(reason));
}
