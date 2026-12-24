using QuotaBar.Application;
using QuotaBar.Domain;
using QuotaBar.Providers;
using QuotaBar.Storage;

namespace QuotaBar.Tests;

internal sealed class Clock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2026, 12, 24, 15, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => Now;
}

public sealed class MonitorTests
{
    private readonly Clock _clock = new();
    private readonly Catalog _catalog = Demo.CreateCatalog();
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);

    [Fact]
    public async Task ThreeCodexAndOneManualClaudeRemainIndependent()
    {
        using var store = SqliteQuotaStore.OpenDemo();
        var monitor = new QuotaMonitor(_catalog, [Demo.Codex(_catalog, _clock)], store, _clock, Lifetime);
        var manual = Assert.Single(_catalog.Bindings, b => b.Mode == CaptureMode.Manual);
        Assert.Equal("https://claude.ai/settings/usage", manual.UsagePage?.AbsoluteUri);
        var reads = await monitor.RefreshAsync();
        Assert.Equal(3, reads.Length);
        Assert.All(reads, r => Assert.Equal(2, r.Written));
        var board = await monitor.SnapshotAsync();
        Assert.Equal(4, board.Length);
        Assert.Empty(board[3].Windows);
        Assert.Equal(6, board.Sum(p => p.Windows.Length));
        var entered = _clock.Now.AddMinutes(-2);
        var result = await monitor.RecordManualAsync(manual.Id, entered,
            [new(Demo.Short, new(Used: 19)), new(Demo.Weekly, new(Used: 30))]);
        Assert.Equal(2, result.Written);
        _clock.Now = _clock.Now.AddMinutes(14);
        await monitor.RefreshAsync();
        var claude = (await monitor.SnapshotAsync())[3];
        Assert.Equal(2, claude.Windows.Length);
        Assert.All(claude.Windows, o =>
        {
            Assert.Equal(Origin.Manual, o.Origin);
            Assert.Equal(entered, o.ObservedAt);
            Assert.Equal(Freshness.Stale, o.StateAt(_clock.Now));
        });
        Assert.Equal(ReadError.Forbidden, (await monitor.RecordManualAsync(
            _catalog.Bindings[0].Id, _clock.Now, [new(Demo.Short, new(Used: 40))])).Error);
    }

    [Fact]
    public async Task RebindingCannotShowThePreviousGenerationOrAnUnrelatedPool()
    {
        using var store = SqliteQuotaStore.OpenDemo();
        var monitor = new QuotaMonitor(_catalog, [Demo.Codex(_catalog, _clock)], store, _clock, Lifetime);
        await monitor.RefreshAsync();
        var first = _catalog.Bindings[0];
        var changed = new Catalog(_catalog.Accounts, [first with { Generation = 2 },
            _catalog.Bindings[1] with { Pool = first.Pool with { Resource = "separate" } }]);
        var next = new QuotaMonitor(changed, [], store, _clock, Lifetime);
        var board = await next.SnapshotAsync();
        Assert.Equal(2, board.Length);
        Assert.All(board, pool => Assert.Empty(pool.Windows));
        Assert.All(await next.RefreshAsync(), r => Assert.Equal(ReadError.Unavailable, r.Error));
    }

    [Fact]
    public async Task RejectFutureManualEntriesAndDuplicateWindowKeys()
    {
        using var store = SqliteQuotaStore.OpenDemo();
        var monitor = new QuotaMonitor(_catalog, [], store, _clock, Lifetime);
        var id = _catalog.Bindings[3].Id;
        var row = new WindowChange(Demo.Short, new(Used: 20));
        Assert.Equal(ReadError.InvalidData,
            (await monitor.RecordManualAsync(id, _clock.Now.AddMinutes(2), [row])).Error);
        Assert.Equal(ReadError.InvalidData,
            (await monitor.RecordManualAsync(id, _clock.Now, [row, row])).Error);
        Assert.Empty(await store.CurrentAsync());
    }

    [Fact]
    public async Task DuplicateClientSharesPoolButEqualNumbersDoNotMergeDifferentOwners()
    {
        using var store = SqliteQuotaStore.OpenDemo();
        var extra = _catalog.Bindings[0] with { Id = Guid.NewGuid(), Client = "ide" };
        var catalog = new Catalog(_catalog.Accounts, [.. _catalog.Bindings, extra]);
        var monitor = new QuotaMonitor(catalog, [new MockProvider("codex", Success, _clock)],
            store, _clock, Lifetime);
        Assert.Equal(3, (await monitor.RefreshAsync()).Length);
        var board = await monitor.SnapshotAsync();
        Assert.Equal(4, board.Length);
        Assert.Equal(2, board[0].Sources.Length);
        Assert.Single(board[0].Windows);
        Assert.Equal(3, board.Sum(p => p.Windows.Length));
        Assert.All(await monitor.RefreshAsync(), r => Assert.Equal(0, r.Written));
    }

    private static ReadResult.Success Success(ReadRequest request) =>
        new(request.Binding.Id, request.Binding.Generation, request.Binding.Pool, request.RequestedAt,
            [new(Demo.Short, new(Used: 14))]);

    [Fact]
    public async Task IncorrectOwnerLateGenerationAndInvalidDataAreRejected()
    {
        using var store = SqliteQuotaStore.OpenDemo();
        var mock = new MockProvider("codex", r =>
        {
            var ok = Success(r);
            if (r.Binding == _catalog.Bindings[0])
                return ok with { ConfirmedPool = _catalog.Bindings[1].Pool };
            if (r.Binding == _catalog.Bindings[1])
                return ok with { Generation = 0 };
            return ok with { Changes = [.. ok.Changes, new(Demo.Weekly, new(Used: 101))] };
        }, _clock);
        var monitor = new QuotaMonitor(_catalog, [mock], store, _clock, Lifetime);
        var results = await monitor.RefreshAsync();
        Assert.Equal(ReadError.IdentityMismatch, results[0].Error);
        Assert.Equal(ReadError.IdentityMismatch, results[1].Error);
        Assert.Equal(ReadError.InvalidData, results[2].Error);
        Assert.Empty(await store.CurrentAsync());
    }

    [Fact]
    public async Task ErrorsDoNotOverwritePreviousSnapshotsOrBlockOtherAccounts()
    {
        using var store = SqliteQuotaStore.OpenDemo();
        var start = _clock.Now;
        var mock = new MockProvider("codex", r =>
        {
            if (_clock.Now == start) return Success(r);
            if (r.Binding == _catalog.Bindings[0]) throw new TimeoutException();
            if (r.Binding == _catalog.Bindings[1])
                return new ReadResult.Failure(ReadError.RateLimited, _clock.Now.AddMinutes(30));
            return Success(r);
        }, _clock);
        var monitor = new QuotaMonitor(_catalog, [mock], store, _clock, Lifetime);
        await monitor.RefreshAsync();
        _clock.Now = start.AddHours(1);
        var result = await monitor.RefreshAsync();
        Assert.Equal(ReadError.Timeout, result[0].Error);
        Assert.Equal(_clock.Now.AddMinutes(30), result[1].RetryAfter);
        Assert.Equal(1, result[2].Written);
        var rows = await store.CurrentAsync();
        Assert.Equal(2, rows.Count(r => r.StateAt(_clock.Now) == Freshness.Stale));
        Assert.Single(rows, r => r.StateAt(_clock.Now) == Freshness.Fresh);
    }

    [Fact]
    public async Task ASecondRefreshJoinsTheSameReadAndCanDetach()
    {
        using var store = SqliteQuotaStore.OpenDemo();
        var pending = new PendingProvider();
        using var detached = new CancellationTokenSource();
        var monitor = new QuotaMonitor(_catalog, [pending], store, _clock, Lifetime);
        var first = monitor.RefreshAsync();
        var second = monitor.RefreshAsync(detached.Token);
        Assert.Equal(3, pending.Calls);
        detached.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);
        pending.Gate.SetResult();
        Assert.All(await first, r => Assert.Equal(1, r.Written));
    }

    [Fact]
    public async Task ClosingTheHostCancelsPendingWrites()
    {
        using var store = SqliteQuotaStore.OpenDemo();
        using var stop = new CancellationTokenSource();
        var provider = new PendingProvider();
        var monitor = new QuotaMonitor(_catalog, [provider], store, _clock, Lifetime, stop.Token);
        var reading = monitor.RefreshAsync();
        stop.Cancel();
        provider.Gate.SetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading);
        Assert.Empty(await store.CurrentAsync());
    }

    private sealed class PendingProvider : IQuotaProvider
    {
        public string Client => "codex";
        public Origin Origin => Origin.Mock;
        public int Calls { get; private set; }
        public TaskCompletionSource Gate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<ReadResult> ReadAsync(ReadRequest request, CancellationToken cancellation)
        {
            Calls++;
            await Gate.Task;
            return Success(request);
        }
    }
}
