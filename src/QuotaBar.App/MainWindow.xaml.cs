using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using static QuotaBar.App.Native;
using Point = QuotaBar.App.Native.Point;

namespace QuotaBar.App;

public partial class MainWindow : Window
{
    private readonly bool _smoke;
    private readonly LiveSession? _live;
    private readonly bool _backgroundStart;
    private nint _hwnd;
    private HwndSource? _source;
    private TrayIcon? _tray;
    private PanelShortcut? _shortcut;
    internal FloatingBar? Strip { get; private set; }
    private int _taskbarCreated, _slot;
    private bool _quitting, _menu, _attached, _layoutQueued;
    private Point _anchor;
    private bool _dragged;
    private Bounds? _optionsPosition;
    private long _lastDismissed, _lastSelection;
    internal bool TrayReady => _tray?.Registered == true;

    internal MainWindow(bool smoke, LiveSession? live = null, bool backgroundStart = false)
    {
        _smoke = smoke;
        _live = live;
        _backgroundStart = backgroundStart;
        InitializeComponent();
        if (live != null) Title = "QuotaBar";
        if (live != null && !smoke) Board.LoadPreferences(new PreferenceStore(live.DirectoryPath),
            new StartupRegistration(Environment.ProcessPath!));
        if (smoke || backgroundStart)
        {
            Opacity = 0;
            ShowActivated = false;
        }
        Board.ViewChanged += ResizeBoard;
        Board.ExitRequested += Quit;
        Board.DataContextChanged += (_, _) => UpdateSurfaces();
        Board.ClockChanged += () => UpdateSurfaces(Board.Snapshot());
        Board.BarChanged += () =>
        {
            UpdateSurfaces(Board.Snapshot());
            if (Board.BarPage.IsVisible) ResizeBoard();
        };
        IsVisibleChanged += (_, _) =>
        {
            if (_quitting) return;
            if (IsVisible && Board.BarPage.Visibility == Visibility.Visible) ResizeBoard();
            if (!IsVisible)
            {
                _optionsPosition = null;
                Strip?.SetEditing(false);
            }
        };
        Board.DragFinished += RememberPosition;
        DpiChanged += (_, _) => QueueLayout();
        Deactivated += (_, _) =>
        {
            if (!_menu && !Board.PickingDirectory && !Board.Pinned && _tray?.Registered == true && !_quitting && IsVisible)
            {
                _lastDismissed = Environment.TickCount64;
                Hide();
            }
        };
        Loaded += Start;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        GetCursorPos(out _anchor);
        if (!_smoke)
        {
            _source = HwndSource.FromHwnd(_hwnd);
            _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
            _source.AddHook(Receive);
            _tray = new TrayIcon(_hwnd, TrayIcon.Identity(Environment.ProcessPath!));
            _tray.Availability += TrayAvailable;
            Board.Shortcut = _shortcut = new PanelShortcut(_hwnd);
            Board.BarShortcut = new PanelShortcut(_hwnd);
            Board.SetDefaultShortcut();
        }
        ResizeBoard();
    }

    private async void Start(object sender, RoutedEventArgs e)
    {
        Loaded -= Start;
        if (_live == null) await Board.StartAsync();
        else await Board.StartLiveAsync(_live);
        if (_quitting) return;
        if (_smoke)
        {
            UpdateLayout();
            if (_live != null) await Board.RefreshLiveAsync();
            bool ready = Board.DataContext is BoardModel board &&
                (_live != null || board.Cards.Length == 4) &&
                board.Cards.Count(c => c.Manual) == 1 &&
                board.Cards.Where(c => !c.Manual || _live == null).All(c =>
                    c.Short.Remaining != null && c.Weekly.Remaining != null);
            if (_live != null) ready &= _live.Complete;
            System.Windows.Application.Current.Shutdown(!ready ? 1 : _live is { Overlap: <= 0 } ? 4 : 0);
            return;
        }
        if (_tray?.Registered != true) TrayAvailable(false);
        _attached = true;
        if (_tray?.Anchor() is Point anchor) _anchor = anchor;
        ResizeBoard();
        if (_backgroundStart)
        {
            if (_tray?.Registered == true) Hide();
            Opacity = 1;
            ShowActivated = true;
        }
        if (IsVisible) Board.FocusPanel();
        if (_live != null)
        {
            await Board.RefreshLiveAsync();
            if (!_quitting) Board.StartUpdates(() => !IsVisible && !_menu && !_quitting && _opening == null && TrayReady, Quit);
        }
    }

    private void TrayAvailable(bool available)
    {
        Board.SetTrayStatus(available);
        if (Board.Bar.PassThrough && !available && _shortcut?.Letter == null)
            Board.ChangeBar(Board.Bar with { PassThrough = false });
        if (ShowInTaskbar == !available) return;
        // Never leave an inaccessible background process if Explorer is unavailable.
        ShowInTaskbar = !available;
        if (!available && !IsVisible && !_quitting) Reveal();
    }

