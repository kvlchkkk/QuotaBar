using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QuotaBar.App;

namespace QuotaBar.UiTests;

public sealed class FloatingBarTests
{
    [Theory]
    [InlineData(1.0, 0, 0)]
    [InlineData(1.25, -1920, -100)]
    [InlineData(1.5, 1920, 0)]
    [InlineData(1.75, -1920, -1080)]
    [InlineData(2.0, 0, -1080)]
    public void ClampSnapAndRestoreStayOnMonitor(double dpi, int x, int y)
    {
        var area = new Native.Bounds { Left = x, Top = y, Right = x + 1280, Bottom = y + 720 };
        foreach (var edge in Enum.GetValues<BarEdge>())
        foreach (var vertical in new[] { true, false })
        {
            var options = new BarSettings(Vertical: vertical, Edge: edge, X: -8900, Y: 7600);
            var r = BarPlacement.Fit(area, options, (int)((vertical ? 192 : 805) * dpi),
                (int)((vertical ? 390 : 70) * dpi), 8);
            Assert.InRange(r.Left, area.Left, area.Right - 1);
            Assert.InRange(r.Top, area.Top, area.Bottom - 1);
            Assert.InRange(r.Right, r.Left + 1, area.Right);
            Assert.InRange(r.Bottom, r.Top + 1, area.Bottom);
            var centered = BarPlacement.Fit(area, options with { X = null, Y = null }, 340, 70, 8);
            Assert.Equal(edge, BarPlacement.Snap(area, centered, 18));
        }
    }

    [Fact]
    public async Task FilterWindowPrivacyAndFreshnessShareTheBoard()
    {
        var clock = new LiveSessionTests.Clock();
        using var session = new DemoSession(Scenario.Standard, clock);
        await session.InitializeAsync();
        var board = BoardModel.Build(session, false, true, null, SortBy.Session);
        var all = BarCell.Build(board, new(Period: BarPeriod.Minimum), false);
        Assert.Equal(4, all.Length);
        Assert.Equal(["C1", "C2", "C3", "CL1"], all.Select(x => x.Title));
        Assert.Equal("64%", all[0].Main.Text);
        Assert.DoesNotContain("Основной", all[0].Hint);
        var codex = BarCell.Build(board, new(Group: BarGroup.Codex, Period: BarPeriod.Week), false);
        Assert.Equal(3, codex.Length);
        Assert.Equal("8%", codex[2].Main.Text);
        var favorites = new BarSettings(Group: BarGroup.Favorites, Favorites: [all[1].Profile.Id, all[3].Profile.Id]);
        Assert.Equal(["C2", "CL1"], BarCell.Build(board, favorites, false).Select(c => c.Title));
        Assert.Empty(BarCell.Build(board, favorites with { Favorites = [] }, false));
        clock.Time = clock.Time.AddMinutes(1);
        await session.SetManualAsync(35, 18);
        var manual = Assert.Single(BarCell.Build(BoardModel.Build(session, false, false), new(Group: BarGroup.Claude), false));
        Assert.Equal("35%", manual.Main.Text);
        Assert.Equal("18%", manual.Profile.Weekly.Text);
        clock.Time = clock.Time.AddMinutes(20);
        Assert.All(BarCell.Build(BoardModel.Build(session, true, true), new(Mode: BarMode.Reset), true), c =>
        {
            Assert.Null(c.Main.Deadline);
            Assert.Equal("—", c.Main.Text);
        });
    }

    [Fact]
    public void PreferencesUpgradeAndRoundTrip()
    {
        var folder = Directory.CreateTempSubdirectory("QB-Bar-");
        var path = Path.Combine(folder.FullName, "settings.local.json");
        try
        {
            File.WriteAllText(path, """{"English":true,"Private":true,"Shortcut":"F"}""");
            var store = new PreferenceStore(folder.FullName);
            store.Load();
            Assert.True(store.Current.English && store.Current.Private);
            Assert.Null(BarSettings.DefaultFor(store.Current.Shortcut).Shortcut);
            var id = Guid.NewGuid();
            var options = new BarSettings(Vertical: true, Mode: BarMode.Rings, Period: BarPeriod.Week, Favorites: [id],
                Edge: BarEdge.Right, X: -1278, Y: 412, Scale: 110, Opacity: 80, Locked: true, Shortcut: 'J');
            store.Save(store.Current with { Bar = options });
            var loaded = new PreferenceStore(folder.FullName);
            loaded.Load();
            var result = Assert.IsType<BarSettings>(loaded.Current.Bar);
            Assert.Equal(id, Assert.Single(result.Favorites!));
            Assert.Equal(options with { Favorites = null }, result with { Favorites = null });
            Assert.False((result with { Opacity = 0 }).Valid);
        }
        finally { File.Delete(path); folder.Delete(); }
    }

