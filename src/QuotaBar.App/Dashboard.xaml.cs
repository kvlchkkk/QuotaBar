using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace QuotaBar.App;

public partial class Dashboard : UserControl, IDisposable
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(15) };
    private IBoardSession? _session;
    private readonly TimeProvider _clock;
    private bool _english, _privacy, _compact, _reverse, _busy, _closed;
    private Palette _palette;
    private SortBy _sort;
    private Guid? _expanded;
    public event Action? ViewChanged;
    internal bool IsEnglish => _english;
    internal bool IsPrivate => _privacy;
    internal bool Pinned { get; private set; }
    internal event Action? ExitRequested;
    internal event Action? DragFinished;
    internal event Action? ClockChanged;
    internal PanelShortcut? Shortcut { get; set; }
    private bool _shortcutFailed, _trayMissing, _storageFault;
    public double PreferredHeight => BarPage.Visibility == Visibility.Visible ? 692 :
        AccountPage.Visibility == Visibility.Visible ? 652 :
        SettingsPage.Visibility == Visibility.Visible ? (_session is LiveSession ? 758 : 720) :
        Editor.Visibility == Visibility.Visible ? 472 :
        (_compact ? 516 : 704) + (_expanded.HasValue ? 100 : 0) +
        (_session is LiveSession && DataContext is BoardModel model ? (model.Cards.Length - 4) * (_compact ? 62 : 109) : 0);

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

    private void ApplyAppearance()
    {
        Appearance.Apply(Resources, _palette, _english);
        if (_session is LiveSession)
        {
            Resources["DemoLabel"] = _english ? "LOCAL" : "ЛОКАЛЬНО";
            Resources["ManualHelp"] = _english ? "Enter the remaining percentages from Claude. Saved on this PC."
                : "Введите остатки из Claude. Значения сохраняются на этом компьютере.";
            Resources["DemoHelp"] = T("При открытии обновляем данные старше 5 минут. В фоне делаем паузу после 30 минут простоя.",
                "Refresh on opening after 5 minutes. Background checks pause after 30 minutes idle.");
        }
        ShowShellStatus();
    }

    internal void SetTrayStatus(bool available)
    {
        _trayMissing = !available;
        ShowShellStatus();
    }

    internal void SetDefaultShortcut()
    {
        _shortcutFailed = Shortcut?.Change(_desiredShortcut) != true;
        _barFailed = BarShortcut != null && (Bar.Shortcut != null && Bar.Shortcut == _desiredShortcut ||
            !BarShortcut.Change(Bar.Shortcut));
        ShowShellStatus();
    }

    private void ChangeShortcut(object sender, RoutedEventArgs e)
    {
        if (Shortcut == null) return;
        char? requested = sender == DisableShortcut ? null : ShortcutInput.Text.FirstOrDefault();
        _shortcutFailed = requested != null && Bar.Shortcut == requested || !Shortcut.Change(requested);
        if (!_shortcutFailed) { _desiredShortcut = requested; SavePreferences(); }
        ShowShellStatus();
    }

    private void ShowShellStatus()
    {
        string T(string ru, string en) => _english ? en : ru;
        var active = Shortcut?.Letter is char key ? $"Ctrl+Alt+{key}" : T("отключено", "off");
        ShortcutInfo.Text = (_shortcutFailed ? T("Недоступно. Действует ", "Unavailable. Current setting · ")
            : T("Сейчас · ", "Current · ")) + active;
        ShortcutInfo.SetResourceReference(ForegroundProperty, _shortcutFailed ? "Mid" : "Muted");
        ShellNotice.Text = _storageFault ? T("Ошибка базы. Проверьте локальные данные.", "Storage error. Check local files.")
            : _preferences?.Failed == true ? T("Настройки не сохранены. Проверьте файл.", "Settings not saved. Check file.")
            : _trayMissing ? T("Трей недоступен. Выход через настройки.", "Tray unavailable. Quit via settings.")
            : _shortcutFailed || _barFailed ? T("Сочетание недоступно. Откройте настройки.", "Shortcut unavailable. Open settings.") : "";
        ShellNotice.Visibility = ShellNotice.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Status.Visibility = ShellNotice.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
    }

    public async Task StartAsync()
    {
        await SelectScenarioAsync(Scenario.Standard);
        if (!_closed) _timer.Start();
    }

    internal async Task StartLiveAsync(LiveSession live)
    {
        _session = live;
        LiveOptions.Visibility = Visibility.Visible;
        ApplyInterval();
        ScenarioTitle.Visibility = Scenarios.Visibility = Visibility.Collapsed;
        ApplyAppearance();
        await RunAsync(live.InitializeAsync);
        if (!_closed) _timer.Start();
    }

    internal Task RefreshLiveAsync(bool manual = false) => _session is LiveSession live ? RunAsync(async () =>
    {
        var refresh = live.RefreshAsync(manual);
        Present();
        await refresh;
    }) : Task.CompletedTask;

    private async Task RunAsync(Func<Task> work)
    {
        if (_busy || _closed || _storageFault) return;
        _busy = true;
        RefreshButton.IsEnabled = SaveButton.IsEnabled = SettingsPage.IsEnabled = AccountPage.IsEnabled = false;
        try
        {
            await work();
            if (!_closed) Present();
        }
        catch (OperationCanceledException) when (_closed) { }
        catch (Exception ex) when (ex is InvalidOperationException or System.IO.IOException or ArgumentException
            or System.Text.Json.JsonException or System.IO.InvalidDataException or UnauthorizedAccessException)
        {
            if (_closed) return;
            _storageFault = _session is LiveSession;
            ShowHome();
            ShowShellStatus();
            Status.SetCurrentValue(TextBlock.TextProperty, _english ? "Data unavailable" : "Ошибка чтения данных");
        }
        finally
        {
            _busy = false;
            if (_closed) _session?.Dispose();
            else
            {
                SaveButton.IsEnabled = SettingsPage.IsEnabled = AccountPage.IsEnabled = true;
                UpdateRefreshButton();
            }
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

    internal BoardModel? Snapshot() => _session == null ? null :
        BoardModel.Build(_session, _english, _privacy, _expanded, _sort, _reverse);

    private void Present()
    {
        if (_session == null) return;
        UpdateRefreshButton();
        var model = Snapshot();
        if (_session is LiveSession && model is { Cards.Length: > 0 } && model.Cards.All(c => c.Id != TrayKey))
        {
            TrayKey = model.Cards.MinBy(c => c.Slot)!.Id;
            if (_preferences?.Current.Tray != null) SavePreferences();
        }
        DataContext = model;
        if (BarPage.Visibility == Visibility.Visible && model != null)
            BarPreview.Render(model, Bar, _palette, _english, false);
        var warning = _session is DemoSession { Scenario: Scenario.Offline or Scenario.Stale }
            || _session is LiveSession live && (live.Reading || !live.Complete);
        Signal.SetResourceReference(ShapeFill, warning ? "Mid" : "Good");
    }

    private void UpdateRefreshButton()
    {
        int wait = (_session as LiveSession)?.WaitSeconds ?? 0;
        RefreshButton.IsEnabled = !_busy && !_storageFault && wait == 0 &&
            _session is not LiveSession { Profiles.ActiveCount: 0, Profiles.ClaudeLink: null };
        if (_session is LiveSession)
            Resources["Refresh"] = wait > 0 ? (_english ? $"Wait {wait}s" : $"Пауза {wait} с")
                : (_english ? "Refresh" : "Обновить");
    }

    private static readonly DependencyProperty ShapeFill = System.Windows.Shapes.Shape.FillProperty;

    private void Tick(object? sender, EventArgs args)
    {
        if (_busy || _closed) return;
        if (_background && _session is LiveSession { BackgroundDue: true } && ActiveRecently() &&
            AccountPage.Visibility != Visibility.Visible && !PickingDirectory)
        {
            _ = RefreshLiveAsync();
            return;
        }
        // Covers Claude alone. A Codex refresh above already includes it.
        if (_session is LiveSession { ClaudeDue: true } linked && !ManagingAccounts && !_storageFault && ActiveRecently())
        {
            _ = RunAsync(() => linked.ImportClaudeAsync());
            return;
        }
        if (!IsVisible || !Home.IsVisible)
        {
            ClockChanged?.Invoke();
            return;
        }
        var focus = Rows.IsKeyboardFocusWithin ? Keyboard.FocusedElement as Button : null;
        var id = (focus?.DataContext as Card)?.Id;
        Present();
        if (id.HasValue) FocusCard(id.Value, focus?.Tag == null);
    }

    private void DragTitle(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            Window.GetWindow(this)?.DragMove();
            DragFinished?.Invoke();
        }
    }

    private void CloseWindow(object sender, RoutedEventArgs e) => Window.GetWindow(this)?.Close();
    private void QuitClick(object sender, RoutedEventArgs e) => ExitRequested?.Invoke();
    private void TogglePin(object sender, RoutedEventArgs e)
    {
        Pinned = !Pinned;
        SavePreferences();
        PinButton.SetResourceReference(ToolTipProperty, Pinned ? "Unpin" : "Pin");
        PinButton.SetResourceReference(System.Windows.Automation.AutomationProperties.NameProperty, Pinned ? "Unpin" : "Pin");
        PinButton.SetResourceReference(BackgroundProperty, Pinned ? "Wash" : "Canvas");
        PinPath.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, Pinned ? "Accent" : "Muted");
    }

    internal void UpdateClock() => Present();
    internal void TrayRefresh() => RefreshClick(this, new RoutedEventArgs());
    internal void TrayPrivacy() => TogglePrivacy(this, new RoutedEventArgs());
    internal void TraySettings()
    {
        if (SettingsPage.Visibility != Visibility.Visible) OpenSettings(this, new RoutedEventArgs());
    }

    internal void FocusPanel()
    {
        if (BarPage.IsVisible) BarBack.Focus();
        else if (AccountPage.IsVisible) AccountsBack.Focus();
        else if (SettingsPage.IsVisible) ReturnButton.Focus();
        else if (Editor.IsVisible) SessionInput.Focus();
        else (_compact ? CompactMode : CardsMode).Focus();
    }

    private void KeyPressed(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (BarPage.IsVisible) ShowHome();
            else if (AccountPage.IsVisible) BackFromAccounts(this, e);
            else if (!Home.IsVisible) ShowHome();
            else if (_expanded.HasValue) { _expanded = null; Present(); ViewChanged?.Invoke(); }
            else Window.GetWindow(this)?.Close();
        }
        else if (e.Key == Key.F5 && Home.IsVisible) RefreshClick(this, e);
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.P) TogglePrivacy(this, e);
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.B) BarSetupClick(this, e);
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
        SavePreferences();
        if (AccountPage.Visibility == Visibility.Visible) RenderAccounts();
        if (BarPage.Visibility == Visibility.Visible) FillBarOptions();
        Present();
    }

    private void CustomizeClick(object sender, RoutedEventArgs e)
    {
        ThemeOptions.Visibility = ThemeOptions.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        if (ThemeOptions.Visibility == Visibility.Visible) ThemeOptions.BringIntoView();
        ViewChanged?.Invoke();
    }

    private void OpenSettings(object sender, RoutedEventArgs e)
    {
        if (SettingsPage.Visibility == Visibility.Visible) { ShowHome(); return; }
        Home.Visibility = Editor.Visibility = AccountPage.Visibility = BarPage.Visibility = Visibility.Collapsed;
        bool live = _session is LiveSession;
        ThemeOptions.Visibility = live ? Visibility.Collapsed : Visibility.Visible;
        SettingsHelp.Visibility = live ? Visibility.Collapsed : Visibility.Visible;
        SettingsPage.Visibility = Visibility.Visible;
        SettingsPage.ScrollToHome();
        ViewChanged?.Invoke();
        ReturnButton.Focus();
    }

    private void ShowHome()
    {
        SettingsPage.Visibility = Editor.Visibility = AccountPage.Visibility = BarPage.Visibility = Visibility.Collapsed;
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
        SavePreferences();
        Present();
    }

    private void DensityClick(object sender, RoutedEventArgs e) => SetCompact(sender == CompactMode);

    private void SetCompact(bool compact)
    {
        _compact = compact;
        SavePreferences();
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
        SavePreferences();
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

    internal event Action<Guid>? ChatRequested;

    private void OpenLimit(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ContentControl { DataContext: Card { ChatApp: not null } card } ||
            ChatRequested == null) return;
        e.Handled = true;
        ChatRequested(card.Id);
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
        if (_session is LiveSession) { await RefreshLiveAsync(manual: true); return; }
        await RunAsync(async () =>
        {
            await Task.Delay(280);
            await _session.RefreshAsync();
        });
    }

    private void EditClick(object sender, RoutedEventArgs e) => EditManual((Card)((Button)sender).DataContext);

    private void PreviewManual(object sender, TextChangedEventArgs e) => PreviewManualValues();

    private void PreviewManualValues()
    {
        if (ShortPreview == null || WeekPreview == null) return;
        Meter Preview(TextBox input, string label)
        {
            int? value = int.TryParse(input.Text, out int n) && n is >= 0 and <= 100 ? n : null;
            return new(label, value, value.HasValue ? $"{value}%" : "—", Meter.ToneFor(value), "", "", null);
        }
        ShortPreview.Content = Preview(SessionInput, T("5 часов", "5 hours"));
        WeekPreview.Content = Preview(WeeklyInput, T("Неделя", "Weekly"));
    }

    private void EditManual(Card card)
    {
        SessionInput.Text = card.Short.Remaining?.ToString("0") ?? "";
        WeeklyInput.Text = card.Weekly.Remaining?.ToString("0") ?? "";
        PreviewManualValues();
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
        StopUpdates();
        _timer.Stop();
        _timer.Tick -= Tick;
        if (_session is LiveSession live) live.Cancel();
        if (!_busy) _session?.Dispose();
    }
}
