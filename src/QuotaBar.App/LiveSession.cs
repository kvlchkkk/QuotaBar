using System.Collections.Immutable;
using System.IO;
using System.Text.Json;
using QuotaBar.Application;
using QuotaBar.Domain;
using QuotaBar.Providers;
using QuotaBar.Storage;

namespace QuotaBar.App;

public interface IBoardSession : IDisposable
{
    DateTimeOffset Now { get; }
    DateTimeOffset? LastRefresh { get; }
    ImmutableArray<PoolSnapshot> Pools { get; }
    Task InitializeAsync();
    Task RefreshAsync();
    Task SetManualAsync(int session, int weekly);
}

internal static class PersonalFiles
{
    internal static readonly string Root = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "QuotaBar");
    internal static string Settings => Path.Combine(Root, "profiles.local.json");
    internal static string Database => Path.Combine(Root, "quotas.sqlite3");

    private sealed record Setup(string[] Homes, string[] Aliases);

    internal static async Task ConnectAsync(string path)
    {
        if (File.Exists(Settings)) throw new InvalidOperationException("Already connected.");
        var setup = JsonSerializer.Deserialize<Setup>(await File.ReadAllTextAsync(path))
            ?? throw new InvalidDataException();
        var profiles = await LocalProfiles.ConnectAsync(setup.Homes, setup.Aliases, CancellationToken.None);
        Directory.CreateDirectory(Root);
        var temp = Path.Combine(Root, Guid.NewGuid() + ".tmp");
        try
        {
            await File.WriteAllBytesAsync(temp, JsonSerializer.SerializeToUtf8Bytes(profiles));
            File.Move(temp, Settings);
        }
        finally { File.Delete(temp); }
    }

    internal static LocalProfiles Load() =>
        JsonSerializer.Deserialize<LocalProfiles>(File.ReadAllBytes(Settings)) ?? throw new InvalidDataException();
}

internal sealed class LiveSession : IBoardSession
{
    private readonly TimeProvider _clock;
    private readonly CancellationTokenSource _stop = new();
    private readonly SqliteQuotaStore _store;
    private readonly QuotaMonitor _monitor;
    private readonly CodexProvider? _codex;
    private DateTimeOffset? _attempt;
    private bool _disposed;
    internal Catalog Catalog => _monitor.Catalog;
    internal IReadOnlyDictionary<Guid, RefreshResult> Results { get; private set; } = new Dictionary<Guid, RefreshResult>();
    public ImmutableArray<PoolSnapshot> Pools { get; private set; } = [];
    public DateTimeOffset Now => _clock.GetUtcNow();
    public DateTimeOffset? LastRefresh { get; private set; }
    internal bool Reading { get; private set; }
    internal double Overlap => _codex?.OverlapMilliseconds ?? 0;
    internal bool Due => !_attempt.HasValue || Now - _attempt >= TimeSpan.FromMinutes(5) || Now < _attempt;
    internal int WaitSeconds => _attempt.HasValue && Now >= _attempt
        ? Math.Max(0, (int)Math.Ceiling(60 - (Now - _attempt.Value).TotalSeconds)) : 0;
    internal bool Complete => Results.Count == 3 && Results.Values.All(r => r.Error == ReadError.None)
        && Pools.Take(3).All(p => p.Windows.Length == 2 && p.Windows.All(w =>
            w.Origin == Origin.Provider && w.CurrentPercent(Now) != null && w.Change.ResetsAt > Now));

    internal LiveSession(LocalProfiles settings, string database, TimeProvider clock, IQuotaProvider? source = null)
    {
        _clock = clock;
        var catalog = settings.Catalog();
        source ??= new CodexProvider(settings, clock);
        _codex = source as CodexProvider;
        _store = SqliteQuotaStore.OpenPersonal(database);
        _monitor = new(catalog, [source], _store, clock, TimeSpan.FromMinutes(15), _stop.Token);
    }

    public async Task InitializeAsync()
    {
        var failures = await _store.FailuresAsync(_stop.Token);
        Results = failures.Where(r => Catalog.PollTargets.Any(b => b.Id == r.BindingId))
            .ToDictionary(r => r.BindingId);
        foreach (var failure in Results.Values) _codex?.RestoreFailure(failure);
        Pools = await _monitor.SnapshotAsync(_stop.Token);
        var readings = Pools.Take(3).Select(p => p.Windows.FirstOrDefault()?.ObservedAt).ToArray();
        LastRefresh = readings.Max();
    }

    public async Task RefreshAsync()
    {
        if (Reading || WaitSeconds > 0) return;
        Reading = true;
        _attempt = Now;
        try
        {
            var results = await _monitor.RefreshAsync(_stop.Token);
            // A later network failure cannot revalidate the owner of a rejected cache entry.
            Results = results.Select(r => r.Error != ReadError.None &&
                Results.GetValueOrDefault(r.BindingId)?.Error is ReadError.IdentityMismatch or ReadError.SignInRequired or ReadError.Forbidden
                ? r with { Error = Results[r.BindingId].Error } : r).ToDictionary(r => r.BindingId);
            await _store.SaveResultsAsync(Results.Values, _stop.Token);
            Pools = await _monitor.SnapshotAsync(_stop.Token);
            if (results.Any(r => r.Error == ReadError.None)) LastRefresh = Now;
        }
        finally { Reading = false; }
    }

    public async Task SetManualAsync(int session, int weekly)
    {
        var binding = Catalog.Bindings.Single(b => b.Mode == CaptureMode.Manual);
        var result = await _monitor.RecordManualAsync(binding.Id, Now,
            [new(Demo.Short, new(Remaining: session)), new(Demo.Weekly, new(Remaining: weekly))], _stop.Token);
        if (result.Error != ReadError.None) throw new InvalidOperationException("Manual entry failed.");
        Pools = await _monitor.SnapshotAsync(_stop.Token);
    }

    internal void Cancel() => _stop.Cancel();
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stop.Cancel();
        _stop.Dispose();
        _store.Dispose();
    }
}
