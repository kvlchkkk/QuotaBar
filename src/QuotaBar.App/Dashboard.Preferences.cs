using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;

namespace QuotaBar.App;

public partial class Dashboard
{
    private PreferenceStore? _preferences;
    private StartupRegistration? _startup;
    private char? _desiredShortcut = 'Q';
    private bool _restoring, _background;
    private int _minutes = 15;
    internal Guid? TrayKey { get; private set; }

    internal void LoadPreferences(PreferenceStore preferences, StartupRegistration? startup)
    {
        _restoring = true;
        _preferences = preferences;
        _startup = startup;
        preferences.Load();
        var p = preferences.Current;
        _palette = p.Theme;
        _english = p.English;
        _privacy = p.Private;
        _desiredShortcut = p.Shortcut;
        Bar = p.Bar ?? BarSettings.DefaultFor(p.Shortcut);
        _background = p.Background;
        UpdateToggle.IsChecked = p.AutoUpdate;
        TrayKey = p.Tray;
        _sort = p.Sort;
        _reverse = p.Reverse;
        Slash.Visibility = _privacy ? Visibility.Visible : Visibility.Collapsed;
        ShortcutInput.Text = (_desiredShortcut ?? 'Q').ToString();
        BackgroundToggle.IsChecked = _background;
        _minutes = p.RefreshMinutes is 1 or 5 ? p.RefreshMinutes : 15;
        (_minutes switch { 1 => Every1, 5 => Every5, _ => Every15 }).IsChecked = true;
        ApplyInterval();
        var startupState = _startup?.Enabled();
        StartupToggle.IsChecked = startupState == true;
        StartupToggle.IsEnabled = startupState.HasValue;
        (_english ? English : Russian).IsChecked = true;
        (_palette switch { Palette.Dark => Dark, Palette.Light => Light, Palette.Oled => Oled, _ => SystemMode }).IsChecked = true;
        if (Pinned != p.Pinned) TogglePin(PinButton, new RoutedEventArgs());
        ApplyAppearance();
        UpdateSortIndicators();
        SetCompact(p.Compact);
        _restoring = false;
    }

    private void SavePreferences()
    {
        if (_restoring || _preferences == null) return;
        _preferences.Save(new(_palette, _english, _compact, _privacy, Pinned, _sort, _reverse,
            _desiredShortcut, TrayKey, _background, Bar, _minutes, UpdateToggle.IsChecked == true));
        ShowShellStatus();
    }

    internal void ChooseTray(Guid key)
    {
        TrayKey = key;
        SavePreferences();
    }

    private void StartupClick(object sender, RoutedEventArgs e)
    {
        if (_startup?.TrySet(StartupToggle.IsChecked == true) != true)
        {
            StartupToggle.IsChecked = _startup?.Enabled() == true;
            OptionsFeedback.Text = T("Не удалось изменить автозапуск.", "Could not change startup.");
        }
        else OptionsFeedback.Text = StartupToggle.IsChecked == true
            ? T("При входе программа появится в трее.", "Starts in the tray at sign-in.")
            : T("Автозапуск отключён.", "Startup disabled.");
    }

    private void BackgroundClick(object sender, RoutedEventArgs e)
    {
        _background = BackgroundToggle.IsChecked == true;
        ApplyInterval();
        SavePreferences();
    }

    private void IntervalClick(object sender, RoutedEventArgs e)
    {
        _minutes = int.Parse((string)((RadioButton)sender).Tag);
        ApplyInterval();
        SavePreferences();
    }

    private void ApplyInterval()
    {
        Intervals.IsEnabled = _background;
        if (_session is LiveSession live) live.Interval = _background ? _minutes : 15;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInput { public uint Size, Time; }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LastInput info);

    private bool ActiveRecently()
    {
        var input = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
        return GetLastInputInfo(ref input) && unchecked((uint)Environment.TickCount - input.Time) < 30 * 60 * 1000;
    }

    private string T(string ru, string en) => _english ? en : ru;
}
