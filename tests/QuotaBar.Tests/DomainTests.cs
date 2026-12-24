using QuotaBar.Domain;
using QuotaBar.Providers;

namespace QuotaBar.Tests;

public sealed class DomainTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 15, 0, 0, TimeSpan.Zero);

    private static Observation Make(WindowChange change)
    {
        var b = Demo.CreateCatalog().Bindings[0];
        var observation = new Observation(b.Pool, b.Id, b.Generation, Origin.Mock, Now,
            Now, TimeSpan.FromMinutes(15), change);
        observation.Validate();
        return observation;
    }

    [Fact]
    public void MissingZeroAndTinyRemainderAreDistinct()
    {
        var missing = Make(new(Demo.Short, new()));
        Assert.Equal(Freshness.Unknown, missing.StateAt(Now));
        Assert.Null(missing.CurrentPercent(Now));
        Assert.Equal(0m, Make(new(Demo.Short, new(Used: 100))).CurrentPercent(Now));
        Assert.Equal(0.01m, Make(new(Demo.Short, new(Used: 99.99m))).CurrentPercent(Now));
        Assert.Null(Make(new(Demo.Short, new(Used: 100))).Change.UsageAllowed);
    }

    [Fact]
    public void ResetNeverInventsRecoveryAndUsesAbsoluteTime()
    {
        var reset = Now.AddMinutes(10);
        var row = Make(new(Demo.Short, new(Used: 100), reset.ToOffset(TimeSpan.FromHours(-7))));
        Assert.Equal(Freshness.Fresh, row.StateAt(reset.AddTicks(-1)));
        Assert.Equal(Freshness.AwaitingConfirmation, row.StateAt(reset));
        Assert.Null(row.CurrentPercent(reset));
        Assert.Equal(0m, row.Change.RemainingPercent);
    }

    [Fact]
    public void AgeDoesNotDependOnReceptionTime()
    {
        var row = Make(new(Demo.Weekly, new(Remaining: 72))) with { ReceivedAt = Now.AddMinutes(10) };
        Assert.Equal(Freshness.Unknown, row.StateAt(Now.AddSeconds(-1)));
        Assert.Equal(72m, row.CurrentPercent(Now.AddMinutes(14)));
        Assert.Null(row.CurrentPercent(Now.AddMinutes(15)));
        Assert.Equal(Freshness.Stale, row.StateAt(Now.AddMinutes(15)));
    }

    [Theory]
    [InlineData(Unit.Tokens)]
    [InlineData(Unit.Credits)]
    [InlineData(Unit.Requests)]
    public void SupportsArbitraryRollingWindowAndUnknownCaps(Unit unit)
    {
        var key = new WindowKey("fast", WindowKind.Rolling, unit, TimeSpan.FromHours(3));
        Assert.Equal(75m, Make(new(key, new(Used: 10, Limit: 40))).Change.RemainingPercent);
        Assert.Null(Make(new(key, new(Used: 10))).Change.RemainingPercent);
        Assert.Null(Make(new(key, new(Limit: 0))).Change.RemainingPercent);
    }

    [Fact]
    public void BalanceIsNotAPlanPercentage()
    {
        var key = new WindowKey("credit", WindowKind.Balance, Unit.Money, Currency: "USD");
        var row = Make(new(key, new(Remaining: 1.234m)));
        Assert.Equal(1.234m, row.Change.Remaining);
        Assert.Null(row.CurrentPercent(Now));
        Assert.Throws<ArgumentException>(() => Make(new(key, new(), Now)));
        Assert.Throws<ArgumentException>(() => Make(new(key with { Currency = null }, new())));
    }

    [Fact]
    public void RejectsContradictionsAndInvalidPeriods()
    {
        Assert.Throws<ArgumentException>(() => Make(new(Demo.Short, new(Used: 55, Remaining: 50))));
        Assert.Throws<ArgumentException>(() => Make(new(Demo.Short, new(Used: 101))));
        Assert.Throws<ArgumentOutOfRangeException>(() => Make(new(Demo.Short, new(Used: -1))));
        Assert.Throws<ArgumentException>(() => Make(new(Demo.Short, new(), Now, Now)));
        Assert.Throws<ArgumentException>(() => Make(new(Demo.Short with { Unit = Unit.Tokens }, new(Used: 0.1m))));
        Assert.Throws<ArgumentException>(() => Make(new(Demo.Short with { Currency = "USD" }, new())));
        Assert.Throws<ArgumentException>(() => Make(new(Demo.Short with { Duration = TimeSpan.Zero }, new())));
    }
}
