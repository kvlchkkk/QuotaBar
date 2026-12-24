using System.Text.Json.Serialization;

namespace QuotaBar.Domain;

// Persisted discriminators. Never renumber existing values.
public enum Unit { Percent = 0, Requests = 1, Tokens = 2, Credits = 3, Money = 4 }
public enum WindowKind { Fixed = 0, Rolling = 1, Calendar = 2, Balance = 3 }
public enum Freshness { Unknown, Fresh, Stale, AwaitingConfirmation }

public sealed record WindowKey(string Code, WindowKind Kind, Unit Unit,
    TimeSpan? Duration = null, string? Currency = null)
{
    public void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(Code);
        if (!Enum.IsDefined(Kind) || !Enum.IsDefined(Unit) || Duration <= TimeSpan.Zero ||
            (Kind == WindowKind.Balance && Duration != null))
            throw new ArgumentException("Invalid quota window.");
        if (Unit == Unit.Money
            ? Currency is not { Length: 3 } || Currency.Any(c => c is < 'A' or > 'Z')
            : Currency != null)
            throw new ArgumentException("Currency must be specified only for money.");
    }
}

public sealed record Amount(decimal? Used = null, decimal? Limit = null, decimal? Remaining = null)
{
    internal void Validate(Unit unit)
    {
        if (Used < 0 || Limit < 0 || Remaining < 0)
            throw new ArgumentOutOfRangeException(nameof(Used), "Negative quota.");
        var cap = unit == Unit.Percent ? 100m : Limit;
        if ((unit == Unit.Percent && Limit is not null and not 100m) ||
            Used > cap || Remaining > cap ||
            (Used.HasValue && Remaining.HasValue && cap.HasValue && cap - Used != Remaining))
            throw new ArgumentException("Conflicting quota amounts.");
        if (unit is Unit.Requests or Unit.Tokens &&
            new[] { Used, Limit, Remaining }.Any(n => n is decimal d && d != decimal.Truncate(d)))
            throw new ArgumentException("A count must be an integer.");
    }
}

// A null amount explicitly removes a window. An empty Amount means unknown.
public sealed record WindowChange(WindowKey Key, Amount? Value, DateTimeOffset? ResetsAt = null,
    DateTimeOffset? StartsAt = null, bool? UsageAllowed = null)
{
    public void Validate()
    {
        ArgumentNullException.ThrowIfNull(Key);
        Key.Validate();
        if (StartsAt >= ResetsAt || (Key.Kind == WindowKind.Balance && ResetsAt != null))
            throw new ArgumentException("Invalid period.");
        if (Value == null && (ResetsAt != null || StartsAt != null || UsageAllowed != null))
            throw new ArgumentException("Removal must not contain data.");
        Value?.Validate(Key.Unit);
    }

    private decimal? Cap => Key.Unit == Unit.Percent ? 100m : Value?.Limit;

    [JsonIgnore]
    public decimal? Remaining => Value?.Remaining ?? (Cap > 0 ? Cap - Value?.Used : null);

    [JsonIgnore]
    public decimal? RemainingPercent => Cap > 0 ? Remaining / Cap * 100m : null;
}

public sealed record Observation(PoolKey Pool, Guid BindingId, long Generation, Origin Origin,
    DateTimeOffset ObservedAt, DateTimeOffset ReceivedAt, TimeSpan Lifetime, WindowChange Change)
{
    public void Validate()
    {
        Pool.Validate();
        Change.Validate();
        if (!Enum.IsDefined(Origin) || BindingId == Guid.Empty || Generation < 1 ||
            ObservedAt > ReceivedAt || Lifetime <= TimeSpan.Zero)
            throw new ArgumentException("Invalid observation metadata.");
    }

    public Freshness StateAt(DateTimeOffset now)
    {
        if (Change.Value == null || now < ObservedAt)
            return Freshness.Unknown;
        if (Change.ResetsAt <= now)
            return Freshness.AwaitingConfirmation;
        if (Change.Remaining == null && Change.Value.Used == null)
            return Freshness.Unknown;
        return now - ObservedAt >= Lifetime ? Freshness.Stale : Freshness.Fresh;
    }

    public decimal? CurrentPercent(DateTimeOffset now) =>
        StateAt(now) == Freshness.Fresh ? Change.RemainingPercent : null;
}
