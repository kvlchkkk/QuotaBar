using System.Collections.Immutable;
using QuotaBar.Domain;

namespace QuotaBar.Application;

public enum ReadError
{
    None, Offline, SignInRequired, Forbidden, RateLimited, Timeout, Incompatible,
    IdentityMismatch, InvalidData, Unavailable, StorageFailure
}

public sealed record ReadRequest(Binding Binding, DateTimeOffset RequestedAt);
public sealed record PoolSnapshot(PoolKey Pool, ImmutableArray<Binding> Sources,
    ImmutableArray<Observation> Windows);
public abstract record ReadResult
{
    public sealed record Success(Guid BindingId, long Generation, PoolKey ConfirmedPool,
        DateTimeOffset ObservedAt, ImmutableArray<WindowChange> Changes) : ReadResult;
    public sealed record Failure(ReadError Error, DateTimeOffset? RetryAfter = null) : ReadResult;
}

public interface IQuotaProvider
{
    string Client { get; }
    Origin Origin { get; }
    Task<ReadResult> ReadAsync(ReadRequest request, CancellationToken cancellation);
}

public sealed record RefreshResult(Guid BindingId, ReadError Error, int Written = 0,
    DateTimeOffset? RetryAfter = null);

public interface IQuotaStore
{
    Dataset Dataset { get; }
    Task<int> AppendAsync(ObservationBatch batch, CancellationToken cancellation = default);
    Task<IReadOnlyList<Observation>> CurrentAsync(CancellationToken cancellation = default);
}

public sealed class ObservationBatch
{
    public ImmutableArray<Observation> Items { get; }

    public ObservationBatch(Binding source, Origin origin, DateTimeOffset observedAt,
        DateTimeOffset receivedAt, TimeSpan lifetime, IEnumerable<WindowChange> changes)
    {
        if (source.Mode == CaptureMode.Event ? origin == Origin.Mock :
            (source.Mode == CaptureMode.Manual) != (origin == Origin.Manual))
            throw new ArgumentException("Source does not support this capture mode.");
        var keys = new HashSet<WindowKey>();
        var items = ImmutableArray.CreateBuilder<Observation>();
        foreach (var change in changes)
        {
            ArgumentNullException.ThrowIfNull(change);
            if (!keys.Add(change.Key))
                throw new ArgumentException("Duplicate window in a single response.");
            var normalized = change with
            {
                ResetsAt = change.ResetsAt?.ToUniversalTime(),
                StartsAt = change.StartsAt?.ToUniversalTime()
            };
            var item = new Observation(source.Pool, source.Id, source.Generation, origin,
                observedAt.ToUniversalTime(), receivedAt.ToUniversalTime(), lifetime, normalized);
            item.Validate();
            items.Add(item);
        }
        if (items.Count == 0)
            throw new ArgumentException("No observations supplied.");
        Items = items.ToImmutable();
    }
}
