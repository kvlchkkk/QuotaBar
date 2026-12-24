using System.Collections.Immutable;
using QuotaBar.Application;
using QuotaBar.Domain;

namespace QuotaBar.Providers;

// Demonstration identities are fixed for repeatable restarts. No local profile discovery.
public static class Demo
{
    public static readonly WindowKey Short = new("session", WindowKind.Fixed, Unit.Percent, TimeSpan.FromHours(5));
    public static readonly WindowKey Weekly = new("week", WindowKind.Fixed, Unit.Percent, TimeSpan.FromDays(7));

    public static Catalog CreateCatalog()
    {
        static Guid Id(int n) => new(n, 0, 0, new byte[8]);
        Account[] accounts = [new(Id(1), "C1"), new(Id(2), "C2"), new(Id(3), "C3"), new(Id(4), "CL1")];
        var bindings = accounts.Select((a, i) => new Binding(Id(11 + i), 1, a.Id,
            i == 3 ? "claude" : "codex",
            new PoolKey(i == 3 ? "anthropic" : "openai", a.Id, Id(21 + i), "plan"),
            i == 3 ? CaptureMode.Manual : CaptureMode.Pull,
            i == 3 ? new Uri("https://claude.ai/settings/usage") : null));
        return new Catalog(accounts, bindings);
    }

    public static MockProvider Codex(Catalog catalog, TimeProvider clock, TimeSpan latency = default)
    {
        var levels = new (int Short, int Week)[] { (78, 41), (94, 82), (16, 19) };
        var readings = catalog.PollTargets.Zip(levels).ToDictionary(p => p.First.Id, p => p.Second);
        var start = clock.GetUtcNow();
        return new MockProvider("codex", request =>
        {
            var b = request.Binding;
            var pair = readings[b.Id];
            ImmutableArray<WindowChange> values = [
                new(Short, new(Remaining: pair.Short), start.AddHours(2)),
                new(Weekly, new(Remaining: pair.Week), start.AddDays(4))
            ];
            return new ReadResult.Success(b.Id, b.Generation, b.Pool, request.RequestedAt, values);
        }, clock, latency);
    }
}

public sealed class MockProvider(string client, Func<ReadRequest, ReadResult> scenario,
    TimeProvider clock, TimeSpan latency = default) : IQuotaProvider
{
    public string Client => client;
    public Origin Origin => Origin.Mock;

    public async Task<ReadResult> ReadAsync(ReadRequest request, CancellationToken cancellation)
    {
        if (latency > TimeSpan.Zero)
            await Task.Delay(latency, clock, cancellation).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        return scenario(request);
    }
}
