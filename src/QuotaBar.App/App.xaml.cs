using System.Windows;

namespace QuotaBar.App;

public partial class App : System.Windows.Application
{
    private EventWaitHandle? _activate;
    private RegisteredWaitHandle? _listener;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        bool smoke = e.Args.Contains("--smoke-test");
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
        var panel = new MainWindow(smoke);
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
