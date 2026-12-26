using System.Windows;

namespace QuotaBar.App;

public partial class App : System.Windows.Application
{
    [STAThread]
    public static void Main()
    {
        // Hooks must run before WPF, IPC, profile access or single-instance checks.
        Velopack.VelopackApp.Build().SetAutoApplyOnStartup(false).Run();
        var app = new App();
        app.InitializeComponent();
        app.Run();
    }

    private EventWaitHandle? _activate;
    private RegisteredWaitHandle? _listener;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args is ["--codex-desktop", var profile])
        {
            try { Shutdown(CodexDesktop.StartInPackage(profile) ? 0 : 2); }
            catch (Exception) { Shutdown(2); }
            return;
        }
        if (e.Args is ["--claude-status", var id])
        {
            try
            {
                if (Guid.TryParseExact(id, "N", out var link)) await ClaudeBridge.CaptureAsync(link);
                Shutdown(0);
            }
            catch (Exception) { Shutdown(2); }
            return;
        }
        if (e.Args is ["--connect", var request])
        {
            try { await PersonalFiles.ConnectAsync(request); Shutdown(0); }
            catch (Exception) { Shutdown(2); }
            return;
        }
        bool check = e.Args.Contains("--check-live");
        bool smoke = e.Args.Contains("--smoke-test") || check;
        bool live = check || (!smoke && !e.Args.Contains("--demo"));
        bool background = live && !smoke && e.Args.Contains("--autostart");
        if (!smoke || check)
        {
            _activate = new EventWaitHandle(false, EventResetMode.AutoReset,
                @"Local\QuotaBar.Activate.4278c346", out bool first);
            if (!first)
            {
                if (!background && !check) _activate.Set();
                Shutdown(check ? 5 : 0);
                return;
            }
        }
        LiveSession? session = null;
        if (live)
        {
            try
            {
                session = new LiveSession(check ? PersonalFiles.Load() : PersonalFiles.LoadOrCreate(),
                PersonalFiles.Database, TimeProvider.System);
            }
            catch (Exception)
            {
                if (!check) MessageBox.Show("Не удалось открыть локальные профили или базу QuotaBar.", "QuotaBar");
                Shutdown(3);
                return;
            }
        }
        var panel = new MainWindow(smoke, session, background);
        MainWindow = panel;
        if (_activate != null && !check)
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
