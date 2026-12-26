using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using QuotaBar.App;

namespace QuotaBar.UiTests;

public sealed class PrototypeTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Time = new(2026, 12, 24, 14, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Time;
    }

    [Fact]
    public async Task RefreshChangesOnlyMockDataAndRespectsManualInput()
    {
        var clock = new Clock();
        using var session = new DemoSession(Scenario.Standard, clock);
        await session.InitializeAsync();
        var board = BoardModel.Build(session, false, false);
        Assert.Equal(4, board.Cards.Length);
        Assert.Equal("24 мин", board.Countdown);
        Assert.Equal(3, board.Cards.Count(c => c.Service == "Codex"));
        clock.Time = clock.Time.AddMinutes(1);
        await session.SetManualAsync(0, 99);
        clock.Time = clock.Time.AddMinutes(1);
        await session.RefreshAsync();
        var changed = BoardModel.Build(session, false, true);
        Assert.Equal("22 мин", changed.Countdown);
        Assert.Equal("CL1", changed.Cards[3].Alias);
        Assert.Equal("0%", changed.Cards[3].Short.Text);
        Assert.Equal("99%", changed.Cards[3].Weekly.Text);
        Assert.NotEqual(board.Cards[0].Short.Text, changed.Cards[0].Short.Text);
        Assert.DoesNotContain("Личный", changed.NextProfile);
        Assert.DoesNotContain("Вручную", changed.Cards[3].AccessibleName);
        clock.Time = clock.Time.AddMinutes(30);
        Assert.All(BoardModel.Build(session, false, true).Cards, c => Assert.Equal("—", c.Short.Text));
    }

    [Theory]
    [InlineData(Scenario.Standard, 0, "78%")]
    [InlineData(Scenario.Offline, 1, "—")]
    [InlineData(Scenario.Exhausted, 0, "0%")]
    [InlineData(Scenario.Stale, 0, "—")]
    [InlineData(Scenario.Missing, 3, "—")]
    [InlineData(Scenario.Extended, 5, "62%")]
    public async Task ScenarioStates(Scenario scenario, int index, string value)
    {
        using var session = new DemoSession(scenario, new Clock());
        await session.InitializeAsync();
        var model = BoardModel.Build(session, true, false);
        Assert.Equal(value, model.Cards[index].Short.Text);
        Assert.Equal(scenario == Scenario.Extended ? 6 : 4, model.Cards.Length);
    }

    [Theory]
    [InlineData(Scenario.Exhausted, 0, true)]
    [InlineData(Scenario.Offline, 1, false)]
    [InlineData(Scenario.Missing, 3, false)]
    public Task EvolutionDistinguishesZeroFromMissing(Scenario scenario, int index, bool hasMeters) =>
        RunSta(async () =>
        {
            using var view = new Dashboard(new Clock());
            await view.SelectScenarioAsync(scenario);
            var card = view.Snapshot()!.Cards[index];
            Assert.Equal(hasMeters, card.HasMeters);
            Assert.NotEqual(hasMeters, card.ShowDescription);
            if (!hasMeters) Assert.False(string.IsNullOrWhiteSpace(card.Description));
            LiveSessionTests.Preview(view, $"evolution-{scenario}");
        });

    [Fact]
    public async Task SortAndColorThresholds()
    {
        var clock = new Clock();
        using var session = new DemoSession(Scenario.Standard, clock);
        await session.InitializeAsync();
        var sorted = BoardModel.Build(session, true, false, null, SortBy.Session);
        Assert.Equal("Low", sorted.Cards[0].Short.Tone);
        Assert.Equal("Bad", sorted.Cards[0].Weekly.Tone);
        Assert.Equal("Good", sorted.Cards[^1].Short.Tone);
        Assert.Equal("Mid", sorted.Cards[^1].Weekly.Tone);
        Assert.Equal("Work", BoardModel.Build(session, true, false, null, SortBy.Session, true).Cards[0].Alias);
    }

    [Fact]
    public Task DashboardRendersOnSta() => RunSta(async () =>
    {
        var clock = new Clock();
        using var view = new Dashboard(clock);
        await view.StartAsync();
        async Task PressAndWait(string name)
        {
            Press(name);
            var button = (Button)view.FindName(name);
            for (int i = 0; i < 200 && !button.IsEnabled; i++) await Task.Delay(10);
            Assert.True(button.IsEnabled);
        }

        void Press(string name)
        {
            var control = Assert.IsAssignableFrom<ButtonBase>(view.FindName(name));
            if (control is RadioButton radio) radio.IsChecked = true;
            control.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        }

        void Draw(string name, int height, double scale = 1)
        {
            var size = new Size(492, height);
            view.Measure(size);
            view.Arrange(new Rect(size));
            view.UpdateLayout();
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(492 * scale),
                (int)Math.Ceiling(height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            bitmap.Render(view);
            var folder = Environment.GetEnvironmentVariable("QUOTABAR_PREVIEWS");
            if (string.IsNullOrEmpty(folder)) return;
            Directory.CreateDirectory(folder);
            using var file = File.Create(Path.Combine(folder, name + ".png"));
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            encoder.Save(file);
        }

        var scroller = (ScrollViewer)view.FindName("Scroller");
        foreach (var scale in new[] { 1, 1.25, 1.5, 1.75, 2 })
            Draw($"cards-{scale * 100:0}", (int)view.PreferredHeight, scale);
        var rows = (ItemsControl)view.FindName("Rows");
        Assert.Equal(4, rows.Items.Count);
        var buttons = Children<Button>(rows).ToArray();
        buttons.First().RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Draw("expanded", (int)view.PreferredHeight);
        buttons = Children<Button>(rows).ToArray();
        buttons.First(b => b.Visibility == Visibility.Visible && b.DataContext is Card { Manual: true } && b.Tag == null)
            .RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Draw("editor", (int)view.PreferredHeight);
        Assert.Equal("68", ((TextBox)view.FindName("SessionInput")).Text);
        Assert.Equal("68%", Assert.IsType<Meter>(view.ShortPreview.Content).Text);
        view.SessionInput.Text = "101";
        Assert.Null(Assert.IsType<Meter>(view.ShortPreview.Content).Remaining);
        Press("SaveButton");
        Assert.Equal(Visibility.Visible, ((TextBlock)view.FindName("ValidationError")).Visibility);
        Press("Setup");
        Draw("settings", (int)view.PreferredHeight);
        Assert.Equal(0d, ((ScrollViewer)view.FindName("SettingsPage")).ScrollableHeight);
        Press("Light");
        Press("ReturnButton");
        Press("CompactMode");
        Draw("compact", (int)view.PreferredHeight);
        var compactHeight = scroller.ScrollableHeight;
        Assert.Equal(8, Children<MeterBar>(rows).Count());
        Press("CardsMode");
        Draw("light", (int)view.PreferredHeight);
        var fullHeight = scroller.ScrollableHeight;
        Press("Setup");
        Press("English");
        Press("Oled");
        Press("ReturnButton");
        Press("PrivacyButton");
        await view.SelectScenarioAsync(Scenario.Extended);
        Draw("extended", (int)view.PreferredHeight);
        Assert.Equal(6, rows.Items.Count);
        Assert.Equal(0d, fullHeight);
        Assert.Equal(0d, compactHeight);
        Assert.Equal("CL1", ((BoardModel)view.DataContext).Cards[3].Alias);
        await view.SelectScenarioAsync(Scenario.Standard);
        Draw("private", (int)view.PreferredHeight);
        Children<Button>(rows).First(b => b.Visibility == Visibility.Visible &&
            b.DataContext is Card { Manual: true } && b.Tag == null)
            .RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        ((TextBox)view.FindName("SessionInput")).Text = "52";
        clock.Time = clock.Time.AddMinutes(1);
        await PressAndWait("SaveButton");
        Assert.Equal("52%", ((BoardModel)view.DataContext).Cards[3].Short.Text);
        clock.Time = clock.Time.AddMinutes(1);
        await PressAndWait("RefreshButton");
        var refreshed = (BoardModel)view.DataContext;
        Assert.Equal("52%", refreshed.Cards[3].Short.Text);
        Assert.NotEqual("78%", refreshed.Cards[0].Short.Text);
    });

    private static IEnumerable<T> Children<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var item = VisualTreeHelper.GetChild(root, i);
            if (item is T value) yield return value;
            foreach (var child in Children<T>(item)) yield return child;
        }
    }

    internal static Task RunSta(Func<Task> test)
    {
        var result = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.InvokeAsync(async () =>
            {
                try { await test(); result.SetResult(); }
                catch (Exception ex) { result.SetException(ex); }
                finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
            });
            Dispatcher.Run();
        })
        { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return result.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }
}
