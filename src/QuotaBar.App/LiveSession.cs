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

    internal static void Save<T>(string file, T value, bool overwrite = true)
    {
        var folder = Path.GetDirectoryName(file)!;
        Directory.CreateDirectory(folder);
        var temp = Path.Combine(folder, Guid.NewGuid() + ".tmp");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, value);
                stream.Flush(true);
            }
            File.Move(temp, file, overwrite);
        }
        finally { File.Delete(temp); }
    }

    internal static LocalProfiles LoadOrCreate()
    {
        if (File.Exists(Settings)) return Load();
        var initial = new LocalProfiles([], Guid.NewGuid(), "Claude");
        Save(Settings, initial, false);
        return initial;
    }
}

internal sealed class LiveSession : IBoardSession
{
    private readonly TimeProvider _clock;
    private readonly CancellationTokenSource _stop = new();
    private readonly SqliteQuotaStore _store;
    private QuotaMonitor _monitor;
    private CodexProvider? _codex;
    private readonly IQuotaProvider? _testSource;
    internal LocalProfiles Profiles { get; private set; }
    internal string DirectoryPath { get; }
    private string ProfileFile => Path.Combine(DirectoryPath, "profiles.local.json");
    internal CancellationToken Lifetime => _stop.Token;
    private DateTimeOffset? _attempt;
    private DateTimeOffset? _checkedClaude;
    private DateTimeOffset? _lastEvent;
    internal ReadError ClaudeError { get; private set; }
    internal Func<Guid, CancellationToken, Task<string?>> ClaudeIdentity { get; init; } = ClaudeBridge.IdentityAsync;
    internal Func<CancellationToken, Task<ClaudeReading>> ClaudeUsage { get; init; } = ClaudeBridge.UsageAsync;
    private DateTimeOffset? _polledClaude;
    internal bool ClaudeBlocked => ClaudeError is ReadError.SignInRequired or ReadError.IdentityMismatch or ReadError.Forbidden;
    private int _claudeFailures;
    // Transient CLI failures must not outlive the 15 minute freshness window.
    internal int Interval { get; set; } = 15;
    private int ClaudeInterval => Math.Min(5, Interval);
    private int RetryMinutes => _claudeFailures == 0 ? 0 :
        Math.Min(ClaudeError == ReadError.RateLimited ? 30 : 5, 1 << Math.Min(5, _claudeFailures));
    internal DateTimeOffset? ClaudeRetryAt => _claudeFailures > 0 && !ClaudeBlocked
        ? _polledClaude?.AddMinutes(Math.Max(ClaudeInterval, RetryMinutes)) : null;
    private bool PollDue(double minutes, bool manual = false) => double.IsFinite(minutes) &&
        (_polledClaude == null || Now < _polledClaude || Now - _polledClaude >=
            TimeSpan.FromMinutes(Math.Max(minutes, manual && ClaudeError != ReadError.RateLimited ? 0 : RetryMinutes)));
    private bool VerifyDue => _checkedClaude == null || Now < _checkedClaude || Now - _checkedClaude >= TimeSpan.FromMinutes(5);
    internal bool ClaudeDue => Profiles.ClaudeLink is Guid link && (VerifyDue || PollDue(ClaudeInterval) ||
        (!ClaudeBlocked && ClaudeBridge.Read(DirectoryPath) is { } e && e.Link == link &&
         e.At <= Now && (_lastEvent == null || e.At > _lastEvent)));

    // Local events are read at any time. The account totals come from the CLI at most once per interval.
    internal async Task ImportClaudeAsync(double? interval = null, bool manual = false)
    {
        if (Profiles.ClaudeLink is not Guid link) return;
        bool poll = PollDue(interval ?? ClaudeInterval, manual);
        if (poll) _polledClaude = Now; // A failed attempt also waits for the next interval.
        if (VerifyDue || (poll && Now - _checkedClaude >= TimeSpan.FromSeconds(30)))
        {
            var owner = await ClaudeIdentity(Profiles.ClaudeKey, Lifetime);
            // A successful identity check alone does not mean usage has recovered.
            if (owner == null) ClaudeError = ReadError.SignInRequired;
            else if (owner != Profiles.ClaudeOwner) ClaudeError = ReadError.IdentityMismatch;
            else if (ClaudeBlocked) ClaudeError = ReadError.None;
            _checkedClaude = Now;
        }
        if (ClaudeBlocked) return;
        var item = ClaudeBridge.Read(DirectoryPath);
        if (item != null && item.Link == link && item.At <= Now && !(item.At <= _lastEvent))
            await RecordClaudeAsync(item.At, item.Limits);
        if (!poll) return;
        var reading = await ClaudeUsage(Lifetime);
        if (reading.Limits != null) await RecordClaudeAsync(Now, reading.Limits);
        else if (reading.Error != ReadError.None)
        {
            _claudeFailures = Math.Min(5, _claudeFailures + 1);
            ClaudeError = reading.Error;
        }
    }

    private async Task RecordClaudeAsync(DateTimeOffset at, ClaudeLimits data)
    {
        var result = await _monitor.RecordEventAsync(Profiles.ClaudeKey, at,
            [ClaudeLimits.Change(Demo.Short, data.Short), ClaudeLimits.Change(Demo.Weekly, data.Weekly)]);
        ClaudeError = result.Error;
        if (result.Error != ReadError.None) return;
        _claudeFailures = 0;
        _lastEvent = at;
        if (result.Written > 0) Pools = await _monitor.SnapshotAsync(Lifetime);
    }

