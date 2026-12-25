using System.Collections.Immutable;
using QuotaBar.Application;
using QuotaBar.Domain;
using QuotaBar.Providers;
using QuotaBar.Storage;

namespace QuotaBar.App;

public enum Scenario { Standard, Offline, Exhausted, Stale, Missing, Extended }

// This is the only composition root for the prototype. No live adapters or file paths.
public sealed class DemoSession : IBoardSession
{
    private readonly SqliteQuotaStore _store = SqliteQuotaStore.OpenDemo();
    private readonly CancellationTokenSource _stop = new();
    private readonly TimeProvider _clock;
    private readonly QuotaMonitor _monitor;
    private readonly Catalog _catalog;
    private readonly DateTimeOffset _start;
    private int _round;
    public Scenario Scenario { get; }
    public DateTimeOffset Now => _clock.GetUtcNow();
    public DateTimeOffset? LastRefresh { get; private set; }
    public ImmutableArray<PoolSnapshot> Pools { get; private set; } = [];

    public DemoSession(Scenario scenario, TimeProvider clock)
    {
        Scenario = scenario;
        _clock = clock;
        _start = Now;
        _catalog = Demo.CreateCatalog();
        if (scenario == Scenario.Extended)
        {
            var extras = Enumerable.Range(5, 2).Select(i => new Account(Guid.NewGuid(), $"C{i - 1}")).ToArray();
            var extraBindings = extras.Select(a => new Binding(Guid.NewGuid(), 1, a.Id, "codex",
                new PoolKey("openai", a.Id, Guid.NewGuid(), "plan"), CaptureMode.Pull));
            _catalog = new Catalog([.. _catalog.Accounts, .. extras], [.. _catalog.Bindings, .. extraBindings]);
        }
        var mock = new MockProvider("codex", Read, clock);
        _monitor = new QuotaMonitor(_catalog, [mock], _store, clock, TimeSpan.FromMinutes(15), _stop.Token);
    }

    private ReadResult Read(ReadRequest request)
    {
        var b = request.Binding;
        var index = _catalog.Bindings.IndexOf(b);
        if (Scenario == Scenario.Offline && index == 1)
            return new ReadResult.Failure(ReadError.Offline);
        var (session, week, minutes, days) = index switch
        {
            0 => (78, 64, 132, 4),
            1 => (94, 48, 246, 2),
            2 => (16, 8, 24, 1),
            4 => (54, 28, 182, 3),
            _ => (62, 70, 116, 5)
        };
        bool empty = Scenario == Scenario.Exhausted;
        int left = empty ? 0 : Math.Max(0, session - _round * (index % 2 + 1));
        var observed = Scenario == Scenario.Stale && index == 0
            ? _start.AddMinutes(-38) : request.RequestedAt;
        return new ReadResult.Success(b.Id, b.Generation, b.Pool, observed,
            [new(Demo.Short, new(Remaining: left), _start.AddMinutes(minutes), UsageAllowed: left > 0),
             new(Demo.Weekly, new(Remaining: empty ? 0 : week), _start.AddDays(days).AddMinutes(minutes))]);
    }

    public async Task InitializeAsync()
    {
        if (Scenario != Scenario.Missing)
        {
            bool empty = Scenario == Scenario.Exhausted;
            await SetManualAsync(empty ? 0 : 68, empty ? 0 : 37);
        }
        await RefreshAsync();
    }

    public async Task RefreshAsync()
    {
        var results = await _monitor.RefreshAsync(_stop.Token);
        if (results.Any(r => r.Error is not (ReadError.None or ReadError.Offline)))
            throw new InvalidOperationException("Demo read failed.");
        Pools = await _monitor.SnapshotAsync(_stop.Token);
        LastRefresh = Now;
        _round++;
    }

    public async Task SetManualAsync(int session, int weekly)
    {
        var b = _catalog.Bindings.Single(b => b.Mode == CaptureMode.Manual);
        var result = await _monitor.RecordManualAsync(b.Id, Now,
            [new(Demo.Short, new(Remaining: session), _start.AddMinutes(83)),
             new(Demo.Weekly, new(Remaining: weekly), _start.AddDays(3).AddMinutes(83))], _stop.Token);
        if (result.Error != ReadError.None)
            throw new ArgumentOutOfRangeException(nameof(session));
        Pools = await _monitor.SnapshotAsync(_stop.Token);
    }

    public void Dispose()
    {
        _stop.Cancel();
        _stop.Dispose();
        _store.Dispose();
    }
}
