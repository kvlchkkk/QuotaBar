using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QuotaBar.App;

namespace QuotaBar.UiTests;

public sealed class ShellTests
{
    [Theory]
    [InlineData(0, 64, "Неделя")]
    [InlineData(1, 48, "Неделя")]
    [InlineData(2, 8, "Неделя")]
    [InlineData(3, 37, "Неделя")]
    public async Task TrayFollowsSelectedProfileAcrossSortAndPrivacy(int slot, int percent, string label)
    {
        using var session = new DemoSession(Scenario.Standard, TimeProvider.System);
        await session.InitializeAsync();
        var board = BoardModel.Build(session, false, true, null, SortBy.Week);
        var badge = TrayBadge.Read(board.Cards.Single(c => c.Slot == slot), false);
        Assert.Equal(percent, badge.Percent);
        Assert.Contains(label, badge.Tip);
        Assert.Contains(slot == 3 ? "CL1" : $"C{slot + 1}", badge.Tip);
        Assert.DoesNotContain("Личный", badge.Tip);
        Assert.InRange(badge.Tip.Length, 1, 127);
    }

    [Theory]
    [InlineData(Scenario.Offline, 1, null)]
    [InlineData(Scenario.Stale, 0, null)]
    [InlineData(Scenario.Missing, 3, null)]
    [InlineData(Scenario.Exhausted, 0, 0)]
    public async Task TrayDistinguishesZeroAndUnknown(Scenario scenario, int slot, int? expected)
    {
        using var session = new DemoSession(scenario, TimeProvider.System);
        await session.InitializeAsync();
        var card = BoardModel.Build(session, true, false).Cards[slot];
        var badge = TrayBadge.Read(card, true);
        Assert.Equal(expected, badge.Percent);
        Assert.Contains(expected == 0 ? "0%" : "—", badge.Tip);
    }

    [Theory]
    [InlineData(1, 0, 0)]
    [InlineData(1.25, -1920, -40)]
    [InlineData(1.5, 1920, 0)]
    [InlineData(1.75, -1920, -1080)]
    [InlineData(2, 0, -1080)]
    public void PanelStaysWithinWorkArea(double scale, int left, int top)
    {
        var area = new Native.Bounds { Left = left, Top = top, Right = left + 1920, Bottom = top + 1040 };
        foreach (var x in new[] { left - 50, left + 600, left + 1930 })
            foreach (var y in new[] { top - 40, top + 560, top + 1080 })
                foreach (var height in new[] { 332, 426, 704, 720, 804 })
                    foreach (var drag in new[] { true, false })
                    {
                        var r = MainWindow.Fit(area, new Native.Point(x, y), scale, height, drag);
                        Assert.InRange(r.Left, area.Left, area.Right - 1);
                        Assert.InRange(r.Top, area.Top, area.Bottom - 1);
                        Assert.InRange(r.Right, r.Left + 1, area.Right);
                        Assert.InRange(r.Bottom, r.Top + 1, area.Bottom);
                    }
    }

    [Fact]
    public void IconIdentityIsStablePerPortablePath()
    {
        Assert.Equal(TrayIcon.Identity("a.exe"), TrayIcon.Identity("A.EXE"));
        Assert.NotEqual(TrayIcon.Identity("a.exe"), TrayIcon.Identity("b.exe"));
    }

