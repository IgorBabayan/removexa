using System.Threading.Channels;
using Removexa.Core;

namespace Removexa.App.ViewModels;

/// <summary>The installed applications: the cached list at once, then the live one.</summary>
public sealed class InventoryViewModel(MainViewModel main)
{
    private Dictionary<AppId, Application> _byId = [];
    private CancelToken _cancel = new();
    private int _generation;

    public SearchIndex Index { get; private set; } = new();
    public bool Loading { get; private set; }

    /// <summary>Whether the list comes from the system and not from the cache.</summary>
    public bool Live { get; private set; }

    public IReadOnlyList<(string Source, string Error)> Problems { get; private set; } = [];

    public IReadOnlyList<Application> Apps => Index.Apps;

    /// <summary>Raised on the interface thread when the list or its state changed.</summary>
    public event Action? Changed;

    public Application? Get(AppId id) => _byId.GetValueOrDefault(id);

    private void Set(List<Application> apps)
    {
        var byId = new Dictionary<AppId, Application>(apps.Count);
        foreach (var app in apps)
        {
            byId[app.Id] = app;
        }
        _byId = byId;
        Index = new SearchIndex(apps);
        main.Services.Icons.Retain(byId.Keys.ToHashSet());
    }

    public async Task StartAsync()
    {
        Loading = true;
        Changed?.Invoke();
        var storage = main.Services.Storage;
        var cached = await Task.Run(storage.CachedInventory).ConfigureAwait(true);
        if (cached.Count > 0)
        {
            Set(cached);
        }
        await RefreshAsync().ConfigureAwait(true);
    }

    public async Task RefreshAsync()
    {
        _cancel.Cancel();
        var cancel = new CancelToken();
        _cancel = cancel;
        var generation = ++_generation;
        Loading = true;
        Changed?.Invoke();

        var (platform, storage) = (main.Services.Engine.Platform, main.Services.Storage);
        var reports = Channel.CreateUnbounded<Discovered>(new UnboundedChannelOptions { SingleReader = true });
        var discovery = Task.Run(() =>
        {
            try
            {
                platform.Discover(cancel, found => reports.Writer.TryWrite(found));
            }
            finally
            {
                reports.Writer.TryComplete();
            }
        });
        var found = new List<Application>();
        var problems = new List<(string, string)>();
        while (await reports.Reader.WaitToReadAsync().ConfigureAwait(true))
        {
            while (reports.Reader.TryRead(out var report))
            {
                if (report.Apps is { } apps)
                {
                    found.AddRange(apps);
                }
                else if (report.Error is { } error)
                {
                    problems.Add((report.Source, error.Message));
                }
            }
            if (generation != _generation)
            {
                return;
            }
            // Without anything on screen, the first source is shown before the slow ones are done.
            if (Apps.Count == 0 && !reports.Reader.Completion.IsCompleted)
            {
                Set(Dedupe.Merge(found));
                Changed?.Invoke();
            }
        }
        await discovery.ConfigureAwait(true);
        var complete = await Task.Run(() => Dedupe.Merge(found)).ConfigureAwait(true);
        if (generation != _generation || cancel.IsCancelled)
        {
            return;
        }
        Loading = false;
        Live = true;
        Problems = problems;
        Set(complete);
        Changed?.Invoke();
        if (main.Settings.Current.CacheInventory)
        {
            try
            {
                await Task.Run(() => storage.CacheInventory(complete)).ConfigureAwait(true);
            }
            catch (Exception error) when (error is IOException or Microsoft.Data.Sqlite.SqliteException)
            {
                Log.Warn($"the inventory cache was not saved: {error.Message}");
            }
        }
    }
}
