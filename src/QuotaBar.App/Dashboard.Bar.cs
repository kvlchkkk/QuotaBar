using System.Windows;
using System.Windows.Controls;

namespace QuotaBar.App;

public partial class Dashboard
{
    internal BarSettings Bar { get; private set; } = new();
    internal Palette ActivePalette => _palette;
    internal PanelShortcut? BarShortcut { get; set; }
    internal event Action? BarChanged;
    private bool _barFailed, _filling;

    internal void ChangeBar(BarSettings settings)
    {
        if (_closed || !settings.Valid) return;
        if (settings.PassThrough && _trayMissing && Shortcut?.Letter == null)
            settings = settings with { PassThrough = false };
        if (settings.PassThrough) settings = settings with { AutoHide = false };
        Bar = settings;
        SavePreferences();
        if (BarPage.Visibility == Visibility.Visible) FillBarOptions();
        BarChanged?.Invoke();
    }

    internal void ToggleBar() => ChangeBar(Bar with { Enabled = !Bar.Enabled });

    internal void OpenFromBar(Guid key)
    {
        if (Snapshot()?.Cards.FirstOrDefault(c => c.Id == key) is not Card card) return;
        bool edit = card.Manual && !card.ClaudeLinked;
        _expanded = edit ? null : key;
        ShowHome();
        if (edit && card.Live && card.Short.Remaining == null && card.Weekly.Remaining == null && OpenAccount(key)) return;
        if (edit) EditManual(card);
        else FocusCard(key);
    }

    internal void ChatUnavailable(string app, bool found) => Status.SetCurrentValue(TextBlock.TextProperty, found
        ? T($"Окно {app} в фоне", $"{app} is in the background")
        : T($"Не удалось открыть {app}", $"Could not open {app}"));

    private void BarSetupClick(object sender, RoutedEventArgs e)
    {
        if (BarPage.Visibility == Visibility.Visible) ShowHome();
        else OpenBarOptions();
    }

    internal void OpenBarOptions()
    {
        Home.Visibility = AccountPage.Visibility = SettingsPage.Visibility = Editor.Visibility = Visibility.Collapsed;
        BarPage.Visibility = Visibility.Visible;
        BarPage.ScrollToHome();
        BarKeyInput.Text = (Bar.Shortcut ?? 'F').ToString();
        FillBarOptions();
        ViewChanged?.Invoke();
        BarBack.Focus();
    }

    private void FillBarOptions()
    {
        _filling = true;
        try
        {
            if (Snapshot() is { } preview)
                BarPreview.Render(preview, Bar, _palette, _english, false);
            BarEnabledToggle.IsChecked = Bar.Enabled;
            BarTopmostToggle.IsChecked = Bar.Docked || Bar.Topmost;
            BarTopmostToggle.IsEnabled = !Bar.Docked;
            TaskbarPlacement.Visibility = Bar.Docked ? Visibility.Visible : Visibility.Collapsed;
            DesktopEdges.Visibility = Bar.Docked ? Visibility.Collapsed : Visibility.Visible;
            TaskbarSlider.Value = Bar.TaskbarPosition ?? 8;
            TaskbarValue.Text = $"{TaskbarSlider.Value:0}%";
            BarLockedToggle.IsChecked = Bar.FixedPosition;
            BarPassToggle.IsChecked = Bar.PassThrough;
            BarFullscreenToggle.IsChecked = Bar.HideFullscreen;
            BarAutoHideToggle.IsChecked = Bar.AutoHide;
            BarAutoHideToggle.IsEnabled = !Bar.PassThrough;
            BarPassToggle.IsEnabled = !_trayMissing || Shortcut?.Letter != null;
            BarScaleSlider.Value = Bar.Scale;
            BarOpacitySlider.Value = Bar.Opacity;
            BarScaleValue.Text = $"{Bar.Scale}%";
            BarOpacityValue.Text = $"{Bar.Opacity}%";
            ((RadioButton)FindName("Mode" + Bar.Mode)).IsChecked = true;
            ((RadioButton)FindName("Group" + Bar.Group)).IsChecked = true;
            ((RadioButton)FindName("Period" + Bar.Period)).IsChecked = true;
            ((RadioButton)FindName("Edge" + Bar.Edge)).IsChecked = true;
            (Bar.Docked ? DirectionTaskbar : Bar.Vertical ? DirectionVertical : DirectionHorizontal).IsChecked = true;
            PeriodMinimum.IsEnabled = PeriodWeek.IsEnabled = PeriodShort.IsEnabled =
                Bar.Mode is not (BarMode.Both or BarMode.Reset);
            BarFavoritesPanel.Visibility = Bar.Group == BarGroup.Favorites ? Visibility.Visible : Visibility.Collapsed;
            BarFavoritesPanel.Children.Clear();
            if (Bar.Group == BarGroup.Favorites && Snapshot() is BoardModel model)
                foreach (var card in model.Cards.OrderBy(c => c.Slot))
                {
                    var toggle = new CheckBox
                    {
                        Content = card.Alias, Tag = card.Id, Margin = new Thickness(4, 3, 10, 4), MaxWidth = 190,
                        IsChecked = Bar.Favorites?.Contains(card.Id) == true
                    };
                    toggle.SetResourceReference(ForegroundProperty, "Ink");
                    toggle.Click += (_, _) =>
                    {
                        var favorites = (Bar.Favorites ?? []).ToHashSet();
                        if (!favorites.Add(card.Id)) favorites.Remove(card.Id);
                        ChangeBar(Bar with { Favorites = [.. favorites] });
                        BarFavoritesPanel.Children.OfType<CheckBox>().FirstOrDefault(c => Equals(c.Tag, card.Id))?.Focus();
                    };
                    BarFavoritesPanel.Children.Add(toggle);
                }
            string key = BarShortcut?.Letter is char letter ? $"Ctrl+Alt+{letter}" : T("отключено", "off");
            BarHint.Text = (_barFailed ? T("Сочетание занято или неверно. ", "Shortcut invalid or in use. ") : "") +
                T("Сейчас · ", "Current · ") + key + (Bar.PassThrough
                    ? T(" · Вернуть клики можно в трее.", " · Restore clicks from the tray.") : "");
            BarHint.SetResourceReference(ForegroundProperty, _barFailed ? "Mid" : "Muted");
        }
        finally { _filling = false; }
    }