    [Fact]
    public void NativeIconsCanBeCreatedAndReleasedRepeatedly()
    {
        int[] sizes = [16, 20, 24, 28, 32];
        for (int i = 0; i < 1000; i++)
        {
            var icon = TrayRaster.Create(i % 102 == 101 ? null : i % 102, sizes[i % sizes.Length]);
            Assert.NotEqual(0, icon);
            Assert.True(Native.DestroyIcon(icon));
        }
        var folder = Environment.GetEnvironmentVariable("QUOTABAR_PREVIEWS");
        if (string.IsNullOrEmpty(folder)) return;
        Directory.CreateDirectory(folder);
        const int size = 48;
        int?[] samples = [100, 64, 48, 16, 8, 0, null];
        int width = (size + 16) * samples.Length;
        var strip = new WriteableBitmap(width, size + 16, 96, 96, PixelFormats.Bgra32, null);
        for (int i = 0; i < samples.Length; i++)
            strip.WritePixels(new Int32Rect(8 + i * (size + 16), 8, size, size),
                TrayRaster.Draw(samples[i], size), size * 4, 0);
        using var file = File.Create(Path.Combine(folder, "tray.png"));
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(strip));
        encoder.Save(file);
    }

    [Fact]
    public Task ConflictKeepsPreviousRegistrationAndDisposeReleasesIt() => PrototypeTests.RunSta(() =>
    {
        using var handle = new HwndSource(new HwndSourceParameters("QuotaBar shortcut test") { WindowStyle = 0 });
        using var other = new HwndSource(new HwndSourceParameters("QuotaBar conflict test") { WindowStyle = 0 });
        using var owner = new PanelShortcut(handle.Handle);
        using var competitor = new PanelShortcut(other.Handle);
        var keys = Enumerable.Range('A', 26).Select(i => (char)i);
        char first = keys.First(k => owner.Change(k));
        char second = keys.First(k => k != first && competitor.Change(k));
        Assert.False(owner.Change(second));
        Assert.Equal(first, owner.Letter);
        Assert.False(owner.Change('1'));
        Assert.True(owner.Matches(first));
        owner.Dispose();
        Assert.True(competitor.Change(first));
        Assert.True(competitor.Change(null));
        return Task.CompletedTask;
    });

    [Fact]
    public Task SettingsFollowLiveWindowChanges() => PrototypeTests.RunSta(async () =>
    {
        var panel = new MainWindow(false) { Opacity = 0, ShowActivated = false };
        try
        {
            panel.Show();
            for (int i = 0; i < 80 && panel.Strip?.VisibleBounds == null; i++) await Task.Delay(25);
            var strip = Assert.IsType<FloatingBar>(panel.Strip);
            var handle = new System.Windows.Interop.WindowInteropHelper(panel).Handle;
            var options = new BarSettings(HideFullscreen: false, Topmost: false, Edge: BarEdge.Bottom,
                Group: BarGroup.Claude, AutoHide: true);
            panel.Board.ChangeBar(options);
            panel.Board.OpenBarOptions();
            void Verify()
            {
                Assert.True(panel.Board.BarPage.IsVisible);
                Assert.True(Native.GetWindowRect(handle, out var p));
                var b = Assert.IsType<Native.Bounds>(strip.VisibleBounds);
                Assert.True(b.Right - b.Left > 60);
                Assert.True(p.Right < b.Left || p.Left > b.Right || p.Bottom < b.Top || p.Top > b.Bottom);
            }
            Verify();
            Assert.True(Native.GetWindowRect(handle, out var first));
            // Move the strip directly into the settings window, then change its width and orientation.
            panel.Board.ChangeBar(options with { Edge = BarEdge.Free, X = first.Left, Y = first.Top + 35 });
            Verify();
            panel.Board.ChangeBar(options with { Group = BarGroup.All, Scale = 125 });
            Verify();
            panel.Board.ChangeBar(options with { Group = BarGroup.All, Vertical = true, Edge = BarEdge.Right });
            Verify();
            panel.Hide();
            panel.Show();
            Verify();
        }
        finally { panel.Quit(); }
    });

    private sealed class DesktopFactAttribute : FactAttribute
    {
        public DesktopFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("QUOTABAR_DESKTOP_TEST") != "1")
                Skip = "Enable QUOTABAR_DESKTOP_TEST on a Windows desktop with Explorer.";
        }
    }

    [DesktopFact]
    [Trait("Category", "Desktop")]
    public Task SignInLaunchHidesOnlyAfterTrayIsReady() => PrototypeTests.RunSta(async () =>
    {
        var folder = Directory.CreateTempSubdirectory("QB-SignIn-");
        var path = Path.Combine(folder.FullName, "local.sqlite3");
        var settings = new QuotaBar.Providers.LocalProfiles([], Guid.NewGuid(), "Local");
        var session = new LiveSession(settings, path, new LiveSessionTests.Clock(), new LiveSessionTests.FixtureProvider());
        var panel = new MainWindow(false, session, true);
        try
        {
            Assert.False(panel.ShowActivated);
            Assert.Equal(0d, panel.Opacity);
            panel.Show();
            for (int i = 0; i < 80 && (panel.IsVisible || !panel.TrayReady); i++) await Task.Delay(50);
            Assert.True(panel.TrayReady);
            Assert.False(panel.IsVisible);
            Assert.Equal(1d, panel.Opacity);
            Assert.True(Assert.Single(panel.Board.Snapshot()!.Cards).Manual);
        }
        finally
        {
            panel.Quit();
            if (File.Exists(path)) File.Delete(path);
            folder.Delete();
        }
    });

    [DesktopFact]
    [Trait("Category", "Desktop")]
    public Task DesktopTrayRoundTrip()
    {
        return PrototypeTests.RunSta(async () =>
        {
            var panel = new MainWindow(false) { Opacity = 0, ShowActivated = false };
            // Use an isolated preference file when another copy owns the default shortcuts.
            var key = 'Q';
            DirectoryInfo? folder = null;
            try
            {
                if (Environment.GetEnvironmentVariable("QUOTABAR_TEST_SHORTCUT") is [>= 'A' and <= 'Z'] custom)
                {
                    key = custom[0];
                    folder = Directory.CreateTempSubdirectory("QB-Tray-");
                    var prefs = new PreferenceStore(folder.FullName);
                    prefs.Save(new Preferences(Shortcut: key, Bar: new BarSettings(Shortcut: null)));
                    panel.Board.LoadPreferences(prefs, null);
                }
                panel.Show();
                var hwnd = new WindowInteropHelper(panel).Handle;
                for (int i = 0; i < 50 && !panel.TrayReady; i++) await Task.Delay(50);
                Assert.True(panel.TrayReady);
                Assert.False(panel.ShowInTaskbar);
                Assert.Equal(key, panel.Board.Shortcut?.Letter);
                Assert.True(Native.PostMessage(hwnd, Native.HotKey, key, 0));
                await Task.Delay(100);
                Assert.False(panel.IsVisible);
                Assert.True(Native.PostMessage(hwnd, Native.HotKey, key, 0));
                await Task.Delay(100);
                Assert.True(panel.IsVisible);
                panel.Close();
                Assert.False(panel.IsVisible);
                Assert.True(panel.TrayReady);
                Assert.True(Native.PostMessage(hwnd, Native.Callback, 0, (1 << 16) | 0x401));
                await Task.Delay(100);
                Assert.True(panel.IsVisible);
                ((Button)panel.Board.FindName("PinButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.True(panel.Board.Pinned);
                var input = (TextBox)panel.Board.FindName("ShortcutInput");
                var apply = (Button)panel.Board.FindName("ApplyShortcut");
                input.Text = "1";
                apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(key, panel.Board.Shortcut?.Letter);
                Assert.Equal(Visibility.Visible, ((TextBlock)panel.Board.FindName("ShellNotice")).Visibility);
                input.Text = key.ToString();
                apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(Visibility.Collapsed, ((TextBlock)panel.Board.FindName("ShellNotice")).Visibility);
                var source = HwndSource.FromHwnd(hwnd);
                panel.Board.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Escape)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                Assert.False(panel.IsVisible);
                await Task.Delay(300);
                Assert.True(Native.PostMessage(hwnd, Native.Callback, 0, (1 << 16) | 0x202));
                Assert.True(Native.PostMessage(hwnd, Native.Callback, 0, (1 << 16) | 0x400));
                await Task.Delay(100);
                Assert.True(panel.IsVisible);
                var id = new Native.IconId
                {
                    Size = Marshal.SizeOf<Native.IconId>(),
                    Window = hwnd,
                    Id = 1,
                    Guid = TrayIcon.Identity(Environment.ProcessPath!)
                };
                Assert.Equal(0, Native.IconRect(ref id, out _));
                var remove = new Native.IconData
                {
                    Size = Marshal.SizeOf<Native.IconData>(),
                    Window = hwnd,
                    Guid = id.Guid,
                    Id = 1,
                    Flags = Native.GuidFlag,
                    Tip = ""
                };
                Assert.True(Native.Notify(Native.Delete, ref remove));
                Assert.True(Native.PostMessage(hwnd, Native.RegisterWindowMessage("TaskbarCreated"), 0, 0));
                await Task.Delay(300);
                Assert.True(panel.TrayReady);
                Assert.Equal(0, Native.IconRect(ref id, out _));
                // Open the real Win32 menu and cancel it on this window only.
                uint thread = GetCurrentThreadId();
                var menuCheck = Task.Run(async () =>
                {
                    try
                    {
                        for (int i = 0; i < 80; i++)
                        {
                            await Task.Delay(25);
                            var info = new ThreadInfo { Size = Marshal.SizeOf<ThreadInfo>() };
                            if (GetGUIThreadInfo(thread, ref info) && info.MenuOwner == hwnd &&
                                (info.Flags & 0x10) != 0) return true;
                        }
                        return false;
                    }
                    finally { Native.PostMessage(hwnd, 0x1f, 0, 0); }
                });
                Assert.True(Native.PostMessage(hwnd, Native.Callback, 0, (1 << 16) | 0x7b));
                Assert.True(await menuCheck);
                panel.Quit();
                Assert.False(panel.TrayReady);
                Assert.NotEqual(0, Native.IconRect(ref id, out _));
            }
            finally
            {
                if (panel.IsLoaded) panel.Quit();
                folder?.Delete(true);
            }
        });
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ThreadInfo
    {
        public int Size, Flags;
        public nint Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public Native.Bounds Rect;
    }

    [DllImport("user32.dll")]
    private static extern bool GetGUIThreadInfo(uint thread, ref ThreadInfo info);
    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();
}
