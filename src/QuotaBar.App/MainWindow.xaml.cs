using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Runtime.InteropServices;

namespace QuotaBar.App;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        bool smoke = Environment.GetCommandLineArgs().Contains("--smoke-test");
        if (smoke)
        {
            Opacity = 0;
            ShowInTaskbar = ShowActivated = false;
        }
        Board.ViewChanged += ResizeBoard;
        DpiChanged += (_, _) => Dispatcher.InvokeAsync(ResizeBoard);
        Loaded += async (_, _) =>
        {
            ResizeBoard();
            await Board.StartAsync();
            if (smoke)
            {
                UpdateLayout();
                bool ready = Board.DataContext is BoardModel { Cards.Length: 4 } board &&
                    board.Cards.Count(c => c.Manual) == 1 &&
                    board.Cards.All(c => c.Short.Remaining != null && c.Weekly.Remaining != null);
                System.Windows.Application.Current.Shutdown(ready ? 0 : 1);
            }
        };
        Closed += (_, _) => Board.Dispose();
    }

    private void ResizeBoard()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (hwnd == IntPtr.Zero || !GetMonitorInfo(MonitorFromWindow(hwnd, 2), ref info)) return;
        var area = info.Work;
        var dpi = VisualTreeHelper.GetDpi(this);
        Height = Math.Min(Board.PreferredHeight, (area.Bottom - area.Top) / dpi.DpiScaleY - 12);
        Width = Math.Min(492, (area.Right - area.Left) / dpi.DpiScaleX);
        if (!GetWindowRect(hwnd, out var bounds)) return;
        int y = Math.Clamp(bounds.Top, area.Top, area.Bottom - (int)Math.Ceiling(Height * dpi.DpiScaleY));
        if (y != bounds.Top)
            SetWindowPos(hwnd, IntPtr.Zero, bounds.Left, y, 0, 0, 0x0015); // Keep size, Z order and focus.
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Bounds { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public Bounds Monitor, Work; public uint Flags; }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out Bounds bounds);
    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
}
