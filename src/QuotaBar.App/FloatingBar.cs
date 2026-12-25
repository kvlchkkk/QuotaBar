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
    private TaskbarDock _dock;
    internal Func<nint, Bounds, double, TaskbarDock> FindDock { get; init; } = TaskbarDock.Locate;

    private nint TargetMonitor() => MonitorFromPoint(new Point(_settings.X ?? 0, _settings.Y ?? 0), 2);
    private double Dpi => Math.Max(1d, GetDpiForWindow(_window)) / 96d;
    private int DockPadding => Math.Max(1, (int)Math.Round(2 * Dpi));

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
        Topmost = settings.Docked || settings.Topmost;
        Opacity = settings.Opacity / 100d;
        ApplyStyle();
        ArrangeBar();
        CheckVisibility();
        if (settings.Docked || settings.HideFullscreen || settings.AutoHide) _timer.Start();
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
            var monitor = TargetMonitor();
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfo(monitor, ref info)) return;
            var dpi = Dpi;
            _dock = _settings.Docked ? FindDock(monitor, info.Monitor, dpi) : default;
            if (_dock.Hidden) return;
            bool onTaskbar = _dock.Handle != 0;
            var area = onTaskbar ? _dock.Area : info.Work;
            int pad = onTaskbar ? DockPadding : (int)Math.Round(6 * dpi);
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
            int width = (int)Math.Ceiling(size.Width * scale * dpi);
            int height = (int)Math.Ceiling(size.Height * scale * dpi);
            var r = onTaskbar ? TaskbarDock.Fit(area, _settings.TaskbarPosition!.Value, width, height, pad)
                : BarPlacement.Fit(area, _settings.Docked ? _settings with { Edge = BarEdge.Bottom } : _settings,
                    width, height, pad);
            if (!_folded) _normal = r;
            else if (_normal.Right > _normal.Left)
            {
                var grip = _settings with
                {
                    X = _normal.Left + (_normal.Right - _normal.Left - r.Right + r.Left) / 2,
                    Y = _normal.Top + (_normal.Bottom - _normal.Top - r.Bottom + r.Top) / 2
                };
                r = BarPlacement.Fit(area, onTaskbar ? grip with { Edge = BarEdge.Free } : grip, r.Right - r.Left, r.Bottom - r.Top, pad);
            }
            Width = (r.Right - r.Left) / dpi;
            Height = (r.Bottom - r.Top) / dpi;
            // Keep the overlay above Explorer without activating or reordering its owner.
            SetWindowPos(_window, onTaskbar ? -1 : 0, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top,
                onTaskbar ? 0x50u : 0x14u);
        }
        finally { _placing = false; }
    }

    private void CheckVisibility()
    {
        if (_closed || _moving || !_settings.Enabled || _data == null) return;
        if (_settings.Docked)
        {
            var monitor = TargetMonitor();
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(monitor, ref info) && _dock != FindDock(monitor, info.Monitor, Dpi)) ArrangeBar();
        }
        bool suspend = _dock.Hidden || _settings.HideFullscreen && FullscreenOnMonitor();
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
        if (_dock.Handle != 0 && _dock.Above(_window))
            SetWindowPos(_window, -1, 0, 0, 0, 0, 0x53);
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
        if (_settings.FixedPosition || _settings.PassThrough || !GetCursorPos(out var cursor) ||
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
        int distance = (int)Math.Round(18 * Dpi);
        var dock = FindDock(MonitorFromWindow(_window, 2), info.Monitor, Dpi);
        if (dock.Handle != 0 && !dock.Hidden && GetCursorPos(out var cursor) &&
            cursor.Y >= dock.Area.Top && cursor.Y < dock.Area.Bottom &&
            cursor.X >= dock.Area.Left && cursor.X < dock.Area.Right)
        {
            _settings = _settings with
            {
                TaskbarPosition = dock.Position(r.Left, r.Right - r.Left, DockPadding),
                TaskbarLocked = !_settings.Docked, X = cursor.X, Y = cursor.Y
            };
        }
        else
            _settings = _settings with { Edge = BarPlacement.Snap(info.Work, r, distance), TaskbarPosition = null,
                X = Math.Clamp(r.Left, info.Work.Left, info.Work.Right - 1),
                Y = Math.Clamp(r.Top, info.Work.Top, info.Work.Bottom - 1) };
        _lastHover = Environment.TickCount64;
        ArrangeBar();
        Moved?.Invoke(_settings);
    }
}
