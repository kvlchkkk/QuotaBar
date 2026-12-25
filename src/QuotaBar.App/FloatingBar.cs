using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using static QuotaBar.App.Native;
using Point = QuotaBar.App.Native.Point;

namespace QuotaBar.App;

internal sealed class FloatingBar : Window
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private readonly BarFace _face = new();
    private readonly nint _host;
    private nint _window;
    private BarSettings _settings = new();
    private BoardModel? _data;
    private Palette _palette;
    private bool _editing;
    private bool _english, _folded, _closed, _moving, _placing;
    private long _lastHover;
    private Point _grab;
    private Bounds _normal;

    internal event Action<BarSettings>? Moved;
    internal event Action<Guid>? CardRequested;
    internal event Action? SettingsRequested;

    internal FloatingBar(nint host)
    {
        _host = host;
        Title = "QuotaBar · Floating Bar";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowActivated = false;
        ShowInTaskbar = false;
        SizeToContent = SizeToContent.Manual;
        Width = Height = 1;
        Content = _face;
        _face.OpenCard += key => CardRequested?.Invoke(key);
        _face.OpenOptions += () => SettingsRequested?.Invoke();
        _face.Grip.MouseLeftButtonDown += StartDrag;
        _face.Grip.MouseMove += Drag;
        _face.Grip.MouseLeftButtonUp += (_, _) => EndDrag();
        _face.Grip.LostMouseCapture += (_, _) => EndDrag();
        DpiChanged += (_, _) => Dispatcher.InvokeAsync(ArrangeBar, DispatcherPriority.Loaded);
        MouseEnter += (_, _) => Unfold();
        _timer.Tick += (_, _) => CheckVisibility();
        Closed += (_, _) => { _closed = true; _timer.Stop(); };
    }

    internal void Update(BoardModel model, BarSettings settings, Palette theme, bool english)
    {
        if (_closed) return;
        var changed = _settings != settings;
        _data = model;
        _palette = theme;
        _english = english;
        _settings = settings;
        if (!settings.Enabled)
        {
            _timer.Stop();
            if (IsVisible) Hide();
            _folded = false;
            return;
        }
        if (_window == 0) _window = new WindowInteropHelper(this).EnsureHandle();
        if (changed || !_timer.IsEnabled)
        {
            _lastHover = Environment.TickCount64;
            _folded = false;
        }
        Topmost = settings.Topmost;
        Opacity = settings.Opacity / 100d;
        ApplyStyle();
        ArrangeBar();
        CheckVisibility();
        if (settings.HideFullscreen || settings.AutoHide) _timer.Start();
        else _timer.Stop();
    }

    internal void SetEditing(bool editing)
    {
        if (_closed || _editing == editing) return;
        _editing = editing;
        if (editing) Unfold();
        else _lastHover = Environment.TickCount64;
    }

    internal Bounds? VisibleBounds =>
        IsVisible && GetWindowRect(_window, out var rect) ? rect : null;

    private void ApplyStyle()
    {
        const int extended = -20, tool = 0x80, noActivate = 0x08000000, pass = 0x20;
        var original = GetStyle(_window, extended);
        var flags = original | noActivate | tool;
        flags = _settings.PassThrough ? flags | pass : flags & ~pass;
        if (flags != original) SetStyle(_window, extended, flags);
    }

    internal void ArrangeBar()
    {
        if (_closed || _placing || _moving || !_settings.Enabled || _data == null || _window == 0) return;
        _placing = true;
        try
        {
            var anchor = new Point(_settings.X ?? 0, _settings.Y ?? 0);
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfo(MonitorFromPoint(anchor, 2), ref info)) return;
            var area = info.Work;
            var dpi = Math.Max(1d, GetDpiForWindow(_window)) / 96d;
            int pad = (int)Math.Round(6 * dpi);
            double scale = _settings.Scale / 100d;
            _face.Render(_data, _settings, _palette, _english, _folded);
            _face.LayoutTransform = Transform.Identity;
            _face.UpdateLayout();
            _face.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Size size = _face.DesiredSize;
            if (size.Width <= 0 || size.Height <= 0) return;
            scale = Math.Max(.05, Math.Min(scale, Math.Min(
                (area.Right - area.Left - 2 * pad) / (size.Width * dpi),
                (area.Bottom - area.Top - 2 * pad) / (size.Height * dpi))));
            _face.LayoutTransform = new ScaleTransform(scale, scale);
            var r = BarPlacement.Fit(area, _settings, (int)Math.Ceiling(size.Width * scale * dpi),
                (int)Math.Ceiling(size.Height * scale * dpi), pad);
            if (!_folded) _normal = r;
            else if (_normal.Right > _normal.Left)
            {
                var grip = _settings with
                {
                    X = _normal.Left + (_normal.Right - _normal.Left - r.Right + r.Left) / 2,
                    Y = _normal.Top + (_normal.Bottom - _normal.Top - r.Bottom + r.Top) / 2
                };
                r = BarPlacement.Fit(area, grip, r.Right - r.Left, r.Bottom - r.Top, pad);
            }
            Width = (r.Right - r.Left) / dpi;
            Height = (r.Bottom - r.Top) / dpi;
            SetWindowPos(_window, 0, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, 0x14);
        }
        finally { _placing = false; }
    }

    private void CheckVisibility()
    {
        if (_closed || _moving || !_settings.Enabled || _data == null) return;
        bool suspend = _settings.HideFullscreen && FullscreenOnMonitor();
        if (suspend)
        {
            if (IsVisible) Hide();
            return;
        }
        if (!IsVisible)
        {
            Show();
            ApplyStyle();
            ArrangeBar();
            _lastHover = Environment.TickCount64;
        }
        if (_editing || !_settings.AutoHide || _settings.PassThrough || _folded) return;
        if (IsMouseOver) _lastHover = Environment.TickCount64;
        else if (Environment.TickCount64 - _lastHover >= 3000)
        {
            _folded = true;
            ArrangeBar();
        }
    }

    private bool FullscreenOnMonitor()
    {
        var foreground = GetForegroundWindow();
        if (foreground == 0 || foreground == _host || foreground == _window || foreground == GetShellWindow() ||
            IsIconic(foreground) || !GetWindowRect(foreground, out var r)) return false;
        var monitor = MonitorFromWindow(_window, 2);
        if (monitor != MonitorFromWindow(foreground, 2)) return false;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info) || r.Left > info.Monitor.Left || r.Top > info.Monitor.Top ||
            r.Right < info.Monitor.Right || r.Bottom < info.Monitor.Bottom) return false;
        var name = new StringBuilder(128);
        GetClassName(foreground, name, name.Capacity);
        return name.ToString() is not ("WorkerW" or "Progman" or "Shell_TrayWnd");
    }

    private void Unfold()
    {
        _lastHover = Environment.TickCount64;
        if (!_folded) return;
        _folded = false;
        ArrangeBar();
    }

    private void StartDrag(object sender, MouseButtonEventArgs e)
    {
        if (_settings.Locked || _settings.PassThrough || !GetCursorPos(out var cursor) ||
            !GetWindowRect(_window, out var r)) return;
        _grab = new Point(cursor.X - r.Left, cursor.Y - r.Top);
        _moving = _face.Grip.CaptureMouse();
        e.Handled = true;
    }

    private void Drag(object sender, MouseEventArgs e)
    {
        if (!_moving) return;
        if (e.LeftButton != MouseButtonState.Pressed) { EndDrag(); return; }
        if (GetCursorPos(out var cursor))
            SetWindowPos(_window, 0, cursor.X - _grab.X, cursor.Y - _grab.Y, 0, 0, 0x15);
    }

    private void EndDrag()
    {
        if (!_moving) return;
        _moving = false;
        _face.Grip.ReleaseMouseCapture();
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromWindow(_window, 2), ref info) || !GetWindowRect(_window, out var r)) return;
        int distance = (int)Math.Round(18 * GetDpiForWindow(_window) / 96d);
        _settings = _settings with { Edge = BarPlacement.Snap(info.Work, r, distance),
            X = Math.Max(info.Work.Left, r.Left), Y = Math.Max(info.Work.Top, r.Top) };
        _lastHover = Environment.TickCount64;
        ArrangeBar();
        Moved?.Invoke(_settings);
    }
}
