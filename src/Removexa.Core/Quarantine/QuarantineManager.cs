// The Removexa quarantine. Approved leftovers are backed up here, verified, and only then removed from their place.
// It is not a system recovery point, and restoring an item does not reinstall an application.
//
// This class combines the user's quarantine with the protected one that only the helper can change.

using System.Text.Json;
using Removexa.Core;
using Removexa.Platform;

namespace Removexa.Quarantine;

public sealed class QuarantineManager : IVault
{
    public const long SecondsPerDay = 86_400;

    /// <summary>Copies of the helper's entries, because its directory is not readable for the user.</summary>
    private readonly string _mirror;

    private readonly IElevated _elevated;

    public Store Store { get; }

    /// <summary>Finishes interrupted work in the user's quarantine. Never asks for administrator rights.</summary>
    public QuarantineManager(Store store, IElevated elevated)
    {
        store.Recover();
        Store = store;
        _mirror = Path.Combine(Paths.Parent(store.Root) ?? store.Root, "system-quarantine");
        _elevated = elevated;
    }

    public List<QuarantineEntry> List()
    {
        var entries = Store.List();
        IEnumerable<string> files = [];
        try
        {
            files = Directory.EnumerateFiles(_mirror).ToList();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
        foreach (var file in files)
        {
            try
            {
                entries.Add(JsonSerializer.Deserialize(File.ReadAllBytes(file), CoreJson.Default.QuarantineEntry)
                    ?? throw new JsonException("an empty record"));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException
                or NotSupportedException)
            {
                Log.Warn($"unreadable system quarantine record {file}: {error.Message}");
            }
        }
        entries.Sort((a, b) => a.StoredAt != b.StoredAt ? b.StoredAt.CompareTo(a.StoredAt) : a.Item.CompareTo(b.Item));
        return entries;
    }

    private string MirrorFile(QuarantineEntry entry) => Path.Combine(_mirror, $"{entry.Session}-{entry.Item.Text()}.json");

    private void Remember(QuarantineEntry entry)
    {
        try
        {
            Directory.CreateDirectory(_mirror);
            File.WriteAllBytes(MirrorFile(entry), JsonSerializer.SerializeToUtf8Bytes(entry, CoreJson.Default.QuarantineEntry));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Log.Error($"a system quarantine record for {entry.Backup} could not be saved: {error.Message}");
        }
    }

    private void Forget(QuarantineEntry entry)
    {
        try
        {
            File.Delete(MirrorFile(entry));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Throws <see cref="FailureException"/>; a conflict asks for a confirmed overwrite.</summary>
    public void Restore(QuarantineEntry entry, bool overwrite)
    {
        if (!entry.System)
        {
            Store.Restore(entry.Session, entry.Item, overwrite);
            return;
        }
        _elevated.Call(new Request.Restore(entry.Session, entry.Item, overwrite), static _ => { });
        Forget(entry);
    }

    public void Purge(QuarantineEntry entry)
    {
        if (!entry.System)
        {
            Store.Purge(entry.Session, entry.Item);
            return;
        }
        _elevated.Call(new Request.Purge(entry.Session, entry.Item), static _ => { });
        Forget(entry);
    }

    /// <summary>
    /// Deletes the user's entries that are older than the retention period. Entries of the system quarantine need
    /// administrator rights, so they stay listed as expired until the user deletes them. Returns the freed bytes.
    /// </summary>
    public long Expire(int retentionDays)
    {
        var limit = Util.UnixNow() - retentionDays * SecondsPerDay;
        long freed = 0;
        foreach (var entry in Store.List().Where(entry => entry.StoredAt < limit))
        {
            try
            {
                Purge(entry);
                freed += entry.Size;
            }
            catch (FailureException)
            {
            }
        }
        return freed;
    }

    public void Quarantine(string session, Application app, IReadOnlyList<Leftover> items, Action<CleanupOutcome> done)
    {
        // Inner items first: their parent directory may be approved too.
        static int Depth(Leftover item) => item.Location switch
        {
            Location.OnDisk file => Paths.Parts(file.Path).Count,
            Location.RegistryKey key => key.Path.Key.Split('\\').Length,
            _ => int.MaxValue,
        };
        var ordered = items.OrderByDescending(Depth).ToList();
        foreach (var item in ordered.Where(item => !item.NeedsElevation))
        {
            try
            {
                var entry = Store.StoreItem(session, app.Id, app.Name, item);
                done(new CleanupOutcome(item.Id, entry.Size, null));
            }
            catch (FailureException failure)
            {
                done(new CleanupOutcome(item.Id, 0, failure.Message));
            }
        }
        var system = ordered.Where(item => item.NeedsElevation).ToList();
        if (system.Count == 0)
        {
            return;
        }
        var open = system.ConvertAll(item => item.Id);
        // Whatever the helper did not confirm was not removed, as far as anybody can tell.
        var error = "The helper did not report a result";
        try
        {
            _elevated.Call(new Request.Quarantine(session, app.Id, app.Name, system), message =>
            {
                if (message is HelperEvent.Item item)
                {
                    if (item.Entry is { } entry)
                    {
                        Remember(entry);
                    }
                    open.Remove(item.Outcome.Leftover);
                    done(item.Outcome);
                }
            });
        }
        catch (FailureException failure)
        {
            error = failure.Message;
        }
        foreach (var leftover in open)
        {
            done(new CleanupOutcome(leftover, 0, error));
        }
    }
}