    private void UpdateSurfaces(BoardModel? snapshot = null)
    {
        if (_quitting || _smoke || _tray == null || (snapshot ?? Board.DataContext) is not BoardModel { Cards.Length: > 0 } model) return;
        UpdateTray(model);
        if (Strip == null && Board.Bar.Enabled)
        {
            Strip = new FloatingBar(_hwnd);
            Strip.Moved += Board.ChangeBar;
            Strip.DpiChanged += (_, _) => QueueLayout();
            Strip.Closed += (_, _) =>
            {
                Strip = null;
                if (!_quitting && Board.Bar.Enabled) Board.ToggleBar();
            };
            Strip.SettingsRequested += ShowBarOptions;
            Strip.ChatRequested += OpenCodex;
            Strip.CardRequested += key =>
            {
                CancelChatRequest();
                Board.OpenFromBar(key);
                Reveal();
            };
        }
        Strip?.Update(model, Board.Bar, Board.ActivePalette, Board.IsEnglish);
    }

    private CancellationTokenSource? _opening;
    private Guid? _openingProfile;

    private void CancelChatRequest()
    {
        var request = _opening;
        _opening = null;
        _openingProfile = null;
        request?.Cancel();
    }

    private async void OpenCodex(Guid key)
    {
        if (_quitting || _live == null || _openingProfile == key ||
            Board.Snapshot()?.Cards.Any(c => c.Id == key && c.OpensCodex) != true ||
            CodexDesktop.ForCard(_live.Profiles, key) is not { } target) return;

        CancelChatRequest();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_live.Lifetime);
        request.CancelAfter(TimeSpan.FromSeconds(18));
        _opening = request;
        _openingProfile = key;
        try
        {
            nint hwnd = 0;
            try { hwnd = await target.OpenAsync(request.Token); }
            catch (Exception) { /* No fallback to a different Codex account. */ }
            if (_quitting || _opening != request || CodexDesktop.ForCard(_live.Profiles, key) != target ||
                Board.Snapshot()?.Cards.Any(c => c.Id == key && c.OpensCodex) != true) return;
            if (!request.IsCancellationRequested && CodexDesktop.Focus(hwnd)) return;
            Board.OpenFromBar(key);
            Reveal();
            Board.ChatUnavailable(hwnd != 0);
        }
        finally
        {
            if (_opening == request) { _opening = null; _openingProfile = null; }
        }
    }

    private void ShowBarOptions()
    {
        CancelChatRequest();
        Board.OpenBarOptions();
        Reveal();
    }

    private void UpdateTray(BoardModel? snapshot = null)
    {
        if (_quitting || _tray == null || (snapshot ?? Board.DataContext) is not BoardModel { Cards.Length: > 0 } model) return;
        var card = model.Cards.FirstOrDefault(c => Board.TrayKey is Guid key ? c.Id == key : c.Slot == _slot)
            ?? model.Cards.MinBy(c => c.Slot)!;
        _slot = card.Slot;
        int size = Math.Clamp(GetSystemMetricsForDpi(49, GetDpiForWindow(_hwnd)), 16, 64);
        _tray.Update(TrayBadge.Read(card, Board.IsEnglish), size);
    }

    private nint Receive(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (_quitting) return 0;
        if (message == _taskbarCreated && message != 0)
        {
            _tray?.Recover();
            QueueLayout();
        }
        else if (message is DisplayChange or SettingChange)
            QueueLayout();
        else if (message == Native.HotKey && Board.BarShortcut?.Matches(wParam) == true)
        {
            handled = true;
            if (!_menu) Board.ToggleBar();
        }
        else if (message == Native.HotKey && _shortcut?.Matches(wParam) == true)
        {
            handled = true;
            if (!_menu)
            {
                if (IsVisible) Hide();
                else Reveal();
            }
        }
        else if (message == Callback && ((long)lParam >> 16 & 0xffff) == 1)
        {
            handled = true;
            int action = (int)(lParam & 0xffff);
            if (action == 0x7b && !_menu) // WM_CONTEXTMENU
                Dispatcher.InvokeAsync(ShowTrayMenu);
            else if (action is 0x202 or 0x400 or 0x401 && !_menu) // WM_LBUTTONUP, NIN_SELECT, NIN_KEYSELECT
            {
                // Some shells deliver both button-up and select for the same click.
                long now = Environment.TickCount64;
                if (_lastSelection != 0 && now - _lastSelection < 120) return 0;
                _lastSelection = now;
                if (IsVisible) Hide();
                else if (action == 0x401 || _lastDismissed == 0 || now - _lastDismissed > 250)
                    ShowPanel(true);
            }
        }
        return 0;
    }

    private void ShowTrayMenu()
    {
        if (_quitting || _menu) return;
        _menu = true;
        TrayAction command;
        try
        {
            GetCursorPos(out var cursor);
            command = TrayMenu.Show(_hwnd, _tray?.Anchor() ?? cursor, Board, _slot, _shortcut?.Letter);
        }
        finally { _menu = false; }
        switch (command)
        {
            case TrayAction.Show: ShowPanel(true); break;
            case TrayAction.Refresh: Board.TrayRefresh(); break;
            case TrayAction.Privacy: Board.TrayPrivacy(); break;
            case TrayAction.Settings:
                Board.TraySettings();
                ShowPanel(true);
                break;
            case TrayAction.Exit: Quit(); break;
            case TrayAction.ToggleBar: Board.ToggleBar(); break;
            case TrayAction.BarOptions: ShowBarOptions(); break;
            case TrayAction.Interactive: Board.ChangeBar(Board.Bar with { PassThrough = false }); break;
            case >= TrayAction.Account:
                _slot = command - TrayAction.Account;
                if (Board.DataContext is BoardModel model && model.Cards.FirstOrDefault(c => c.Slot == _slot) is Card card)
                    Board.ChooseTray(card.Id);
                UpdateTray();
                break;
        }
    }

    internal void Reveal() => ShowPanel(false);

    private void ShowPanel(bool tray)
    {
        if (_quitting) return;
        _optionsPosition = null;
        _attached = tray;
        _dragged = false;
        GetCursorPos(out _anchor);
        if (tray && _tray?.Anchor() is Point anchor) _anchor = anchor;
        Board.UpdateClock();
        ResizeBoard();
        if (!IsVisible) Show();
        SetForegroundWindow(_hwnd);
        Activate();
        Board.FocusPanel();
        if (_live?.Due == true && !Board.ManagingAccounts) _ = Board.RefreshLiveAsync();
    }

    private void RememberPosition()
    {
        if (!GetWindowRect(_hwnd, out var r)) return;
        _optionsPosition = null;
        _anchor = new Point(r.Left, r.Top);
        _dragged = true;
        _attached = false;
        ResizeBoard();
    }

    private void QueueLayout()
    {
        if (_layoutQueued || _quitting) return;
        _layoutQueued = true;
        Dispatcher.InvokeAsync(() =>
        {
            _layoutQueued = false;
            if (_quitting) return;
            UpdateTray();
            Strip?.ArrangeBar();
            if (_attached && _tray?.Anchor() is Point p) _anchor = p;
            ResizeBoard();
        }, DispatcherPriority.Loaded);
    }

    private void ResizeBoard()
    {
        if (_hwnd == 0 || _quitting) return;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromPoint(_anchor, 2), ref info)) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        var rect = Fit(info.Work, _anchor, dpi.DpiScaleX, Board.PreferredHeight, _dragged);
        bool editing = Board.BarPage.Visibility == Visibility.Visible && IsVisible;
        Strip?.SetEditing(editing);
        if (editing)
        {
            // Keep the controls under the pointer while the preview changes size.
            if (_optionsPosition is { } previous)
                rect = Fit(info.Work, new Point(previous.Left, previous.Top), dpi.DpiScaleX, Board.PreferredHeight, true);
            if (Strip?.VisibleBounds is { } bar)
                rect = BarPlacement.Avoid(info.Work, rect, bar, dpi.DpiScaleX);
            _optionsPosition = rect;
        }
        else _optionsPosition = null;
        Width = (rect.Right - rect.Left) / dpi.DpiScaleX;
        Height = (rect.Bottom - rect.Top) / dpi.DpiScaleY;
        SetWindowPos(_hwnd, 0, rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top, 0x14);
    }

    internal static Bounds Fit(Bounds area, Point anchor, double scale, double height, bool dragged)
    {
        int pad = (int)Math.Round(8 * scale);
        int width = Math.Min((int)Math.Ceiling(492 * scale), Math.Max(1, area.Right - area.Left - pad * 2));
        int h = Math.Min((int)Math.Ceiling(height * scale), Math.Max(1, area.Bottom - area.Top - pad * 2));
        int x = dragged || anchor.X < area.Left + width ? anchor.X : anchor.X - width;
        int y = dragged ? anchor.Y : anchor.Y - h - pad >= area.Top ? anchor.Y - h - pad : anchor.Y + pad;
        x = Math.Clamp(x, area.Left + pad, Math.Max(area.Left + pad, area.Right - pad - width));
        y = Math.Clamp(y, area.Top + pad, Math.Max(area.Top + pad, area.Bottom - pad - h));
        return new Bounds { Left = x, Top = y, Right = x + width, Bottom = y + h };
    }

    internal void Quit()
    {
        _quitting = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_quitting && _tray?.Registered == true)
        {
            e.Cancel = true;
            Hide();
        }
        else
        {
            _quitting = true;
            CancelChatRequest();
            _source?.RemoveHook(Receive);
            _shortcut?.Dispose();
            Board.BarShortcut?.Dispose();
            Strip?.Close();
            _tray?.Dispose();
            Board.Dispose();
        }
        base.OnClosing(e);
    }
}
