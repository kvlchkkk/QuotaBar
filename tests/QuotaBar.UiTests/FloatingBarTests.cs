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

    [Theory]
    [InlineData(1.0, 0, 0)]
    [InlineData(1.25, -1920, -180)]
    [InlineData(1.5, 1920, -1080)]
    [InlineData(2.0, -2048, 200)]
    public void TaskbarUsesRealBandAndAvoidsTray(double dpi, int x, int y)
    {
        var monitor = new Native.Bounds { Left = x, Top = y, Right = x + 1920, Bottom = y + 1080 };
        var taskbar = monitor;
        taskbar.Top = monitor.Bottom - (int)(48 * dpi);
        int tray = monitor.Right - (int)(250 * dpi);
        var area = TaskbarDock.Available(monitor, taskbar, tray, dpi);
        var dock = new TaskbarDock(1, area);
        Assert.Equal(tray, area.Right);
        Assert.False(dock.Hidden);
        foreach (var position in new[] { 0, 8, 49, 100 })
        {
            int pad = (int)Math.Round(2 * dpi);
            var r = TaskbarDock.Fit(area, position, (int)(460 * dpi), (int)(40 * dpi), pad);
            Assert.InRange(r.Left, x + pad, tray);
            Assert.InRange(r.Right, r.Left + 1, tray - pad);
            Assert.InRange(r.Top, taskbar.Top + pad, monitor.Bottom);
            Assert.InRange(r.Bottom, r.Top + 1, monitor.Bottom - pad);
            Assert.Equal(position, dock.Position(r.Left, r.Right - r.Left, pad));
        }
        taskbar.Top = monitor.Bottom - 2;
        Assert.True(new TaskbarDock(1, TaskbarDock.Available(monitor, taskbar, null, dpi)).Hidden);
    }

    [Theory]
    [InlineData(1.0, 3440, 1249, 2192, 0, 0)]    // Ultrawide: everything fits on the left.
    [InlineData(1.5, 1920, 700, 1220, 0, 2)]     // Laptop, centered icons: percentages only.
    [InlineData(1.25, 1920, 0, 660, 0, 1)]       // Left aligned icons: moves behind them.
    [InlineData(1.0, 1920, 200, 1500, 100, 3)]   // Crowded taskbar: rings only.
    public void ViewShrinksToTheNearestFreeGap(double dpi, int width, int iconStart, int iconEnd, int position, int expected)
    {
        int height = (int)(48 * dpi), tray = width - (int)(200 * dpi), pad = (int)Math.Round(2 * dpi);
        if (expected == 3) tray = iconEnd + 240;
        var area = new Native.Bounds { Top = 1000, Right = tray, Bottom = 1000 + height };
        var icons = new[] { area with { Left = iconStart, Right = iconEnd }, area with { Left = tray, Right = width } };
        int[] widths = [.. new[] { 845, 560, 400, 210 }.Select(w => (int)(w * dpi))];
        var (view, slot) = TaskbarIcons.Choose(area, TaskbarIcons.Gaps(area, icons), position, widths, pad);
        Assert.Equal(expected, view);
        Assert.True(slot.Right - slot.Left >= widths[view] + 2 * pad);
        Assert.All(icons, i => Assert.True(slot.Right <= i.Left || slot.Left >= i.Right));
        var full = TaskbarIcons.Choose(area, TaskbarIcons.Gaps(area, [area]), position, widths, pad);
        Assert.Equal((3, area), full);
    }

    [Fact]
    public Task TaskbarBarAvoidsIconsAndReturnsToFullView() => PrototypeTests.RunSta(async () =>
    {
        using var session = new DemoSession(Scenario.Standard, new LiveSessionTests.Clock());
        await session.InitializeAsync();
        var board = BoardModel.Build(session, false, false);
        var area = new Native.Bounds { Left = 0, Top = 652, Right = 1200, Bottom = 700 };
        Native.Bounds[]? icons = null;
        var bar = new FloatingBar(0) { FindDock = (_, _, _) => new(1, area), FindIcons = _ => icons };
        try
        {
            bar.Update(board, new BarSettings(HideFullscreen: false, TaskbarPosition: 0), Palette.Dark, false);
            var sizes = new List<int>();
            foreach (var (free, view) in new[] { (1000, BarView.Full), (640, BarView.Times), (430, BarView.Percents), (260, BarView.Rings) })
            {
                icons = [area with { Left = free, Right = 1190 }];
                while (bar.View != view || bar.VisibleBounds!.Value.Right > free)
                {
                    await bar.RefreshIconsAsync();
                    await Task.Delay(20);
                    if (sizes.Count > 200) break;
                    sizes.Add(0);
                }
                sizes.Clear();
                Assert.Equal(view, bar.View);
                Assert.InRange(bar.VisibleBounds!.Value.Right, 100, free);
            }
            icons = null; // Explorer stopped answering.
            await bar.RefreshIconsAsync();
            await Task.Delay(50);
            await bar.RefreshIconsAsync();
            Assert.Equal(BarView.Full, bar.View);
        }
        finally { bar.Close(); }
    });

    [Fact]
    public Task TaskbarSelectionLocksSlidesAndRestoresDesktop() => PrototypeTests.RunSta(async () =>
    {
        using var view = new Dashboard(new LiveSessionTests.Clock());
        await view.StartAsync();
        view.ChangeBar(new(Vertical: true, Topmost: false, Enabled: false));
        view.OpenBarOptions();
        void Click(string name)
        {
            var control = (RadioButton)view.FindName(name);
            control.IsChecked = true;
            control.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        }
        Click("DirectionTaskbar");
        Assert.True(view.Bar.Docked && view.Bar.Enabled && view.Bar.FixedPosition);
        Assert.Equal(Visibility.Visible, ((DockPanel)view.FindName("TaskbarPlacement")).Visibility);
        Assert.False(((CheckBox)view.FindName("BarTopmostToggle")).IsEnabled);
        ((Slider)view.FindName("TaskbarSlider")).Value = 27;
        Assert.Equal(27, view.Bar.TaskbarPosition);
        LiveSessionTests.Preview(view, "taskbar-settings");
        var face = new BarFace();
        face.Render(view.Snapshot()!, view.Bar, Palette.Dark, false, false);
        var size = Draw(face, "taskbar-both");
        Assert.InRange(size.Height, 40, 44); // Fits a 48 px taskbar without shrinking the text.
        Assert.InRange(size.Width, 600, 900);
        double last = size.Width;
        foreach (var compact in new[] { BarView.Times, BarView.Percents, BarView.Rings })
        {
            face.Render(view.Snapshot()!, view.Bar, Palette.Dark, false, false, compact);
            var next = Draw(face, "taskbar-" + compact);
            Assert.InRange(next.Height, 40, 44);
            Assert.InRange(next.Width, 150, last - 60);
            last = next.Width;
        }
        Click("DirectionHorizontal");
        Assert.False(view.Bar.Docked || view.Bar.Vertical || view.Bar.FixedPosition || view.Bar.Topmost);
        Assert.False((view.Bar with { TaskbarPosition = 101 }).Valid);
    });

    [Fact]
    public Task TaskbarOverlayFollowsExplorerBandAndAutoHide() => PrototypeTests.RunSta(async () =>
    {
        using var session = new DemoSession(Scenario.Standard, new LiveSessionTests.Clock());
        await session.InitializeAsync();
        var board = BoardModel.Build(session, false, true);
        bool hidden = false;
        int bottom = 700;
        var bar = new FloatingBar(0)
        {
            FindDock = (_, _, _) => new(1, hidden ? default :
                new Native.Bounds { Left = 0, Top = bottom - 48, Right = 1100, Bottom = bottom })
        };
        try
        {
            var settings = new BarSettings(HideFullscreen: false, Topmost: false, TaskbarPosition: 0);
            bar.Update(board, settings, Palette.Dark, false);
            var first = bar.VisibleBounds!.Value;
            Assert.True(bar.Topmost);
            Assert.InRange(first.Top, 652, 699);
            Assert.True(first.Bottom <= bottom);
            hidden = true;
            bar.Update(board, settings, Palette.Dark, false);
            Assert.False(bar.IsVisible);
            hidden = false;
            bottom = 650;
            bar.Update(board, settings with { TaskbarPosition = 100 }, Palette.Dark, false);
            var second = bar.VisibleBounds!.Value;
            Assert.True(second.Left > first.Left && second.Right <= 1100);
            Assert.InRange(second.Top, 602, 649);
            Assert.True(second.Bottom <= bottom);
        }
        finally { bar.Close(); }
    });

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
                Edge: BarEdge.Right, X: -1278, Y: 412, Scale: 110, Opacity: 80, Locked: true, Shortcut: 'J', TaskbarPosition: 73, TaskbarLocked: false);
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
        Assert.True(view.PlacementTab.IsChecked);
        view.ContentTab.IsChecked = true;
        view.Measure(new Size(492, view.PreferredHeight));
        view.Arrange(new Rect(view.DesiredSize));
        LiveSessionTests.Preview(view, "evolution-content");
        Assert.Equal(Visibility.Visible, ((FrameworkElement)view.ModeBoth.Parent).Visibility);
        Assert.True(view.BarPreview.DesiredSize.Width > 0);
        view.BehaviorTab.IsChecked = true;
        LiveSessionTests.Preview(view, "evolution-behavior");
        Assert.Equal(Visibility.Visible, view.BarTopmostToggle.Visibility);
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

    [Fact]
    public void SettingsClearBottomBarWithoutMovingIt()
    {
        // Gear click just inside the bottom right corner of the single Claude tile.
        var desktop = new Native.Bounds { Right = 2560, Bottom = 1400 };
        var strip = new Native.Bounds { Left = 622, Top = 1321, Right = 865, Bottom = 1394 };
        var original = MainWindow.Fit(desktop, new Native.Point(842, 1358), 1, 790, false);
        Assert.True(original.Bottom > strip.Top);
        var placed = BarPlacement.Avoid(desktop, original, strip, 1);
        Assert.Equal(strip.Top - 12, placed.Bottom);
        Assert.Equal(original.Left, placed.Left);
        Assert.Equal(790, placed.Bottom - placed.Top);
        Assert.Equal(placed, BarPlacement.Avoid(desktop, placed, strip, 1));
        Assert.Equal(original, BarPlacement.Avoid(desktop, original,
            new Native.Bounds { Left = -300, Top = 200, Right = -20, Bottom = 600 }, 1));
    }

    [Theory]
    [InlineData(1.0, 1366, 720, 0, 0)]
    [InlineData(1.25, 1920, 1040, -1920, 0)]
    [InlineData(1.5, 1920, 1040, 0, -1080)]
    [InlineData(1.75, 2560, 1380, 1920, -400)]
    [InlineData(2.0, 3840, 2060, -3840, -2160)]
    public void SettingsKeepGapOnEveryEdge(double dpi, int w, int h, int x, int y)
    {
        var desktop = new Native.Bounds { Left = x, Top = y, Right = x + w, Bottom = y + h };
        int gap = (int)Math.Ceiling(12 * dpi);
        foreach (var edge in Enum.GetValues<BarEdge>())
        foreach (var vertical in new[] { true, false })
        foreach (var scale in new[] { .75, 1, 1.25 })
        {
            var strip = BarPlacement.Fit(desktop, new(Edge: edge), (int)((vertical ? 189 : 780) * dpi * scale),
                (int)((vertical ? 329 : 73) * dpi * scale), (int)(6 * dpi));
            var original = MainWindow.Fit(desktop, new Native.Point(strip.Right - 16, strip.Bottom - 16), dpi, 790, false);
            var p = BarPlacement.Avoid(desktop, original, strip, dpi);
            Assert.True(p.Left >= x && p.Top >= y && p.Right <= x + w && p.Bottom <= y + h);
            Assert.Equal(original.Right - original.Left, p.Right - p.Left);
            Assert.True(p.Bottom - p.Top >= 160 * dpi);
            Assert.True(p.Bottom + gap <= strip.Top || p.Top >= strip.Bottom + gap ||
                p.Right + gap <= strip.Left || p.Left >= strip.Right + gap,
                $"Overlap for {dpi}, {edge}, vertical={vertical}, scale={scale}");
        }
    }

    [Fact]
    public void SettingsScrollWhenNeitherSideHasEnoughRoom()
    {
        var area = new Native.Bounds { Right = 1280, Bottom = 680 };
        var strip = new Native.Bounds { Left = 150, Top = 600, Right = 1130, Bottom = 674 };
        var panel = MainWindow.Fit(area, new Native.Point(1100, 640), 1, 790, false);
        var placed = BarPlacement.Avoid(area, panel, strip, 1);
        Assert.Equal(8, placed.Top);
        Assert.Equal(588, placed.Bottom);
        Assert.Equal(492, placed.Right - placed.Left);
    }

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
