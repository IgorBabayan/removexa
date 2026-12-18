using Removexa.Core;
using Removexa.Platform;
using Removexa.Quarantine;
using Removexa.Scanner;

namespace Removexa.Helper;

/// <summary>The part of the helper that knows the package managers of the platform.</summary>
public interface IBackend
{
    /// <summary>Whether this removal is one that the helper performs at all.</summary>
    bool Accepts(UninstallMethod method);

    UninstallReport Remove(UninstallMethod method, IReadOnlyList<string> confirmed, Action<string> line);

    /// <summary>The package that owns a path. Throws <see cref="OwnershipException"/> when that cannot be told.</summary>
    string? Owner(string path);
}

/// <summary>The platform part of the helper.</summary>
public sealed record HelperSystem(IReadOnlyList<IRecoveryProvider> Providers, Store Store, IBackend Backend);

public sealed class Handler(HelperSystem system)
{
    /// <summary>Performs one request. Throws <see cref="FailureException"/> for everything that is refused or fails.</summary>
    public Reply Handle(Request request, Action<HelperEvent> send)
    {
        try
        {
            return Dispatch(request, send);
        }
        catch (RecoveryException error)
        {
            throw new FailureException(Failure.From(error));
        }
        catch (PlatformException error)
        {
            throw new FailureException(Failure.From(error));
        }
    }

    private Reply Dispatch(Request request, Action<HelperEvent> send)
    {
        switch (request)
        {
            case Request.CreateRecoveryPoint create:
                {
                    // It ends up in a command line argument and in other programs' lists.
                    if (create.Description.Length > 600
                        || create.Description.Any(char.IsControl)
                        || create.Description.StartsWith('-'))
                    {
                        throw new FailureException(Failure.Refused("invalid description"));
                    }
                    var provider = Provider(create.Recovery);
                    var status = provider.Status();
                    return status.Ready
                        ? new Reply.Point(provider.Create(create.Description))
                        : throw new FailureException(Failure.Refused(status.Detail));
                }
            case Request.ListRecoveryPoints list:
                return new Reply.Points(Provider(list.Recovery).List());
            case Request.RemovePackage remove:
                {
                    if (!system.Backend.Accepts(remove.Method))
                    {
                        throw new FailureException(Failure.Refused("this removal does not belong to the helper"));
                    }
                    RequireRecoveryPoint(remove.Recovery);
                    var report = system.Backend.Remove(
                        remove.Method, remove.Confirmed, line => send(new HelperEvent.Output(line)));
                    return new Reply.Uninstalled(report.ExitCode, report.RebootRequired);
                }
            case Request.Quarantine quarantine:
                system.Store.Recover();
                foreach (var item in quarantine.Items)
                {
                    try
                    {
                        CheckOwner(item);
                        var entry = system.Store.StoreItem(quarantine.Session, quarantine.App, quarantine.AppName, item);
                        send(new HelperEvent.Item(new CleanupOutcome(item.Id, entry.Size, null), entry));
                    }
                    catch (FailureException failure)
                    {
                        send(new HelperEvent.Item(new CleanupOutcome(item.Id, 0, failure.Message), null));
                    }
                }
                return new Reply.Finished();
            case Request.Restore restore:
                system.Store.Restore(restore.Session, restore.Item, restore.Overwrite);
                return new Reply.Finished();
            case Request.Purge purge:
                system.Store.Purge(purge.Session, purge.Item);
                return new Reply.Finished();
            default:
                throw new FailureException(Failure.Refused("unknown request"));
        }
    }

    private IRecoveryProvider Provider(RecoveryKind kind) =>
        system.Providers.FirstOrDefault(provider => provider.Status().Kind == kind)
        ?? throw new FailureException(Failure.Refused($"{kind.Label()} does not exist on this system"));

    /// <summary>The last line of defence for the rule that nothing is removed without a recovery point.</summary>
    private void RequireRecoveryPoint(RecoveryRef reference)
    {
        if (!Provider(reference.Kind).List().Any(point => point.Reference == reference))
        {
            throw new FailureException(
                Failure.Unverified($"The recovery point {reference.Id} does not exist any more"));
        }
    }

    private void CheckOwner(Leftover item)
    {
        if (item.Location is not Location.OnDisk file)
        {
            return;
        }
        try
        {
            if (system.Backend.Owner(file.Path) is { } owner)
            {
                throw new FailureException(Failure.Refused($"the installed package \"{owner}\" owns it"));
            }
        }
        catch (OwnershipException error)
        {
            throw new FailureException(Failure.Refused($"its ownership could not be checked: {error.Message}"));
        }
    }
}
