using System.Windows;
using System.Windows.Threading;
using Velopack;
using Velopack.Sources;

namespace QuotaBar.App;

public partial class Dashboard
{
    internal const string ReleaseSource = "https://github.com/kvlchkkk/QuotaBar";
    private readonly DispatcherTimer _updateTimer = new();
    private UpdateManager? _updates;
    private CancellationTokenSource? _download;
    private Func<bool>? _inTray;
    private Action? _quit;
    private bool _manualUpdate;
    internal static readonly TimeSpan CheckInterval = TimeSpan.FromHours(6);

    internal void StartUpdates(Func<bool> inTray, Action quit)
    {
        try
        {
            var manager = new UpdateManager(new GithubSource(ReleaseSource, null, false));
            if (!manager.IsInstalled) return;
            _updates = manager;
            _inTray = inTray;
            _quit = quit;
            VersionText.Text = $"QuotaBar {manager.CurrentVersion}";
            UpdatesPanel.Visibility = Visibility.Visible;
            _updateTimer.Tick += UpdateTick;
            if (UpdateToggle.IsChecked == true) _ = CheckAsync(false);
        }
        catch (Exception)
        {
            // An unrecognized installation must not break the quota monitor.
            StopUpdates();
        }
    }

    internal void StopUpdates()
    {
        _updateTimer.Stop();
        _updateTimer.Tick -= UpdateTick;
        _download?.Cancel();
        _updates = null;
    }

    private void UpdateToggleClick(object sender, RoutedEventArgs e)
    {
        SavePreferences();
        if (UpdateToggle.IsChecked == true) _ = CheckAsync(false);
        else if (!_manualUpdate)
        {
            _updateTimer.Stop();
            _download?.Cancel();
            UpdateProgress.Visibility = Visibility.Collapsed;
            UpdateFeedback.Text = "";
        }
    }

    private void CheckUpdateClick(object sender, RoutedEventArgs e) => _ = CheckAsync(true);
    private void UpdateTick(object? sender, EventArgs e) => _ = CheckAsync(_manualUpdate);

    private async Task CheckAsync(bool manual)
    {
        if (_updates is not { } manager || _download != null || _closed) return;
        _updateTimer.Stop();
        _manualUpdate = manual;
        using var request = new CancellationTokenSource();
        _download = request;
        CheckUpdate.IsEnabled = false;
        var next = CheckInterval;
        try
        {
            if (manager.UpdatePendingRestart == null)
            {
                UpdateFeedback.Text = T("Проверяем версию…", "Checking for updates…");
                var release = await manager.CheckForUpdatesAsync();
                request.Token.ThrowIfCancellationRequested();
                if (release == null)
                {
                    UpdateFeedback.Text = T("Установлена последняя версия.", "Up to date.");
                    return;
                }
                UpdateFeedback.Text = T("Загружаем обновление…", "Downloading update…");
                UpdateProgress.Fraction = 0;
                UpdateProgress.Visibility = Visibility.Visible;
                IProgress<int> progress = new Progress<int>(percent =>
                {
                    if (_download == request && !request.IsCancellationRequested)
                        UpdateProgress.Fraction = Math.Clamp(percent / 100d, 0, 1);
                });
                await manager.DownloadUpdatesAsync(release, progress.Report, request.Token);
                request.Token.ThrowIfCancellationRequested();
            }
            var package = manager.UpdatePendingRestart ?? throw new InvalidOperationException();
            // The updater waits for a clean WPF exit. Never close an open editor.
            if (_busy || PickingDirectory || Editor.Visibility == Visibility.Visible ||
                AccountPage.Visibility == Visibility.Visible || _inTray?.Invoke() != true)
            {
                UpdateProgress.Fraction = 1;
                UpdateProgress.Visibility = Visibility.Visible;
                UpdateFeedback.Text = T("Обновление готово. Закройте настройки и сверните панель в трей.",
                    "Ready. Leave settings and hide the panel to restart.");
                next = TimeSpan.FromSeconds(15);
                return;
            }
            manager.WaitExitThenApplyUpdates(package, true, true, ["--autostart"]);
            _quit!();
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception)
        {
            UpdateFeedback.Text = T("Обновление недоступно. Повторите позже.", "Update unavailable. Try again later.");
        }
        finally
        {
            if (next == CheckInterval) UpdateProgress.Visibility = Visibility.Collapsed;
            _download = null;
            CheckUpdate.IsEnabled = true;
            if (next == CheckInterval) _manualUpdate = false;
            if (!_closed && _updates != null && (_manualUpdate || UpdateToggle.IsChecked == true))
            {
                _updateTimer.Interval = next;
                _updateTimer.Start();
            }
        }
    }
}
