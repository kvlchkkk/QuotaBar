using System.Runtime.InteropServices;

namespace QuotaBar.App;

internal static class Native
{
    internal const int Callback = 0x8001, HotKey = 0x312, DisplayChange = 0x7e, SettingChange = 0x1a;
    internal const uint Add = 0, Modify = 1, Delete = 2, SetVersion = 4;
    internal const uint MessageFlag = 1, IconFlag = 2, TipFlag = 4, GuidFlag = 0x20, ShowTip = 0x80;

    [StructLayout(LayoutKind.Sequential)]
    internal struct Point(int x, int y) { public int X = x, Y = y; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Bounds { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MonitorInfo { public int Size; public Bounds Monitor, Work; public uint Flags; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct IconData
    {
        public int Size;
        public nint Window;
        public uint Id, Flags, CallbackMessage;
        public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string? Info;
        public uint Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string? Title;
        public uint InfoFlags;
        public Guid Guid;
        public nint BalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct IconId { public int Size; public nint Window; public uint Id; public Guid Guid; }

    [DllImport("shell32.dll", EntryPoint = "Shell_NotifyIconW")]
    internal static extern bool Notify(uint action, ref IconData data);
    [DllImport("shell32.dll", EntryPoint = "Shell_NotifyIconGetRect")]
    internal static extern int IconRect(ref IconId id, out Bounds rect);
    [DllImport("user32.dll")]
    internal static extern nint CreateIconFromResourceEx(byte[] data, int length, bool icon, int version,
        int width, int height, uint flags);
    [DllImport("user32.dll")]
    internal static extern bool DestroyIcon(nint icon);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    internal static extern int RegisterWindowMessage(string message);
    [DllImport("user32.dll", SetLastError = true)]
    internal static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")]
    internal static extern bool UnregisterHotKey(nint window, int id);
    [DllImport("user32.dll")]
    internal static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")]
    internal static extern nint MonitorFromPoint(Point pt, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    internal static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll")]
    internal static extern bool GetWindowRect(nint hwnd, out Bounds bounds);
    [DllImport("user32.dll")]
    internal static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")]
    internal static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    internal static extern bool PostMessage(nint hwnd, int message, nint wParam, nint lParam);
    [DllImport("user32.dll")]
    internal static extern nint CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    internal static extern bool AppendMenu(nint menu, uint flags, nuint id, string? text);
    [DllImport("user32.dll")]
    internal static extern int TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint hwnd, nint param);
    [DllImport("user32.dll")]
    internal static extern bool DestroyMenu(nint menu);
    [DllImport("user32.dll")]
    internal static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll")]
    internal static extern int GetSystemMetricsForDpi(int index, uint dpi);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    internal static extern nint GetStyle(nint window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    internal static extern nint SetStyle(nint window, int index, nint style);
    [DllImport("user32.dll")]
    internal static extern nint GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    internal static extern nint FindWindowEx(nint parent, nint after, string className, string? title);
    [DllImport("user32.dll")]
    internal static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")]
    internal static extern nint GetWindow(nint window, uint command);
    [DllImport("user32.dll")]
    internal static extern nint GetShellWindow();
    [DllImport("user32.dll")]
    internal static extern nint MonitorFromWindow(nint hwnd, uint flags);
    [DllImport("user32.dll")]
    internal static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    internal static extern int GetClassName(nint hwnd, System.Text.StringBuilder text, int length);
}

internal sealed class PanelShortcut(nint window) : IDisposable
{
    // Use a different registration id for each letter so a conflict preserves the old shortcut.
    public char? Letter { get; private set; }
    public bool Matches(nint id) => Letter is char current && id == current;

    public bool Change(char? letter)
    {
        if (Letter == letter) return true;
        if (letter is char key && (key is < 'A' or > 'Z' ||
            !Native.RegisterHotKey(window, key, 0x4000 | 2 | 1, key))) return false; // no-repeat, Ctrl, Alt
        if (Letter is char old) Native.UnregisterHotKey(window, old);
        Letter = letter;
        return true;
    }

    public void Dispose() => Change(null);
}