    private void BarSwitch(object sender, RoutedEventArgs e)
    {
        ChangeBar(Bar with
        {
            Enabled = BarEnabledToggle.IsChecked == true,
            Topmost = Bar.Docked ? Bar.Topmost : BarTopmostToggle.IsChecked == true,
            Locked = Bar.Docked ? Bar.Locked : BarLockedToggle.IsChecked == true,
            TaskbarLocked = Bar.Docked ? BarLockedToggle.IsChecked == true : Bar.TaskbarLocked,
            AutoHide = BarAutoHideToggle.IsChecked == true,
            PassThrough = BarPassToggle.IsChecked == true,
            HideFullscreen = BarFullscreenToggle.IsChecked == true
        });
    }

    private void BarChoice(object sender, RoutedEventArgs e)
    {
        var control = (RadioButton)sender;
        string tag = (string)control.Tag;
        ChangeBar(control.GroupName switch
        {
            "Mode" => Bar with { Mode = Enum.Parse<BarMode>(tag) },
            "Group" => Bar with { Group = Enum.Parse<BarGroup>(tag) },
            "Period" => Bar with { Period = Enum.Parse<BarPeriod>(tag) },
            "Direction" when tag == "Taskbar" => Bar with { TaskbarPosition = Bar.TaskbarPosition ?? 8, TaskbarLocked = true, Enabled = true },
            "Direction" => Bar with { Vertical = tag == "Vertical", TaskbarPosition = null },
            "Edge" => Bar with { Edge = Enum.Parse<BarEdge>(tag) },
            _ => Bar
        });
    }

    private void BarSlider(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_filling || !IsInitialized) return;
        ChangeBar(sender == TaskbarSlider ? Bar with { TaskbarPosition = (int)Math.Round(e.NewValue) }
            : sender == BarScaleSlider ? Bar with { Scale = (int)Math.Round(e.NewValue) }
            : Bar with { Opacity = (int)Math.Round(e.NewValue) });
    }

    private void BarKeyClick(object sender, RoutedEventArgs e)
    {
        char? letter = sender == BarDisable ? null : BarKeyInput.Text.FirstOrDefault();
        _barFailed = letter != null && letter == _desiredShortcut || BarShortcut?.Change(letter) != true;
        if (!_barFailed) ChangeBar(Bar with { Shortcut = letter });
        else FillBarOptions();
        ShowShellStatus();
    }

    private void BarResetClick(object sender, RoutedEventArgs e) =>
        ChangeBar(Bar with { X = null, Y = null, TaskbarPosition = null, Edge = BarEdge.Top, Locked = false, PassThrough = false, Enabled = true });
}
