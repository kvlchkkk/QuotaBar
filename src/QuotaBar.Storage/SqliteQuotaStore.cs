using System.Text.Json;
using Microsoft.Data.Sqlite;
using QuotaBar.Application;
using QuotaBar.Domain;

namespace QuotaBar.Storage;

public sealed class SqliteQuotaStore : IQuotaStore, IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly SemaphoreSlim _writer = new(1, 1);
    public Dataset Dataset { get; }

    private SqliteQuotaStore(string path, Dataset dataset)
    {
        if (!Enum.IsDefined(dataset))
            throw new ArgumentOutOfRangeException(nameof(dataset));
        Dataset = dataset;
        _connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Pooling = false,
            ForeignKeys = true,
            DefaultTimeout = 3
        }.ToString());
        try
        {
            _connection.Open();
            Migrate();
        }
        catch
        {
            _connection.Dispose();
            throw;
        }
    }

    public static SqliteQuotaStore OpenDemo() => new(":memory:", Dataset.Demo);

    public static SqliteQuotaStore OpenPersonal(string path)
    {
        if (!Path.IsPathFullyQualified(path))
            throw new ArgumentException("Expected an absolute local database path.");
        return new(path, Dataset.Personal);
    }

    private SqliteCommand Command(string sql, SqliteTransaction? transaction = null)
    {
        var cmd = _connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = sql;
        return cmd;
    }

    private void Migrate()
    {
        using var tx = _connection.BeginTransaction();
        using var read = Command("PRAGMA user_version", tx);
        var version = Convert.ToInt32(read.ExecuteScalar());
        if (version is < 0 or > 3)
            throw new InvalidDataException("Unsupported QuotaBar schema.");
        if (version == 0)
        {
            using var objects = Command("SELECT count(*) FROM sqlite_master", tx);
            if (Convert.ToInt64(objects.ExecuteScalar()) != 0)
                throw new InvalidDataException("Not an empty QuotaBar database.");
            using var create = Command("""
                CREATE TABLE quota_meta (dataset TEXT NOT NULL);
                INSERT INTO quota_meta VALUES ($dataset);
                CREATE TABLE observations (
                    pool TEXT NOT NULL, window TEXT NOT NULL, observed INTEGER NOT NULL,
                    payload TEXT NOT NULL, PRIMARY KEY (pool, window, observed)
                ) WITHOUT ROWID;
                PRAGMA user_version = 1;
                """, tx);
            create.Parameters.AddWithValue("$dataset", Dataset.ToString());
            create.ExecuteNonQuery();
        }

        using var meta = Command("SELECT dataset FROM quota_meta", tx);
        if (!Equals(meta.ExecuteScalar(), Dataset.ToString()))
            throw new InvalidDataException("Wrong dataset.");

        if (version < 2)
        {
            using var upgrade = Command("""
                CREATE TABLE latest (
                    pool TEXT NOT NULL, window TEXT NOT NULL, observed INTEGER NOT NULL,
                    PRIMARY KEY (pool, window),
                    FOREIGN KEY (pool, window, observed) REFERENCES observations(pool, window, observed)
                ) WITHOUT ROWID;
                INSERT INTO latest SELECT pool, window, MAX(observed)
                    FROM observations GROUP BY pool, window;
                PRAGMA user_version = 2;
                """, tx);
            upgrade.ExecuteNonQuery();
        }
        if (version < 3)
        {
            using var upgrade = Command("""
                CREATE TABLE sync_failure (binding TEXT PRIMARY KEY, payload TEXT NOT NULL) WITHOUT ROWID;
                PRAGMA user_version = 3;
                """, tx);
            upgrade.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public Task<RefreshResult[]> FailuresAsync(CancellationToken token = default) =>
        RunAsync(() =>
        {
            using var command = Command("SELECT payload FROM sync_failure");
            using var reader = command.ExecuteReader();
            var failures = new List<RefreshResult>();
            while (reader.Read())
                failures.Add(JsonSerializer.Deserialize<RefreshResult>(reader.GetString(0))
                    ?? throw new InvalidDataException("Invalid sync status."));
            return failures.ToArray();
        }, token);

    public Task SaveResultsAsync(IEnumerable<RefreshResult> results, CancellationToken token = default) =>
        RunAsync(() =>
        {
            using var tx = _connection.BeginTransaction();
            foreach (var result in results)
            {
                token.ThrowIfCancellationRequested();
                using var command = Command(result.Error == ReadError.None
                    ? "DELETE FROM sync_failure WHERE binding=$binding"
                    : "INSERT OR REPLACE INTO sync_failure(binding,payload) VALUES ($binding,$data)", tx);
                command.Parameters.AddWithValue("$binding", result.BindingId.ToString("N"));
                if (result.Error != ReadError.None) command.Parameters.AddWithValue("$data", JsonSerializer.Serialize(result));
                command.ExecuteNonQuery();
            }
            tx.Commit();
            return 0;
        }, token);

    // Keys are internal value objects. Payloads contain normalized observations only.
    public Task<int> AppendAsync(ObservationBatch batch, CancellationToken cancellation = default) =>
        RunAsync(() =>
        {
            using var tx = _connection.BeginTransaction();
            var written = 0;
            foreach (var item in batch.Items)
            {
                cancellation.ThrowIfCancellationRequested();
                if (item.Origin != Origin.Manual &&
                    (item.Origin == Origin.Mock) != (Dataset == Dataset.Demo))
                    throw new ArgumentException("Observation belongs to a different dataset.");

                using var insert = Command("""
                    INSERT INTO observations(pool, window, observed, payload)
                    SELECT $pool, $window, $observed, $payload
                    WHERE NOT EXISTS (
                        SELECT 1 FROM latest
                        WHERE pool = $pool AND window = $window AND observed >= $observed
                    );
                    """, tx);
                BindKey(insert, item);
                insert.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(item));
                if (insert.ExecuteNonQuery() == 0)
                    continue;

                using var update = Command("""
                    INSERT INTO latest(pool, window, observed) VALUES ($pool, $window, $observed)
                    ON CONFLICT(pool, window) DO UPDATE SET observed=excluded.observed;
                    """, tx);
                BindKey(update, item);
                update.ExecuteNonQuery();
                Thin(item, tx);
                written++;
            }
            cancellation.ThrowIfCancellationRequested();
            tx.Commit();
            return written;
        }, cancellation);

    // Frequent checks mostly repeat the same reading. Keep both ends of an unchanged run, at least one per hour.
    private void Thin(Observation item, SqliteTransaction tx)
    {
        var last = new List<Observation>(3);
        using (var query = Command("""
            SELECT payload FROM observations WHERE pool=$pool AND window=$window AND observed<=$observed
            ORDER BY observed DESC LIMIT 3
            """, tx))
        {
            BindKey(query, item);
            using var reader = query.ExecuteReader();
            while (reader.Read())
                if (JsonSerializer.Deserialize<Observation>(reader.GetString(0)) is { } row) last.Add(row);
        }
        if (last.Count < 3 || last[0].ObservedAt - last[2].ObservedAt >= TimeSpan.FromHours(1) ||
            last.Any(o => o.Change != item.Change || o.Origin != item.Origin || o.BindingId != item.BindingId ||
                o.Generation != item.Generation)) return;
        using var remove = Command("DELETE FROM observations WHERE pool=$pool AND window=$window AND observed=$observed", tx);
        BindKey(remove, last[1]);
        remove.ExecuteNonQuery();
    }

    public Task ForgetAsync(PoolKey pool, Guid bindingId, bool history, CancellationToken token = default) =>
        RunAsync(() =>
        {
            if (Dataset != Dataset.Personal || bindingId == Guid.Empty || bindingId != pool.Owner ||
                pool.Scope != bindingId || pool.Service != "openai") throw new InvalidOperationException();
            using var tx = _connection.BeginTransaction();
            using var command = Command("DELETE FROM sync_failure WHERE binding=$binding", tx);
            command.Parameters.AddWithValue("$binding", bindingId.ToString("N"));
            command.ExecuteNonQuery();
            if (history)
            {
                using var purge = Command("""
                    DELETE FROM latest WHERE pool=$pool;
                    DELETE FROM observations WHERE pool=$pool;
                    """, tx);
                purge.Parameters.AddWithValue("$pool", JsonSerializer.Serialize(pool));
                purge.ExecuteNonQuery();
            }
            token.ThrowIfCancellationRequested();
            tx.Commit();
            return 0;
        }, token);

    private static void BindKey(SqliteCommand cmd, Observation item)
    {
        cmd.Parameters.AddWithValue("$pool", JsonSerializer.Serialize(item.Pool));
        cmd.Parameters.AddWithValue("$window", JsonSerializer.Serialize(item.Change.Key));
        cmd.Parameters.AddWithValue("$observed", item.ObservedAt.UtcTicks);
    }

    public Task<IReadOnlyList<Observation>> CurrentAsync(CancellationToken cancellation = default) =>
        RunAsync<IReadOnlyList<Observation>>(() =>
        {
            using var query = Command("""
                SELECT payload FROM latest JOIN observations USING (pool, window, observed)
                ORDER BY pool, window
                """);
            using var reader = query.ExecuteReader();
            var list = new List<Observation>();
            while (reader.Read())
            {
                cancellation.ThrowIfCancellationRequested();
                var item = JsonSerializer.Deserialize<Observation>(reader.GetString(0))
                    ?? throw new InvalidDataException("Empty history entry.");
                item.Validate();
                if (item.Change.Value != null)
                    list.Add(item);
            }
            return list;
        }, cancellation);

    // Microsoft.Data.Sqlite executes synchronously. Keep the serialized work off the UI thread.
    private async Task<T> RunAsync<T>(Func<T> action, CancellationToken cancellation)
    {
        await _writer.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            return await Task.Run(action, cancellation).ConfigureAwait(false);
        }
        catch (SqliteException ex)
        {
            throw new IOException("Quota storage unavailable.", ex);
        }
        finally
        {
            _writer.Release();
        }
    }

    // The host cancels and drains its requests before disposing storage.
    public void Dispose()
    {
        _connection.Dispose();
        _writer.Dispose();
    }
}
