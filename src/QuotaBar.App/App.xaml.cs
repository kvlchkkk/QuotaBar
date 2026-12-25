using System.Windows;

namespace QuotaBar.App;

public partial class App : System.Windows.Application
{
    private EventWaitHandle? _activate;
    private RegisteredWaitHandle? _listener;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args is ["--connect", var request])
        {
            try { await PersonalFiles.ConnectAsync(request); Shutdown(0); }
            catch (Exception) { Shutdown(2); }
            return;
        }
        bool check = e.Args.Contains("--check-live");
        bool smoke = e.Args.Contains("--smoke-test") || check;
        bool live = check || (!smoke && !e.Args.Contains("--demo") && System.IO.File.Exists(PersonalFiles.Settings));
        if (!smoke)
        {
            _activate = new EventWaitHandle(false, EventResetMode.AutoReset,
                @"Local\QuotaBar.Activate.4278c346", out bool first);
            if (!first)
            {
                _activate.Set();
                Shutdown();
                return;
            }
        }
        LiveSession? session = null;
        if (live)
        {
            try { session = new LiveSession(PersonalFiles.Load(), PersonalFiles.Database, TimeProvider.System); }
            catch (Exception)
            {
                if (!check) MessageBox.Show("Не удалось открыть локальные профили или базу QuotaBar.", "QuotaBar");
                Shutdown(3);
                return;
            }
        }
        var panel = new MainWindow(smoke, session);
        MainWindow = panel;
        if (_activate != null)
            _listener = ThreadPool.RegisterWaitForSingleObject(_activate,
                (_, _) => Dispatcher.InvokeAsync(panel.Reveal), null, Timeout.Infinite, false);
        panel.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _listener?.Unregister(null);
        _activate?.Dispose();
        base.OnExit(e);
    }
}
