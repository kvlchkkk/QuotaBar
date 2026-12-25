using Microsoft.Data.Sqlite;
using QuotaBar.Application;
using QuotaBar.Domain;
using QuotaBar.Providers;
using QuotaBar.Storage;

namespace QuotaBar.Tests;

public sealed class StorageTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("quotabar-tests-");
    private string FileName => Path.Combine(_dir.FullName, "test.db");
    private readonly Binding _source = Demo.CreateCatalog().Bindings[0];
    private readonly DateTimeOffset _time = new Clock().Now;

    private ObservationBatch Batch(int minute, params WindowChange[] changes) =>
        new(_source, Origin.Provider, _time.AddMinutes(minute), _time.AddMinutes(minute),
            TimeSpan.FromMinutes(15), changes);

    private long Execute(string sql)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = FileName, Pooling = false }.ToString());
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    [Fact]
    public async Task ReopenAndMigrateFromVersionOnePreservesMostRecentAndHistory()
    {
        using (var db = SqliteQuotaStore.OpenPersonal(FileName))
        {
            await db.AppendAsync(Batch(0, new WindowChange(Demo.Short, new(Used: 20))));
            await db.AppendAsync(Batch(2, new WindowChange(Demo.Short, new(Used: 35))));
        }
        // v1 is the same normalized journal without the materialized latest table.
        Execute("DROP TABLE sync_failure; DROP TABLE latest; PRAGMA user_version=1;");
        using (var db = SqliteQuotaStore.OpenPersonal(FileName))
        {
            var latest = Assert.Single(await db.CurrentAsync());
            Assert.Equal(65m, latest.Change.RemainingPercent);
            Assert.Equal(_time.AddMinutes(2), latest.ObservedAt);
        }
        Assert.Equal(3, Execute("PRAGMA user_version"));
        Assert.Equal(2, Execute("SELECT count(*) FROM observations"));
        Assert.Equal(1, Execute("SELECT count(*) FROM latest"));
    }

    [Fact]
    public async Task UnchangedMinuteReadingsAreThinnedButChangesSurvive()
    {
        using (var db = SqliteQuotaStore.OpenPersonal(FileName))
        {
            for (int i = 0; i <= 180; i++)
                Assert.Equal(1, await db.AppendAsync(Batch(i, new WindowChange(Demo.Short, new(Used: i < 90 ? 20 : 21)))));
            var latest = Assert.Single(await db.CurrentAsync());
            Assert.Equal(_time.AddMinutes(180), latest.ObservedAt);
            Assert.Equal(79m, latest.Change.RemainingPercent);
        }
        Assert.InRange(Execute("SELECT count(*) FROM observations"), 4, 8);
        // Both sides of the change are kept, so its time is not lost.
        foreach (int minute in new[] { 0, 89, 90, 180 })
            Assert.Equal(1, Execute($"SELECT count(*) FROM observations WHERE observed={_time.AddMinutes(minute).UtcTicks}"));
    }

    [Fact]
    public async Task ReplayAndLateArrivalsDoNotAdvanceOtherWindowsOrReviveRemovedOnes()
    {
        using var db = SqliteQuotaStore.OpenPersonal(FileName);
        var original = Batch(0, new(Demo.Short, new(Used: 20)), new(Demo.Weekly, new(Used: 35)));
        Assert.Equal(2, await db.AppendAsync(original));
        Assert.Equal(0, await db.AppendAsync(original));
        var newer = Batch(3, new WindowChange(Demo.Short, new(Used: 90)));
        Assert.Equal(1, await db.AppendAsync(newer));
        var rows = await db.CurrentAsync();
        Assert.Equal(_time, Assert.Single(rows, r => r.Change.Key == Demo.Weekly).ObservedAt);
        Assert.Equal(10m, Assert.Single(rows, r => r.Change.Key == Demo.Short).Change.RemainingPercent);
        Assert.Equal(1, await db.AppendAsync(Batch(5, new WindowChange(Demo.Short, null))));
        Assert.Equal(0, await db.AppendAsync(newer));
        Assert.Equal(Demo.Weekly, Assert.Single(await db.CurrentAsync()).Change.Key);
        Assert.Equal(4, Execute("SELECT count(*) FROM observations"));
    }

    [Fact]
    public async Task IdenticalInstantsWithDifferentOffsetsAreDeduplicated()
    {
        using var db = SqliteQuotaStore.OpenPersonal(FileName);
        var local = _time.ToOffset(TimeSpan.FromHours(5));
        var batch = new ObservationBatch(_source, Origin.Provider, local, local, TimeSpan.FromMinutes(5),
            [new(Demo.Short, new(Remaining: 22), local.AddHours(1))]);
        await db.AppendAsync(batch);
        Assert.Equal(0, await db.AppendAsync(Batch(0, new WindowChange(Demo.Short, new(Used: 41)))));
        var item = Assert.Single(await db.CurrentAsync());
        Assert.Equal(TimeSpan.Zero, item.ObservedAt.Offset);
        Assert.Equal(TimeSpan.Zero, item.Change.ResetsAt?.Offset);
        Assert.Equal(22m, item.Change.RemainingPercent);
    }

    [Fact]
    public async Task AFailureInTheSecondWriteRollsBackTheEntireResponse()
    {
        using var db = SqliteQuotaStore.OpenPersonal(FileName);
        Execute("""
            CREATE TRIGGER simulate_failure BEFORE INSERT ON observations
            WHEN (SELECT count(*) FROM observations) = 1
            BEGIN SELECT RAISE(ABORT, 'fixture'); END;
            """);
        var batch = Batch(0, new(Demo.Short, new(Used: 10)), new(Demo.Weekly, new(Used: 40)));
        await Assert.ThrowsAsync<IOException>(() => db.AppendAsync(batch));
        Assert.Empty(await db.CurrentAsync());
        Assert.Equal(0, Execute("SELECT count(*) FROM observations"));
    }

    [Fact]
    public async Task MockDataCannotEnterPersonalStorage()
    {
        using var db = SqliteQuotaStore.OpenPersonal(FileName);
        var catalog = Demo.CreateCatalog();
        var clock = new Clock();
        Assert.Throws<ArgumentException>(() => new QuotaMonitor(catalog, [Demo.Codex(catalog, clock)],
            db, clock, TimeSpan.FromMinutes(5)));
        var sample = new ObservationBatch(_source, Origin.Mock, _time, _time, TimeSpan.FromMinutes(5),
            [new(Demo.Short, new(Used: 42))]);
        await Assert.ThrowsAsync<ArgumentException>(() => db.AppendAsync(sample));
        Assert.Empty(await db.CurrentAsync());
    }

    [Fact]
    public void RefuseUnrelatedOrNewerDatabaseWithoutChangingIt()
    {
        Execute("CREATE TABLE unrelated(n INTEGER); INSERT INTO unrelated VALUES(5);");
        Assert.Throws<InvalidDataException>(() => SqliteQuotaStore.OpenPersonal(FileName));
        Execute("PRAGMA user_version = 99;");
        Assert.Throws<InvalidDataException>(() => SqliteQuotaStore.OpenPersonal(FileName));
        Assert.Equal(99, Execute("PRAGMA user_version"));
        Assert.Equal(5, Execute("SELECT n FROM unrelated"));
    }

    [Fact]
    public async Task CurrencyAndWindowIdentitiesStaySeparateAcrossRestart()
    {
        var key = new WindowKey("balance", WindowKind.Balance, Unit.Money, Currency: "USD");
        using (var db = SqliteQuotaStore.OpenPersonal(FileName))
            await db.AppendAsync(Batch(0, new(key, new(Remaining: 15.401m)),
                new(key with { Currency = "EUR" }, new(Remaining: 9.31m))));
        using var reopened = SqliteQuotaStore.OpenPersonal(FileName);
        var rows = await reopened.CurrentAsync();
        Assert.Equal(2, rows.Count);
        Assert.Equal(15.401m, Assert.Single(rows, r => r.Change.Key.Currency == "USD").Change.Remaining);
        Assert.Equal(9.31m, Assert.Single(rows, r => r.Change.Key.Currency == "EUR").Change.Remaining);
    }

    public void Dispose() => _dir.Delete(recursive: true);
}