    private bool _disposed;
    internal Catalog Catalog => _monitor.Catalog;
    internal IReadOnlyDictionary<Guid, RefreshResult> Results { get; private set; } = new Dictionary<Guid, RefreshResult>();
    public ImmutableArray<PoolSnapshot> Pools { get; private set; } = [];
    public DateTimeOffset Now => _clock.GetUtcNow();
    public DateTimeOffset? LastRefresh { get; private set; }
    internal bool Reading { get; private set; }
    internal double Overlap => _codex?.OverlapMilliseconds ?? 0;
    internal bool Due => !_attempt.HasValue || Now - _attempt >= TimeSpan.FromMinutes(5) || Now < _attempt;
    internal bool BackgroundDue => Profiles.ActiveCount > 0 && (!_attempt.HasValue ||
        Now - _attempt >= TimeSpan.FromMinutes(Interval) || Now < _attempt);
    internal int WaitSeconds => _attempt.HasValue && Now >= _attempt
        ? Math.Max(0, (int)Math.Ceiling(60 - (Now - _attempt.Value).TotalSeconds)) : 0;
    internal bool Complete => Profiles.ActiveCount > 0 && Results.Count == Profiles.ActiveCount
        && Results.Values.All(r => r.Error == ReadError.None)
        && Pools.Take(Profiles.ActiveCount).All(p => p.Windows.Length == 2 && p.Windows.All(w =>
            w.Origin == Origin.Provider && w.CurrentPercent(Now) != null && w.Change.ResetsAt > Now));

    internal LiveSession(LocalProfiles settings, string database, TimeProvider clock, IQuotaProvider? source = null)
    {
        _clock = clock;
        _testSource = source;
        Profiles = settings;
        DirectoryPath = Path.GetDirectoryName(database)!;
        var catalog = settings.Catalog();
        source ??= new CodexProvider(settings, clock);
        _codex = source as CodexProvider;
        _store = SqliteQuotaStore.OpenPersonal(database);
        _monitor = new(catalog, [source], _store, clock, TimeSpan.FromMinutes(15), _stop.Token);
    }

    internal async Task ManageAsync(LocalProfiles next, bool eraseHistory = false)
    {
        if (Reading || next.ClaudeKey != Profiles.ClaudeKey ||
            (Profiles.ClaudeOwner != null && Profiles.ClaudeOwner != next.ClaudeOwner)) throw new InvalidOperationException();
        var catalog = next.Catalog();
        var removed = Profiles.Codex.SingleOrDefault(p => next.Codex.All(n => n.Key != p.Key));
        if (Profiles.Codex.Any(p => next.Codex.Any(n => n.Key == p.Key && n.Stamp != p.Stamp)))
            throw new InvalidDataException("Profile owner changed.");
        var source = _testSource ?? new CodexProvider(next, _clock);
        var monitor = new QuotaMonitor(catalog, [source], _store, _clock, TimeSpan.FromMinutes(15), _stop.Token);
        var failures = await _store.FailuresAsync(_stop.Token);
        var pools = await monitor.SnapshotAsync(_stop.Token);
        var results = failures.Concat(Results.Values).DistinctBy(r => r.BindingId)
            .Where(r => catalog.PollTargets.Any(b => b.Id == r.BindingId)).ToDictionary(r => r.BindingId);
        if (source is CodexProvider provider)
            foreach (var result in results.Values) provider.RestoreFailure(result);
        _stop.Token.ThrowIfCancellationRequested();
        PersonalFiles.Save(ProfileFile, next);
        try
        {
            if (removed != null)
                await _store.ForgetAsync(new PoolKey("openai", removed.Key, removed.Key, "plan"),
                    removed.Key, eraseHistory, _stop.Token);
        }
        catch
        {
            PersonalFiles.Save(ProfileFile, Profiles);
            throw;
        }
        if (next.Codex.Any(n => !n.Archived && Profiles.Codex.All(p => p.Key != n.Key || p.Archived)))
            _attempt = null;
        if (Profiles.ClaudeLink != next.ClaudeLink)
        {
            _lastEvent = _checkedClaude = _polledClaude = null;
            _claudeFailures = 0;
            ClaudeError = ReadError.None;
        }
        Profiles = next;
        _monitor = monitor;
        _codex = source as CodexProvider;
        Pools = pools;
        Results = results;
    }

    public async Task InitializeAsync()
    {
        var failures = await _store.FailuresAsync(_stop.Token);
        Results = failures.Where(r => Catalog.PollTargets.Any(b => b.Id == r.BindingId))
            .ToDictionary(r => r.BindingId);
        foreach (var failure in Results.Values) _codex?.RestoreFailure(failure);
        Pools = await _monitor.SnapshotAsync(_stop.Token);
        var readings = Pools.Take(Profiles.ActiveCount).Select(p => p.Windows.FirstOrDefault()?.ObservedAt).ToArray();
        LastRefresh = readings.Max();
        // Show local data first. The refresh that follows startup reads the CLI.
        await ImportClaudeAsync(double.PositiveInfinity);
    }

    public Task RefreshAsync() => RefreshAsync(false);

    internal async Task RefreshAsync(bool manual)
    {
        if (Reading) return;
        bool codex = WaitSeconds == 0 && Profiles.ActiveCount > 0;
        if (codex) _attempt = Now;
        await ImportClaudeAsync(1, manual);
        if (!codex) return;
        Reading = true;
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
        var binding = Catalog.Bindings.Single(b => b.Id == Profiles.ClaudeKey);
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
