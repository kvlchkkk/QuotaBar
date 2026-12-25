using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace QuotaBar.App;

public partial class Dashboard : UserControl, IDisposable
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(15) };
    private DemoSession? _session;
    private readonly TimeProvider _clock;
    private bool _english, _privacy, _compact, _reverse, _busy, _closed;
    private Palette _palette;
    private SortBy _sort;
    private Guid? _expanded;
    public event Action? ViewChanged;
    public double PreferredHeight => SettingsPage.Visibility == Visibility.Visible ? 610 :
        Editor.Visibility == Visibility.Visible ? 332 :
        (_compact ? 426 : 704) + (_expanded.HasValue ? 100 : 0);

    public Dashboard() : this(TimeProvider.System) { }

    public Dashboard(TimeProvider clock)
    {
        _clock = clock;
        InitializeComponent();
        ApplyAppearance();
        UpdateSortIndicators();
        Standard.IsChecked = Russian.IsChecked = Dark.IsChecked = true;
        _timer.Tick += Tick;
    }

    private void ApplyAppearance() => Appearance.Apply(Resources, _palette, _english);

    public async Task StartAsync()
    {
        await SelectScenarioAsync(Scenario.Standard);
        if (!_closed) _timer.Start();
    }

    private async Task RunAsync(Func<Task> work)
    {
        if (_busy || _closed) return;
        _busy = true;
        RefreshButton.IsEnabled = SaveButton.IsEnabled = SettingsPage.IsEnabled = false;
        try
        {
            await work();
            if (!_closed) Present();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.IO.IOException or ArgumentException)
        {
            ShowHome();
            Status.Text = _english ? "Could not load demo" : "Ошибка загрузки демо";
        }
        finally
        {
            _busy = false;
            if (_closed) _session?.Dispose();
            else RefreshButton.IsEnabled = SaveButton.IsEnabled = SettingsPage.IsEnabled = true;
        }
    }

    public Task SelectScenarioAsync(Scenario scenario) => RunAsync(async () =>
    {
        var next = new DemoSession(scenario, _clock);
        try { await next.InitializeAsync(); }
        catch { next.Dispose(); throw; }
        _session?.Dispose();
        _session = next;
        _expanded = null;
        _sort = SortBy.Profile;
        _reverse = false;
        UpdateSortIndicators();
        ((RadioButton)FindName(scenario.ToString())).IsChecked = true;
        Scroller.ScrollToTop();
    });

    private void Present()
    {
        if (_session == null) return;
        DataContext = BoardModel.Build(_session, _english, _privacy, _expanded, _sort, _reverse);
        Signal.SetResourceReference(ShapeFill, _session.Scenario is Scenario.Offline or Scenario.Stale ? "Mid" : "Good");
    }

    private static readonly DependencyProperty ShapeFill = System.Windows.Shapes.Shape.FillProperty;

    private void Tick(object? sender, EventArgs args)
    {
        if (_busy || !IsVisible || !Home.IsVisible || Window.GetWindow(this)?.WindowState == WindowState.Minimized)
            return;
        var focus = Rows.IsKeyboardFocusWithin ? Keyboard.FocusedElement as Button : null;
        var id = (focus?.DataContext as Card)?.Id;
        Present();
        if (id.HasValue) FocusCard(id.Value, focus?.Tag == null);
    }

    private void DragTitle(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
            Window.GetWindow(this)?.DragMove();
    }

    private void CloseWindow(object sender, RoutedEventArgs e) => Window.GetWindow(this)?.Close();
    private void MinimizeWindow(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is { } w) w.WindowState = WindowState.Minimized;
    }

    private void KeyPressed(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (!Home.IsVisible) ShowHome();
            else if (_expanded.HasValue) { _expanded = null; Present(); ViewChanged?.Invoke(); }
            else Window.GetWindow(this)?.Close();
        }
        else if (e.Key == Key.F5 && Home.IsVisible) RefreshClick(this, e);
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.P) TogglePrivacy(this, e);
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.OemComma) OpenSettings(this, e);
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.D && Home.IsVisible)
            SetCompact(!_compact);
        else return;
        e.Handled = true;
    }

    private void TogglePrivacy(object sender, RoutedEventArgs e)
    {
        _privacy = !_privacy;
        Slash.Visibility = _privacy ? Visibility.Visible : Visibility.Collapsed;
        Present();
    }

    private void OpenSettings(object sender, RoutedEventArgs e)
    {
        if (SettingsPage.Visibility == Visibility.Visible) { ShowHome(); return; }
        Home.Visibility = Editor.Visibility = Visibility.Collapsed;
        SettingsPage.Visibility = Visibility.Visible;
        ViewChanged?.Invoke();
        ReturnButton.Focus();
    }

    private void ShowHome()
    {
        SettingsPage.Visibility = Editor.Visibility = Visibility.Collapsed;
        Home.Visibility = Visibility.Visible;
        ViewChanged?.Invoke();
        Present();
        (_compact ? CompactMode : CardsMode).Focus();
    }

    private void BackClick(object sender, RoutedEventArgs e) => ShowHome();

    private async void OptionClick(object sender, RoutedEventArgs e)
    {
        var button = (RadioButton)sender;
        string tag = (string)button.Tag;
        switch (button.GroupName)
        {
            case "Palette": _palette = Enum.Parse<Palette>(tag); break;
            case "Language": _english = tag == "en"; break;
            case "Scenario":
                await SelectScenarioAsync(Enum.Parse<Scenario>(tag));
                if (!_closed) ShowHome();
                return;
        }
        ApplyAppearance();
        UpdateSortIndicators();
        Present();
    }

    private void DensityClick(object sender, RoutedEventArgs e) => SetCompact(sender == CompactMode);

    private void SetCompact(bool compact)
    {
        _compact = compact;
        CompactMode.IsChecked = compact;
        CardsMode.IsChecked = !compact;
        _expanded = null;
        Hero.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        SortHeader.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        Rows.ItemTemplate = (DataTemplate)Resources[compact ? "CompactTemplate" : "CardTemplate"];
        Scroller.ScrollToTop();
        Present();
        ViewChanged?.Invoke();
    }

    private void SortClick(object sender, RoutedEventArgs e)
    {
        var key = Enum.Parse<SortBy>((string)((Button)sender).Tag);
        _reverse = key == _sort && !_reverse;
        _sort = key;
        UpdateSortIndicators();
        Present();
    }

    private void UpdateSortIndicators()
    {
        foreach (Button button in SortHeader.Children)
        {
            var key = Enum.Parse<SortBy>((string)button.Tag);
            var label = key switch { SortBy.Profile => "Profiles", SortBy.Session => "Five", _ => key.ToString() };
            button.Content = (string)Resources[label] + (key == _sort ? _reverse ? " ↓" : " ↑" : "");
        }
    }

    private void ToggleCard(object sender, RoutedEventArgs e)
    {
        var id = (Guid)((Button)sender).Tag;
        _expanded = id == _expanded ? null : id;
        Present();
        ViewChanged?.Invoke();
        FocusCard(id);
    }

    private void FocusCard(Guid id, bool editor = false)
    {
        Dispatcher.InvokeAsync(() =>
        {
            var item = Rows.Items.OfType<Card>().FirstOrDefault(c => c.Id == id);
            if (item != null && Rows.ItemContainerGenerator.ContainerFromItem(item) is FrameworkElement row)
            {
                row.BringIntoView();
                row.MoveFocus(new TraversalRequest(editor ? FocusNavigationDirection.Last : FocusNavigationDirection.First));
            }
        }, DispatcherPriority.Loaded);
    }

    private async void RefreshClick(object sender, RoutedEventArgs e)
    {
        if (_session == null) return;
        await RunAsync(async () =>
        {
            await Task.Delay(280);
            await _session.RefreshAsync();
        });
    }

    private void EditClick(object sender, RoutedEventArgs e)
    {
        var card = (Card)((Button)sender).DataContext;
        SessionInput.Text = card.Short.Remaining?.ToString("0") ?? "";
        WeeklyInput.Text = card.Weekly.Remaining?.ToString("0") ?? "";
        ValidationError.Visibility = Visibility.Hidden;
        Home.Visibility = SettingsPage.Visibility = Visibility.Collapsed;
        Editor.Visibility = Visibility.Visible;
        ViewChanged?.Invoke();
        SessionInput.Focus();
        SessionInput.SelectAll();
    }

    private async void SaveClick(object sender, RoutedEventArgs e)
    {
        if (_session == null) return;
        if (!int.TryParse(SessionInput.Text, out int a) || a is < 0 or > 100 ||
            !int.TryParse(WeeklyInput.Text, out int b) || b is < 0 or > 100)
        {
            ValidationError.Visibility = Visibility.Visible;
            return;
        }
        await RunAsync(async () =>
        {
            await _session.SetManualAsync(a, b);
            ShowHome();
        });
    }

    public void Dispose()
    {
        _closed = true;
        _timer.Stop();
        _timer.Tick -= Tick;
        if (!_busy) _session?.Dispose();
    }
}
