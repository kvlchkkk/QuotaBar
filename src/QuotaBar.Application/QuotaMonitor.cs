using System.Collections.Concurrent;
using System.Collections.Immutable;
using QuotaBar.Domain;

namespace QuotaBar.Application;

// One immutable catalog per monitor. The host owns the lifetime cancellation token.
public sealed class QuotaMonitor
{
    private readonly IQuotaStore _store;
    private readonly TimeProvider _clock;
    private readonly TimeSpan _freshFor;
    private readonly CancellationToken _lifetime;
    private readonly Dictionary<string, IQuotaProvider> _providers;
    private readonly ConcurrentDictionary<PoolKey, Lazy<Task<RefreshResult>>> _pending = new();

    public Catalog Catalog { get; }

    public QuotaMonitor(Catalog catalog, IEnumerable<IQuotaProvider> providers, IQuotaStore store,
        TimeProvider clock, TimeSpan freshFor, CancellationToken lifetime = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(freshFor, TimeSpan.Zero);
        Catalog = catalog;
        _store = store;
        _clock = clock;
        _freshFor = freshFor;
        _lifetime = lifetime;
        _providers = providers.ToDictionary(p => p.Client, StringComparer.Ordinal);
        var required = store.Dataset == Dataset.Demo ? Origin.Mock : Origin.Provider;
        if (_providers.Values.Any(p => p.Origin != required))
            throw new ArgumentException("Provider and storage environments differ.");
    }

    public async Task<ImmutableArray<PoolSnapshot>> SnapshotAsync(CancellationToken cancellation = default)
    {
        var records = await _store.CurrentAsync(cancellation).ConfigureAwait(false);
        var active = Catalog.Bindings.ToDictionary(b => b.Id);
        var windows = records.Where(o => active.TryGetValue(o.BindingId, out var source)
            && source.Generation == o.Generation && source.Pool == o.Pool
            && (source.Mode == CaptureMode.Event ? o.Origin != Origin.Mock :
                (source.Mode == CaptureMode.Manual) == (o.Origin == Origin.Manual)))
            .ToLookup(o => o.Pool);
        return [.. Catalog.Bindings.GroupBy(b => b.Pool)
            .Select(g => new PoolSnapshot(g.Key, [.. g], [.. windows[g.Key]]))];
    }

    // Caller cancellation detaches a single observer. Lifetime cancellation stops the shared read.
    public Task<RefreshResult[]> RefreshAsync(CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        _lifetime.ThrowIfCancellationRequested();
        return Task.WhenAll(Catalog.PollTargets.Select(b => _pending.GetOrAdd(b.Pool,
            _ => new Lazy<Task<RefreshResult>>(() => ReadOnceAsync(b))).Value.WaitAsync(cancellation)));
    }

    private async Task<RefreshResult> ReadOnceAsync(Binding source)
    {
        try
        {
            if (!_providers.TryGetValue(source.Client, out var provider))
                return new(source.Id, ReadError.Unavailable);

            ReadResult response;
            try
            {
                response = await provider.ReadAsync(new(source, _clock.GetUtcNow()), _lifetime)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { throw; }
            catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
            {
                return new(source.Id, ReadError.Timeout);
            }
            catch (Exception)
            {
                // A failed adapter must not leak its raw exception or interrupt other accounts.
                return new(source.Id, ReadError.Unavailable);
            }

            _lifetime.ThrowIfCancellationRequested();
            if (response is ReadResult.Failure failure)
                return new(source.Id, failure.Error == ReadError.None ? ReadError.InvalidData :
                    failure.Error, RetryAfter: failure.RetryAfter);
            if (response is not ReadResult.Success data || data.Changes.IsDefaultOrEmpty)
                return new(source.Id, ReadError.InvalidData);
            if (data.BindingId != source.Id || data.Generation != source.Generation ||
                data.ConfirmedPool != source.Pool)
                return new(source.Id, ReadError.IdentityMismatch);

            return await WriteAsync(source, provider.Origin, data.ObservedAt, data.Changes, _lifetime)
                .ConfigureAwait(false);
        }
        finally
        {
            _pending.TryRemove(source.Pool, out _);
        }
    }

    public async Task<RefreshResult> RecordManualAsync(Guid bindingId, DateTimeOffset observedAt,
        ImmutableArray<WindowChange> changes, CancellationToken cancellation = default)
    {
        var binding = Catalog.Find(bindingId);
        if (binding.Mode == CaptureMode.Pull)
            return new(bindingId, ReadError.Forbidden);
        if (changes.IsDefaultOrEmpty)
            return new(bindingId, ReadError.InvalidData);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetime, cancellation);
        return await WriteAsync(binding, Origin.Manual, observedAt, changes, linked.Token)
            .ConfigureAwait(false);
    }

    public Task<RefreshResult> RecordEventAsync(Guid bindingId, DateTimeOffset observedAt,
        ImmutableArray<WindowChange> changes)
    {
        var binding = Catalog.Find(bindingId);
        if (binding.Mode != CaptureMode.Event || _store.Dataset != Dataset.Personal)
            return Task.FromResult(new RefreshResult(bindingId, ReadError.Forbidden));
        return WriteAsync(binding, Origin.Provider, observedAt, changes, _lifetime);
    }

    private async Task<RefreshResult> WriteAsync(Binding source, Origin origin,
        DateTimeOffset observedAt, ImmutableArray<WindowChange> changes, CancellationToken cancellation)
    {
        try
        {
            cancellation.ThrowIfCancellationRequested();
            var batch = new ObservationBatch(source, origin, observedAt, _clock.GetUtcNow(),
                _freshFor, changes);
            int count = await _store.AppendAsync(batch, cancellation).ConfigureAwait(false);
            return new(source.Id, ReadError.None, count);
        }
        catch (ArgumentException) { return new(source.Id, ReadError.InvalidData); }
        catch (IOException) { return new(source.Id, ReadError.StorageFailure); }
    }
}
