using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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
    private ClaudeReading _usage = new(null);
    private int _polls;
    private string Database => Path.Combine(_root.FullName, "q.sqlite3");
    private LiveSession Open() => new(_profiles, Database, _clock)
    {
        ClaudeIdentity = (_, _) => Task.FromResult(_owner),
        ClaudeUsage = _ => { _polls++; return Task.FromResult(_usage); }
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
    public Task LinkedTileRoutesLeftClickToDesktopAndRightClickToLimits() => PrototypeTests.RunSta(async () =>
    {
        Send(ClaudeLimits.Parse(Input(), _clock.Time)!);
        using var session = Open();
        await session.InitializeAsync();
        await session.ManageAsync(_profiles with { ClaudeAlias = "Codex" });
        var target = Assert.IsType<ClaudeDesktop>(DesktopChat.ForCard(session, _profiles.ClaudeKey));
        Assert.Equal(_profiles.ClaudeLink, target.Link);
        Assert.Null(DesktopChat.ForCard(session, Guid.NewGuid()));

        var face = new BarFace();
        var tiles = (StackPanel)face.FindName("Tiles");
        Guid? chat = null, details = null;
        face.OpenChat += key => chat = key;
        face.OpenCard += key => details = key;
        foreach (var position in new int?[] { null, 50 })
        foreach (var view in Enum.GetValues<BarView>())
        {
            bool english = position == null;
            var board = BoardModel.Build(session, english, privacy: !english);
            face.Render(board, new(Group: BarGroup.Claude, TaskbarPosition: position), Palette.Dark, english, false, view);
            var button = (Button)tiles.Children[0];
            Assert.Contains(english ? "Open Claude Desktop" : "Открыть Claude Desktop", (string)button.ToolTip);
            if (!english) Assert.DoesNotContain("Codex", (string)button.ToolTip);
            chat = details = null;
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(_profiles.ClaudeKey, chat);
            Assert.Null(details);
            chat = null;
            button.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Right)
                { RoutedEvent = UIElement.MouseRightButtonUpEvent });
            Assert.Equal(_profiles.ClaudeKey, details);
            Assert.Null(chat);
        }
        Assert.Equal(0, _polls);
        await session.ManageAsync(_profiles with { ClaudeLink = Guid.NewGuid() });
        Assert.NotEqual<DesktopChat>(target, DesktopChat.ForCard(session, _profiles.ClaudeKey));
    });

    [Fact]
    public async Task DisconnectedTileStillConnectsOrEditsManualLimits()
    {
        using var session = Open();
        await session.InitializeAsync();
        await session.ManageAsync(_profiles with { ClaudeLink = null });
        BarCell Tile() => Assert.Single(BarCell.Build(BoardModel.Build(session, true, false), new(), true));
        Assert.Null(Tile().Profile.ChatApp);
        Assert.Contains("Click to connect", Tile().Hint);
        await session.SetManualAsync(55, 33);
        Assert.Null(Tile().Profile.ChatApp);
        Assert.Contains("Click for manual entry", Tile().Hint);
    }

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

    private string Usage(string shortWindow, string type = "success") =>
        """{"type":"control_response","response":{"subtype":"TYPE","request_id":"usage","response":{"rate_limits":{"five_hour":SHORT,"seven_day":{"utilization":86,"resets_at":"WEEK"},"seven_day_opus":null}}}}"""
            .Replace("TYPE", type).Replace("SHORT", shortWindow).Replace("WEEK", _clock.Time.AddDays(4).ToString("O"));

    [Fact]
    public void UsageReplyKeepsUntouchedWindowAndRejectsForeignLines()
    {
        var now = _clock.Time;
        string active = $$"""{"utilization":77,"resets_at":"{{now.AddHours(3):O}}"}""";
        var full = ClaudeLimits.ParseUsage(Usage(active), "usage", now)!;
        Assert.Equal(77, full.Limits!.Short!.Used);
        Assert.Equal(now.AddHours(3), full.Limits.Short.Reset);
        Assert.Equal(86, full.Limits.Weekly!.Used);
        var idle = ClaudeLimits.ParseUsage(Usage("""{"utilization":0,"resets_at":null}"""), "usage", now)!;
        Assert.Equal(new ClaudeWindow(0, null), idle.Limits!.Short);
        Assert.Null(ClaudeLimits.ParseUsage(Usage("null"), "usage", now)!.Limits!.Short);
        Assert.Null(ClaudeLimits.ParseUsage(Usage(active), "other", now));
        Assert.Null(ClaudeLimits.ParseUsage("""{"type":"system"}""", "usage", now));
        Assert.Equal(ReadError.Incompatible, ClaudeLimits.ParseUsage(Usage(active, "error"), "usage", now)!.Error);
        Assert.Equal(ReadError.InvalidData, ClaudeLimits.ParseUsage("{", "usage", now)!.Error);
    }

    [Fact]
    public async Task DirectUsageWorksWithoutStatusLineAndSurvivesFailure()
    {
        _usage = new(new(new(0, null), new(86, _clock.Time.AddDays(4))));
        using var session = Open();
        await session.InitializeAsync();
        Assert.Equal(0, _polls);
        Assert.True(session.ClaudeDue);
        await session.RefreshAsync();
        Card Read() => Assert.Single(BoardModel.Build(session, true, false).Cards);
        Assert.Equal(100m, Read().Short.Remaining);
        Assert.Equal(14m, Read().Weekly.Remaining);
        Assert.Equal("5h", Read().Short.Brief); // Not started, so no countdown yet.
        Assert.Equal("4d\u20090h", Read().Weekly.Brief);
        await session.RefreshAsync();
        Assert.Equal(1, _polls);
        Assert.False(session.ClaudeDue);
        _clock.Time = _clock.Time.AddMinutes(5);
        Assert.True(session.ClaudeDue);
        _usage = new(null, ReadError.Timeout);
        await session.ImportClaudeAsync();
        Assert.Equal("Timeout", Read().Note);
        Assert.Equal(14m, Read().Weekly.Remaining);
        Assert.False(session.ClaudeDue);
        _clock.Time = _clock.Time.AddMinutes(5);
        _owner = new string('B', 64);
        await session.ImportClaudeAsync();
        Assert.Equal(2, _polls);
        Assert.Null(Read().Weekly.Remaining);
    }

    [Fact]
    public async Task MinuteIntervalPollsEachMinuteAndBacksOffAfterFailures()
    {
        _usage = new(new(new(10, _clock.Time.AddHours(3)), new(20, _clock.Time.AddDays(4))));
        using var session = Open();
        session.Interval = 1;
        await session.InitializeAsync();
        async Task Minutes(int count)
        {
            for (int i = 0; i < count; i++)
            {
                _clock.Time = _clock.Time.AddMinutes(1);
                await session.RefreshAsync();
            }
        }
        await session.RefreshAsync();
        await Minutes(5);
        Assert.Equal(6, _polls);
        Assert.False(session.ClaudeDue);
        _usage = new(null, ReadError.Unavailable);
        await Minutes(1);
        Assert.Equal(7, _polls);
        await Minutes(11); // Transient failures wait 2, 4 and at most 5 minutes.
        Assert.Equal(10, _polls);
        _usage = new(new(null, new(20, _clock.Time.AddDays(4))));
        await Minutes(5);
        Assert.Equal(11, _polls);
        await Minutes(3);
        Assert.Equal(14, _polls);
        Assert.Equal(ReadError.None, session.ClaudeError);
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
    public async Task ManualUsageRetryStillRespectsMinuteAndIdentity()
    {
        using var session = Open();
        session.Interval = 1;
        await session.InitializeAsync();
        _usage = new(null, ReadError.Timeout);
        await session.RefreshAsync();
        await session.RefreshAsync(manual: true);
        Assert.Equal(1, _polls);
        _clock.Time = _clock.Time.AddMinutes(1);
        await session.RefreshAsync();
        Assert.Equal(1, _polls);
        _usage = new(new(new(3, _clock.Time.AddHours(2)), null));
        await session.RefreshAsync(manual: true);
        Assert.Equal(2, _polls);
        Assert.Null(session.ClaudeRetryAt);
        Assert.Equal(97m, Assert.Single(BoardModel.Build(session, true, false).Cards).Short.Remaining);
        _owner = null;
        _clock.Time = _clock.Time.AddMinutes(1);
        await session.RefreshAsync(manual: true);
        Assert.Equal(2, _polls);
        Assert.True(session.ClaudeBlocked);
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
            Assert.Equal("8м", card.Short.Brief);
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
        Assert.Null(Assert.Single(BoardModel.Build(session, true, false).Cards).ChatApp);
        Assert.Null(Assert.Single(BoardModel.Build(session, true, false).Cards).Weekly.Remaining);
        _owner = null;
        _clock.Time = _clock.Time.AddMinutes(5);
        await session.ImportClaudeAsync();
        Assert.Equal(ReadError.SignInRequired, session.ClaudeError);
        Assert.Null(DesktopChat.ForCard(session, _profiles.ClaudeKey));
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
