using System.Text.Json;
using QuotaBar.Application;
using QuotaBar.Domain;
using QuotaBar.Providers;

namespace QuotaBar.Tests;

public sealed class CodexTests
{
    private readonly Clock _time = new();
    private static JsonElement Json(string input) => JsonSerializer.Deserialize<JsonElement>(input);
    private static readonly string[] Homes = Enumerable.Range(1, 3)
        .Select(i => Path.GetFullPath("profile" + i)).ToArray();
    private static readonly string[] Aliases = ["A", "B", "C", "Manual"];

    private ClientReading Sample(int n) => new($"user{n}", $"account{n}", CodexProtocol.Fingerprint($"id{n}"),
        _time.Now, [new(Demo.Short, new(Used: 22))], 2, 5);

    [Fact]
    public void ReadsOnlyCodexByDurationAndDoesNotInventResets()
    {
        var data = Json("""
            {"ordinaryUsageAllowed":false,"rateLimits":{},"rateLimitsByLimitId":{
              "other":{"primary":{"usedPercent":90,"windowDurationMins":300}},
              "codex":{"secondary":{"usedPercent":10,"windowDurationMins":300,"resetsAt":null},
              "primary":{"usedPercent":38,"windowDurationMins":10080,"resetsAt":2000000000}}}}
            """);
        var windows = CodexProtocol.Parse(data);
        Assert.Equal(90m, windows[0].RemainingPercent);
        Assert.Null(windows[0].ResetsAt);
        Assert.Equal(62m, windows[1].RemainingPercent);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(2000000000), windows[1].ResetsAt);
        Assert.All(windows, w => Assert.False(w.UsageAllowed));
    }

    [Fact]
    public void OmittedWindowClearsOldDataAndPreservesTrueZero()
    {
        var windows = CodexProtocol.Parse(Json("""
            {"rateLimits":{"primary":{"windowDurationMins":300,"usedPercent":100}}}
            """));
        Assert.Equal(0m, windows[0].RemainingPercent);
        Assert.Null(windows[0].UsageAllowed);
        Assert.Null(windows[1].Value);
    }

    [Theory]
    [InlineData(101, 300)]
    [InlineData(-1, 300)]
    [InlineData(12, 1440)]
    public void RejectsUnsupportedWindowAndBadPercent(int used, int minutes)
    {
        var data = JsonSerializer.SerializeToElement(new
        {
            rateLimits = new { primary = new { windowDurationMins = minutes, usedPercent = used } }
        });
        Assert.Throws<ClientFailure>(() => CodexProtocol.Parse(data));
    }

    [Fact]
    public void RejectsSilentLoginAndAccountDuplicates()
    {
        Assert.Throws<ClientFailure>(() => CodexProtocol.Identity(Json("""{"account":null}""")));
        Assert.Throws<ClientFailure>(() => LocalProfiles.Bind(Homes, Aliases,
            [Sample(1), Sample(2), Sample(3) with { AccountTag = "account1" }]));
        Assert.Throws<ClientFailure>(() => LocalProfiles.Bind(Homes, Aliases,
            [Sample(1), Sample(2), Sample(3) with { LoginTag = "user2" }]));
    }

    [Fact]
    public async Task SwitchIsRejectedAndAnotherProfileStillWorks()
    {
        var profiles = LocalProfiles.Bind(Homes, Aliases, [Sample(1), Sample(2), Sample(3)]);
        var provider = new CodexProvider(profiles, _time, (_, _) => Task.FromResult(Sample(2)));
        var b = profiles.Catalog().Bindings;
        var bad = await provider.ReadAsync(new(b[0], _time.Now), default);
        Assert.Equal(ReadError.IdentityMismatch, Assert.IsType<ReadResult.Failure>(bad).Error);
        var ok = await provider.ReadAsync(new(b[1], _time.Now), default);
        Assert.Equal(b[1].Pool, Assert.IsType<ReadResult.Success>(ok).ConfirmedPool);
    }

    [Theory]
    [InlineData(403, ReadError.Forbidden)]
    [InlineData(401, ReadError.SignInRequired)]
    [InlineData(-32601, ReadError.Incompatible)]
    [InlineData(503, ReadError.Unavailable)]
    public void ClassifiesErrors(int code, ReadError expected)
    {
        Assert.Equal(expected, CodexProtocol.Error(JsonSerializer.SerializeToElement(new { code }), _time.Now).Error);
    }

    [Fact]
    public async Task RetryAfterBlocksEvenManualReadsAndExpiresOnce()
    {
        var profiles = LocalProfiles.Bind(Homes, Aliases, [Sample(1), Sample(2), Sample(3)]);
        int calls = 0;
        var provider = new CodexProvider(profiles, _time, (_, _) =>
        {
            if (++calls == 1) throw CodexProtocol.Error(Json("""{"code":429,"data":{"retryAfterSeconds":240}}"""), _time.Now);
            return Task.FromResult(Sample(1));
        });
        var request = new ReadRequest(profiles.Catalog().Bindings[0], _time.Now);
        var error = Assert.IsType<ReadResult.Failure>(await provider.ReadAsync(request, default));
        Assert.Equal(ReadError.RateLimited, error.Error);
        Assert.Equal(_time.Now.AddMinutes(4), error.RetryAfter);
        var restarted = new CodexProvider(profiles, _time, (_, _) =>
            throw new InvalidOperationException("Should not call the client while paused."));
        restarted.RestoreFailure(new(request.Binding.Id, error.Error, RetryAfter: error.RetryAfter));
        Assert.Equal(error, await restarted.ReadAsync(request, default));
        _time.Now = _time.Now.AddMinutes(3);
        Assert.Equal(error, await provider.ReadAsync(request, default));
        Assert.Equal(1, calls);
        _time.Now = _time.Now.AddHours(8);
        Assert.IsType<ReadResult.Success>(await provider.ReadAsync(request, default));
        Assert.Equal(2, calls);
    }

    [Fact]
    public void AddReconnectAndArchiveRespectOwnerAndCapacity()
    {
        var profiles = LocalProfiles.Bind(Homes, Aliases, [Sample(1), Sample(2), Sample(3)]);
        var home = Path.GetFullPath("fourth");
        var four = profiles.Pair(home, "D", null, Sample(4));
        Assert.Equal(4, four.Catalog().PollTargets.Count());
        Assert.Throws<InvalidDataException>(() => four.Pair(Path.GetFullPath("fifth"), "Extra", null, Sample(5)));
        Assert.Throws<InvalidDataException>(() => profiles.Pair(home, "Again", null, Sample(3)));
        Assert.Throws<InvalidDataException>(() => profiles.Pair(home, "Duplicate", null,
            Sample(5) with { AccountTag = Sample(2).AccountTag }));
        var key = profiles.Codex[0].Key;
        Assert.Throws<InvalidDataException>(() => profiles.Pair(home, "Other", key, Sample(4)));
        var linked = profiles.Pair(home, "First", key, Sample(1));
        Assert.Equal(key, linked.Codex[0].Key);
        Assert.Equal(home, linked.Codex[0].Home);
        var archived = linked with { Codex = linked.Codex.Select(p => p with { Archived = true }).ToArray() };
        Assert.Empty(archived.Catalog().PollTargets);
        Assert.Equal(CaptureMode.Manual, Assert.Single(archived.Catalog().Bindings).Mode);
    }

    [Fact]
    public void ChildGetsOnlyItsOwnProfileAndNoApiKey()
    {
        var info = CodexClient.Options(Homes[1], Path.GetTempPath());
        Assert.Equal(Homes[1], info.Environment["CODEX_HOME"]);
        Assert.False(info.Environment.ContainsKey("OPENAI_API_KEY"));
        Assert.False(info.Environment.ContainsKey("CODEX_API_KEY"));
        Assert.False(info.UseShellExecute);
        Assert.True(info.CreateNoWindow);
        Assert.DoesNotContain(Homes[1], info.ArgumentList);
    }
}
