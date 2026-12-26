using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using QuotaBar.App;
using QuotaBar.Providers;

namespace QuotaBar.UiTests;

public sealed class CodexDesktopTests
{
    private static string Home(string folder) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "OpenAI-Profiles", folder, "codex-home");

    [Fact]
    public void KeySelectsExactDesktopProfileDespiteAliasAndPosition()
    {
        var a = new CodexProfile(Guid.NewGuid(), "second", Home("first"), new string('A', 64));
        var b = new CodexProfile(Guid.NewGuid(), "first", Home("second"), new string('B', 64));
        var profiles = new LocalProfiles([b, a], Guid.NewGuid(), "Assistant");
        var target = CodexDesktop.ForCard(profiles, a.Key)!;
        Assert.Equal("first", target.Name);
        Assert.Equal(a.Home, target.Home);
        Assert.Equal(Path.Combine(Path.GetDirectoryName(a.Home)!, "user-data"), target.UserData);
        Assert.Equal("--codex-desktop first", target.Activation().Environment["QB_ARGS"]);
        Assert.Null(CodexDesktop.ForCard(profiles, profiles.ClaudeKey));
        Assert.Null(CodexDesktop.ForCard(profiles with { Codex = [a with { Hidden = true }] }, a.Key));
        Assert.Null(CodexDesktop.ForCard(profiles with { Codex = [a with { Archived = true }] }, a.Key));
    }

    [Fact]
    public void DefaultHomeDoesNotStealAnotherCardOrUntrustedFolder()
    {
        var named = new CodexProfile(Guid.NewGuid(), "test", Home("linked"), new string('A', 64));
        var profiles = new LocalProfiles([named], Guid.NewGuid(), "Assistant");
        string Data(string name) => Path.Combine(Path.GetDirectoryName(Home(name))!, "user-data");
        Assert.Null(CodexDesktop.Candidate(Data("linked"), profiles));
        Assert.Null(CodexDesktop.Candidate(Path.Combine(Path.GetTempPath(), "another", "user-data"), profiles));
        Assert.Null(CodexDesktop.Candidate(Data("candidate") + "-extra", profiles));
        Assert.Equal("candidate", CodexDesktop.Candidate(Data("candidate"), profiles)?.Name);
    }

    [Fact]
    public void OnlyTheExactBrowserProcessMatches()
    {
        var target = CodexDesktop.Resolve(Home("team-1") + "\\")!;
        var command = $"\"C:\\Program Files\\Example\\ChatGPT.exe\" --user-data-dir=\"{target.UserData}\"";
        Assert.True(target.Matches(command));
        Assert.False(target.Matches("ChatGPT.exe"));
        Assert.False(target.Matches(command.Replace("team-1", "team-11")));
        Assert.False(target.Matches(command + " --type=renderer"));
        Assert.False(target.Matches(command + " --user-data-dir=other"));
        Assert.False(target.Matches(command.Replace("--user-data-dir=", "--title=")));
    }

    [Fact]
    public void UnsupportedOrAmbiguousLayoutsDoNotLaunch()
    {
        Assert.Null(CodexDesktop.Resolve(Path.Combine(Path.GetTempPath(), "example", "codex-home")));
        Assert.Null(CodexDesktop.Resolve(Home("a&b")));
        Assert.Null(CodexDesktop.Resolve(Home("team") + "-extra"));
        Assert.Null(CodexDesktop.Resolve(Home("one\\sub")));
        Assert.Null(CodexDesktop.Resolve("relative"));
    }

    [Fact]
    public Task AllTaskbarSizesAndFloatingTilesRouteTheSelectedKey() => PrototypeTests.RunSta(async () =>
    {
        using var session = new DemoSession(Scenario.Standard, new LiveSessionTests.Clock());
        await session.InitializeAsync();
        var board = BoardModel.Build(session, false, true);
        var face = new BarFace();
        var tiles = (StackPanel)face.FindName("Tiles");
        Guid? chat = null, details = null;
        face.OpenChat += id => chat = id;
        face.OpenCard += id => details = id;
        void Click(int index) => ((Button)tiles.Children[index]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        face.Render(board, new(), Palette.Dark, false, false);
        Click(1);
        Assert.Null(chat);
        Assert.Equal(board.Cards[1].Id, details);
        var selected = board.Cards[1] with { Live = true, ChatApp = "Codex" };
        var live = board with { Cards = [board.Cards[3], selected, board.Cards[0]] };
        foreach (var position in new int?[] { null, 50 })
        foreach (var view in Enum.GetValues<BarView>())
        {
            chat = details = null;
            face.Render(live, new(TaskbarPosition: position), Palette.Dark, false, false, view);
            Click(1);
            Assert.Equal(selected.Id, chat);
            Assert.Null(details);
            chat = null;
            var button = (Button)tiles.Children[1];
            button.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Right)
                { RoutedEvent = UIElement.MouseRightButtonUpEvent });
            Assert.Equal(selected.Id, details);
            Assert.Null(chat);
            Click(2);
            Assert.Equal(board.Cards[3].Id, details);
            Assert.Null(chat);
        }
    });
}
