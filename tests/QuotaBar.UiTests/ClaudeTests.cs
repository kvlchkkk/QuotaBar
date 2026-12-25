using System.IO;
using System.Text;
using System.Text.Json;
using QuotaBar.App;
using QuotaBar.Application;
using QuotaBar.Domain;
using QuotaBar.Providers;

namespace QuotaBar.UiTests;

public sealed class ClaudeTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("QuotaBar-claude-");
    private readonly LiveSessionTests.Clock _clock = new();
    private readonly LocalProfiles _profiles = new([], Guid.NewGuid(), "Claude", new string('A', 64), Guid.NewGuid());
    private string? _owner = new string('A', 64);
    private string Database => Path.Combine(_root.FullName, "q.sqlite3");
    private LiveSession Open() => new(_profiles, Database, _clock)
    {
        ClaudeIdentity = (_, _) => Task.FromResult(_owner)
    };
    public void Dispose() => _root.Delete(true);

    private byte[] Input() => JsonSerializer.SerializeToUtf8Bytes(new
    {
        cwd = "private-path", transcript_path = "secret",
        rate_limits = new
        {
            five_hour = new { used_percentage = 21.5, resets_at = _clock.Time.AddMinutes(8).ToUnixTimeSeconds() },
            seven_day = new { used_percentage = 100, resets_at = _clock.Time.AddDays(4).ToUnixTimeSeconds() }
        }
    });
    private void Send(ClaudeLimits limits, Guid? link = null) =>
        PersonalFiles.Save(ClaudeBridge.Inbox(_root.FullName), new ClaudeEvent(link ?? _profiles.ClaudeLink!.Value, _clock.Time, limits));

    [Fact]
    public async Task StatusLineToBarChecksOwnerAndKeepsOnlyNormalizedSnapshot()
    {
        var link = _profiles.ClaudeLink!.Value;
        var stream = Input();
        using var output = new StringWriter();
        Task Run() => ClaudeBridge.CollectAsync(link, _root.FullName, () => _profiles,
            (_, _) => Task.FromResult(_owner), new MemoryStream(stream), output, _clock);
        _owner = null;
        await Run();
        Assert.Null(ClaudeBridge.Read(_root.FullName));
        _owner = _profiles.ClaudeOwner;
        var first = _clock.Time;
        await Run();
        _clock.Time = _clock.Time.AddMinutes(2);
        await Run();
        Assert.Equal(first, ClaudeBridge.Read(_root.FullName)!.At);
        Assert.DoesNotContain("private-path", File.ReadAllText(ClaudeBridge.Inbox(_root.FullName)));
        Assert.DoesNotContain("secret", output.ToString());
        using var session = Open();
        await session.InitializeAsync();
        var bar = BarCell.Build(BoardModel.Build(session, true, false), new(Group: BarGroup.Claude), true);
        Assert.Equal(78.5m, Assert.Single(bar).Main.Remaining);
        Assert.Contains("Claude Code", bar[0].Hint);
    }

    [Fact]
    public void OwnerRequiresConfirmedClaudeLoginAndScope()
    {
        var key = _profiles.ClaudeKey;
        const string login = """{"loggedIn":true,"authMethod":"claude.ai","email":"a@example.org","orgId":"first"}""";
        var id = ClaudeLimits.Owner(login, key);
        Assert.Equal(64, id?.Length);
        Assert.DoesNotContain("example", id!);
        Assert.NotEqual(id, ClaudeLimits.Owner(login.Replace("first", "second"), key));
        Assert.NotEqual(id, ClaudeLimits.Owner(login.Replace("a@", "b@"), key));
        Assert.Null(ClaudeLimits.Owner(login.Replace("true", "false"), key));
        Assert.Null(ClaudeLimits.Owner(login.Replace("claude.ai", "api_key"), key));
    }

    [Fact]
    public void MissingMalformedOrExpiredIsNotZero()
    {
        Assert.Null(ClaudeLimits.Parse("{"u8.ToArray(), _clock.Time));
        Assert.Null(ClaudeLimits.Parse("{}"u8.ToArray(), _clock.Time));
        Assert.Null(ClaudeLimits.Parse(Input(), _clock.Time.AddDays(8)));
        Assert.Null(ClaudeLimits.Parse(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Input()).Replace("21.5", "101")), _clock.Time));
        var one = ClaudeLimits.Parse(Input(), _clock.Time.AddHours(1))!;
        Assert.Null(one.Short);
        Assert.Equal(100, one.Weekly!.Used);
    }

    [Fact]
    public void PreserveCustomCommandAndOtherSettings()
    {
        string path = Path.Combine(_root.FullName, "settings.json");
        const string exe = @"C:\Test App\QuotaBar.exe";
        Guid id = Guid.NewGuid();
        File.WriteAllText(path, """{"theme":"dark"}""");
        var rollback = ClaudeBridge.Configure(path, exe, id, true);
        using var settings = JsonDocument.Parse(File.ReadAllText(path));
        Assert.Equal("dark", settings.RootElement.GetProperty("theme").GetString());
        Assert.Contains("--claude-status", settings.RootElement.GetProperty("statusLine").GetProperty("command").GetString());
        rollback();
        Assert.Equal("""{"theme":"dark"}""", File.ReadAllText(path));
        ClaudeBridge.Configure(path, exe, id, true);
        ClaudeBridge.Configure(path, exe, id, false);
        Assert.DoesNotContain("statusLine", File.ReadAllText(path));
        const string other = """{"statusLine":{"type":"command","command":"custom"}}""";
        File.WriteAllText(path, other);
        Assert.Throws<InvalidOperationException>(() => ClaudeBridge.Configure(path, exe, id, true));
        ClaudeBridge.Configure(path, exe, id, false);
        Assert.Equal(other, File.ReadAllText(path));
    }

    [Fact]
    public async Task BarReceivesSinglePoolWithoutCodexAndPreservesTimeOnReplay()
    {
        var limits = ClaudeLimits.Parse(Input(), _clock.Time)!;
        Send(limits);
        Assert.DoesNotContain("secret", File.ReadAllText(ClaudeBridge.Inbox(_root.FullName)));
        var at = _clock.Time;
        using (var session = Open())
        {
            await session.InitializeAsync();
            var board = BoardModel.Build(session, false, false);
            var card = Assert.Single(BarCell.Build(board, new(Group: BarGroup.Claude), false)).Profile;
            Assert.Equal(78.5m, card.Short.Remaining);
            Assert.Equal(0m, card.Weekly.Remaining);
            Assert.Equal(at.AddMinutes(8), card.Short.Deadline);
            Assert.StartsWith("Claude Code", card.Source);
            Assert.Empty(session.Catalog.PollTargets);
            _clock.Time = at.AddMinutes(2);
            await session.ImportClaudeAsync();
            Assert.All(Assert.Single(session.Pools).Windows, w => Assert.Equal(at, w.ObservedAt));
        }
        _clock.Time = at.AddMinutes(9);
        using var restored = Open();
        await restored.InitializeAsync();
        var after = Assert.Single(BoardModel.Build(restored, false, false).Cards);
        Assert.Null(after.Short.Remaining);
        Assert.Equal(0m, after.Weekly.Remaining);
        Assert.Equal("Ждём данных", after.Note);
        _clock.Time = at.AddMinutes(16);
        Assert.Null(Assert.Single(BoardModel.Build(restored, true, false).Cards).Weekly.Remaining);
    }

    [Fact]
    public async Task RejectOtherLinkOwnerAndSignOutThenRespectManualAndPartial()
    {
        var data = ClaudeLimits.Parse(Input(), _clock.Time)!;
        Send(data, Guid.NewGuid());
        using var session = Open();
        await session.InitializeAsync();
        Assert.Empty(Assert.Single(session.Pools).Windows);
        Send(data);
        Assert.True(session.ClaudeDue);
        await session.ImportClaudeAsync();
        _owner = new string('B', 64);
        _clock.Time = _clock.Time.AddMinutes(5);
        await session.ImportClaudeAsync();
        Assert.Equal(ReadError.IdentityMismatch, session.ClaudeError);
        Assert.Null(Assert.Single(BoardModel.Build(session, true, false).Cards).Weekly.Remaining);
        _owner = null;
        _clock.Time = _clock.Time.AddMinutes(5);
        await session.ImportClaudeAsync();
        Assert.Equal(ReadError.SignInRequired, session.ClaudeError);
        await session.SetManualAsync(55, 33);
        _clock.Time = _clock.Time.AddMinutes(5);
        _owner = _profiles.ClaudeOwner;
        await session.ImportClaudeAsync();
        Assert.Equal(55m, Assert.Single(BoardModel.Build(session, true, false).Cards).Short.Remaining);
        _clock.Time = _clock.Time.AddMinutes(1);
        Send(data with { Short = null });
        await session.ImportClaudeAsync();
        var card = Assert.Single(BoardModel.Build(session, true, false).Cards);
        Assert.Null(card.Short.Remaining);
        Assert.Equal("Partial", card.Note);
        Assert.Equal(0m, card.Weekly.Remaining);
        await session.ManageAsync(_profiles with { ClaudeLink = null });
        Assert.Empty(Assert.Single(session.Pools).Windows);
    }
}
