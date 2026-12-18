// Local persistence. The inventory in here is only a cache for a fast start; the live inventory replaces it.

using System.Text.Json;
using Microsoft.Data.Sqlite;
using Removexa.Core;

namespace Removexa.Storage;

public sealed class Storage : ISessionStore, IDisposable
{
    /// <summary>Raised whenever the stored structures change. An older cache is dropped, sessions are read leniently.</summary>
    private const long CacheVersion = 1;

    private readonly SqliteConnection _connection;
    private readonly object _gate = new();

    private Storage(SqliteConnection connection) => _connection = connection;

    private static PlatformException Failed(Exception error) =>
        PlatformException.Other($"The local database failed: {error.Message}");

    /// <summary>Opens the database, and starts a new one next to a damaged file instead of refusing to start.</summary>
    public static Storage Open(string path)
    {
        try
        {
            if (Path.GetDirectoryName(path) is { Length: > 0 } parent)
            {
                Directory.CreateDirectory(parent);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw PlatformException.Io("The data directory could not be created", error);
        }
        try
        {
            return Connect(path);
        }
        catch (SqliteException damaged)
        {
            var aside = Path.ChangeExtension(path, $"damaged-{Util.NewId()}");
            Log.Error($"the database is damaged and was set aside as {aside}: {damaged.Message}");
            try
            {
                File.Move(path, aside);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                throw PlatformException.Io("The damaged database could not be moved", error);
            }
            try
            {
                return Connect(path);
            }
            catch (SqliteException error)
            {
                throw Failed(error);
            }
        }
    }

    private static Storage Connect(string path)
    {
        // Without the pool, closing really closes the file, so a damaged one can be moved away.
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Pooling = false,
        }.ToString());
        try
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                PRAGMA journal_mode = WAL;
                PRAGMA synchronous = FULL;
                PRAGMA busy_timeout = 2000;
                CREATE TABLE IF NOT EXISTS settings (id INTEGER PRIMARY KEY CHECK (id = 1), json TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS inventory (version INTEGER NOT NULL, json BLOB NOT NULL);
                CREATE TABLE IF NOT EXISTS sessions (
                    id TEXT PRIMARY KEY, started_at INTEGER NOT NULL, final INTEGER NOT NULL, json TEXT NOT NULL
                );
                CREATE INDEX IF NOT EXISTS sessions_by_time ON sessions (started_at DESC);
                """;
            command.ExecuteNonQuery();
            return new Storage(connection);
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _connection.Dispose();
        }
    }

    private T With<T>(string sql, Func<SqliteCommand, T> run, params (string Name, object Value)[] parameters)
    {
        lock (_gate)
        {
            try
            {
                using var command = _connection.CreateCommand();
                command.CommandText = sql;
                foreach (var (name, value) in parameters)
                {
                    command.Parameters.AddWithValue(name, value);
                }
                return run(command);
            }
            catch (SqliteException error)
            {
                throw Failed(error);
            }
        }
    }

    private void Execute(string sql, params (string Name, object Value)[] parameters) =>
        With(sql, command => command.ExecuteNonQuery(), parameters);

    /// <summary>Unreadable settings fall back to the defaults.</summary>
    public Settings Settings()
    {
        try
        {
            var json = With("SELECT json FROM settings", command => command.ExecuteScalar() as string);
            return ParseSettings(json);
        }
        catch (PlatformException)
        {
            return new Settings().Clamped();
        }
    }

    public static Settings ParseSettings(string? json)
    {
        try
        {
            return (json is null ? null : JsonSerializer.Deserialize(json, StorageJson.Default.Settings) ?? null)
                ?.Clamped() ?? new Settings().Clamped();
        }
        catch (JsonException)
        {
            return new Settings().Clamped();
        }
    }

    public void SaveSettings(Settings settings) => Execute(
        "INSERT OR REPLACE INTO settings VALUES (1, $json)",
        ("$json", JsonSerializer.Serialize(settings, StorageJson.Default.Settings)));

    public List<Application> CachedInventory()
    {
        try
        {
            var json = With(
                "SELECT json FROM inventory WHERE version = $version",
                command => command.ExecuteScalar() as byte[],
                ("$version", CacheVersion));
            return json is null ? [] : JsonSerializer.Deserialize(json, CoreJson.Default.ListApplication) ?? [];
        }
        catch (Exception error) when (error is PlatformException or JsonException or NotSupportedException)
        {
            return [];
        }
    }

    public void CacheInventory(IEnumerable<Application> apps)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(apps.ToList(), CoreJson.Default.ListApplication);
        lock (_gate)
        {
            try
            {
                using var transaction = _connection.BeginTransaction();
                using (var delete = _connection.CreateCommand())
                {
                    delete.Transaction = transaction;
                    delete.CommandText = "DELETE FROM inventory";
                    delete.ExecuteNonQuery();
                }
                using (var insert = _connection.CreateCommand())
                {
                    insert.Transaction = transaction;
                    insert.CommandText = "INSERT INTO inventory VALUES ($version, $json)";
                    insert.Parameters.AddWithValue("$version", CacheVersion);
                    insert.Parameters.AddWithValue("$json", json);
                    insert.ExecuteNonQuery();
                }
                transaction.Commit();
            }
            catch (SqliteException error)
            {
                throw Failed(error);
            }
        }
    }

    public void ClearCache() => Execute("DELETE FROM inventory");

    /// <summary>Newest first.</summary>
    public List<Session> Sessions(int limit)
    {
        List<string> rows;
        try
        {
            rows = With(
                "SELECT json FROM sessions ORDER BY started_at DESC, id DESC LIMIT $limit",
                command =>
                {
                    var found = new List<string>();
                    using var reader = command.ExecuteReader();
                    while (reader.Read())
                    {
                        found.Add(reader.GetString(0));
                    }
                    return found;
                },
                ("$limit", limit));
        }
        catch (PlatformException)
        {
            return [];
        }
        var sessions = new List<Session>(rows.Count);
        foreach (var json in rows)
        {
            try
            {
                if (JsonSerializer.Deserialize(json, CoreJson.Default.Session) is { } session)
                {
                    sessions.Add(session);
                }
            }
            catch (Exception error) when (error is JsonException or NotSupportedException)
            {
                Log.Warn($"an old session could not be read: {error.Message}");
            }
        }
        return sessions;
    }

    public void DeleteFinishedSessions() => Execute("DELETE FROM sessions WHERE final = 1");

    public void Save(Session session) => Execute(
        "INSERT OR REPLACE INTO sessions VALUES ($id, $started, $final, $json)",
        ("$id", session.Id),
        ("$started", session.StartedAt),
        ("$final", session.Phase.IsFinal() ? 1 : 0),
        ("$json", JsonSerializer.Serialize(session, CoreJson.Default.Session)));
}
