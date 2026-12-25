using static QuotaBar.App.Native;

namespace QuotaBar.App;

// A separate overlay in screen pixels. Explorer and its child windows are never modified.
internal readonly record struct TaskbarDock(nint Handle, Bounds Area)
{
    internal bool Hidden => Handle != 0 && Area.Bottom <= Area.Top;

    internal static TaskbarDock Locate(nint monitor, Bounds screen, double dpi)
    {
        foreach (var name in new[] { "Shell_TrayWnd", "Shell_SecondaryTrayWnd" })
        {
            nint hwnd = 0;
            for (int i = 0; i < 64 && (hwnd = FindWindowEx(0, hwnd, name, null)) != 0; i++)
            {
                if (MonitorFromWindow(hwnd, 2) != monitor || !GetWindowRect(hwnd, out var bar)) continue;
                if (!IsWindowVisible(hwnd)) return new(hwnd, default);
                var tray = FindWindowEx(hwnd, 0, "TrayNotifyWnd", null);
                int? start = tray != 0 && IsWindowVisible(tray) && GetWindowRect(tray, out var rect) ? rect.Left : null;
                return new(hwnd, Available(screen, bar, start, dpi));
            }
        }
        return default;
    }

    internal static Bounds Available(Bounds screen, Bounds bar, int? trayStart, double dpi)
    {
        int left = Math.Max(screen.Left, bar.Left), right = Math.Min(screen.Right, bar.Right);
        int top = Math.Max(screen.Top, bar.Top), bottom = Math.Min(screen.Bottom, bar.Bottom);
        // Ignore the thin activation strip when Windows has hidden its taskbar.
        if (bottom - top < 20 * dpi || right - left < bottom - top) return default;
        int reserve = Math.Min((right - left) / 3, (int)Math.Round(210 * dpi));
        right = trayStart is int x && x >= left + 120 * dpi && x < right ? x : right - reserve;
        return new() { Left = left, Top = top, Right = right, Bottom = bottom };
    }

    internal static Bounds Fit(Bounds area, int position, int width, int height, int pad)
    {
        int room = area.Right - area.Left - width - 2 * pad;
        int x = area.Left + pad + (int)Math.Round(Math.Max(0, room) * position / 100d);
        int y = area.Top + (area.Bottom - area.Top - height) / 2;
        return BarPlacement.Fit(area, new(X: x, Y: y), width, height, pad);
    }

    internal int Position(int left, int width, int pad)
    {
        int room = Area.Right - Area.Left - width - 2 * pad;
        return room <= 0 ? 0 : Math.Clamp((int)Math.Round(100d * (left - Area.Left - pad) / room), 0, 100);
    }

    internal bool Above(nint window)
    {
        // Only raise the overlay again if Explorer itself covered it.
        for (int i = 0; i < 128 && (window = GetWindow(window, 3)) != 0; i++)
            if (window == Handle) return true;
        return false;
    }
}