    [Fact]
    public Task AllModesRenderAndManualOpensWithoutBreakingCodex() => PrototypeTests.RunSta(async () =>
    {
        using var view = new Dashboard(new LiveSessionTests.Clock());
        await view.StartAsync();
        var model = view.Snapshot()!;
        view.OpenBarOptions();
        LiveSessionTests.Preview(view, "floating-settings");
        var options = (ScrollViewer)view.FindName("BarPage");
        Assert.Equal(Visibility.Visible, options.Visibility);
        Assert.Equal(0d, options.ScrollableHeight);
        view.ChangeBar(new BarSettings(PassThrough: true, AutoHide: true));
        Assert.False(view.Bar.AutoHide);
        view.ToggleBar();
        Assert.False(view.Bar.Enabled);
        view.OpenFromBar(model.Cards[3].Id);
        Assert.Equal(Visibility.Visible, ((ScrollViewer)view.FindName("Editor")).Visibility);
        Assert.Equal("68", ((TextBox)view.FindName("SessionInput")).Text);
        view.OpenFromBar(model.Cards[1].Id);
        Assert.True(view.Snapshot()!.Cards[1].Expanded);
        var face = new BarFace();
        foreach (var mode in Enum.GetValues<BarMode>())
        foreach (var vertical in new[] { false, true })
        {
            face.Render(model, new(Mode: mode, Vertical: vertical), vertical ? Palette.Light : Palette.Dark, false, false);
            var size = Draw(face, $"floating-{mode}-{(vertical ? "v" : "h")}");
            Assert.True(vertical ? size.Height > size.Width : size.Width > size.Height);
            Assert.Equal(4, ((StackPanel)face.FindName("Tiles")).Children.Count);
        }
        face.Render(model, new(), Palette.Dark, false, true);
        var grip = Draw(face, "floating-grip");
        Assert.InRange(grip.Width, 30, 55);
        Assert.InRange(grip.Height, 25, 50);
        Assert.Empty(((StackPanel)face.FindName("Tiles")).Children);
        face.Render(model, new(), Palette.Dark, false, false);
        Assert.True(Draw(face, "floating-restored").Width > 500);
    });

    [Fact]
    public Task EmptyFavoritesAndResetTemplateFollowLanguage() => PrototypeTests.RunSta(async () =>
    {
        using var session = new DemoSession(Scenario.Standard, new LiveSessionTests.Clock());
        await session.InitializeAsync();
        var face = new BarFace();
        var tiles = (StackPanel)face.FindName("Tiles");
        var empty = new BarSettings(Group: BarGroup.Favorites, Favorites: []);
        foreach (bool english in new[] { false, true, false })
        {
            var model = BoardModel.Build(session, english, true);
            face.Render(model, empty, Palette.Dark, english, false);
            var prompt = Assert.IsType<TextBlock>(tiles.Children[0]);
            Assert.Equal(english ? "Choose favorites" : "Выберите избранные", prompt.Text);
            face.Render(model, empty with { Group = BarGroup.All, Mode = BarMode.Reset }, Palette.Dark, english, false);
            var button = Assert.IsType<Button>(tiles.Children[0]);
            var cell = Assert.IsType<BarCell>(button.Content);
            Assert.Equal("C1", cell.Title);
            Assert.Equal(cell.Profile.Short.Until, cell.Detail);
            Assert.Same(face.Resources["TileReset"], button.ContentTemplate);
            Assert.Equal(english ? "Reset" : "Сброс", face.Resources["Reset"]);
        }
    });

    [Fact]
    public Task WindowCanTogglePassThroughAndReopen() => PrototypeTests.RunSta(async () =>
    {
        using var session = new DemoSession(Scenario.Standard, new LiveSessionTests.Clock());
        await session.InitializeAsync();
        var board = BoardModel.Build(session, false, true);
        var bar = new FloatingBar(0);
        try
        {
            var options = new BarSettings(HideFullscreen: false, PassThrough: true, Topmost: false);
            bar.Update(board, options, Palette.Dark, false);
            var handle = new System.Windows.Interop.WindowInteropHelper(bar).Handle;
            Assert.True(bar.IsVisible);
            Assert.NotEqual(0, Native.GetStyle(handle, -20) & 0x20);
            Assert.True(Native.GetWindowRect(handle, out var r));
            Assert.True(r.Right - r.Left > r.Bottom - r.Top);
            bar.Update(board, options with { Enabled = false }, Palette.Dark, false);
            Assert.False(bar.IsVisible);
            bar.Update(board, options with { PassThrough = false, Vertical = true }, Palette.Light, false);
            Assert.True(bar.IsVisible);
            Assert.Equal(0, Native.GetStyle(handle, -20) & 0x20);
            Assert.True(Native.GetWindowRect(handle, out r));
            Assert.True(r.Bottom - r.Top > r.Right - r.Left);
        }
        finally { bar.Close(); }
    });

    private static Size Draw(BarFace face, string name)
    {
        face.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = face.DesiredSize;
        face.Arrange(new Rect(size));
        face.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(size.Width), (int)Math.Ceiling(size.Height), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(face);
        var folder = Environment.GetEnvironmentVariable("QUOTABAR_PREVIEWS");
        if (!string.IsNullOrEmpty(folder))
        {
            Directory.CreateDirectory(folder);
            using var file = File.Create(Path.Combine(folder, name + ".png"));
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            encoder.Save(file);
        }
        return size;
    }
}
