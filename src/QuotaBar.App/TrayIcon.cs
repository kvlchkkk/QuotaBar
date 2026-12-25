using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Threading;
using static QuotaBar.App.Native;

namespace QuotaBar.App;

internal sealed class TrayIcon : IDisposable
{
    private readonly DispatcherTimer _retry = new();
    private IconData _data;
    private (int? Percent, int Size)? _rendered;
    private int _attempts;
    private bool _disposed;
    public bool Registered { get; private set; }
    public event Action<bool>? Availability;

    public TrayIcon(nint hwnd, Guid guid)
    {
        _data = new IconData
        {
            Size = Marshal.SizeOf<IconData>(),
            Window = hwnd,
            Guid = guid,
            Id = 1,
            CallbackMessage = Callback,
            Version = 4,
            Tip = "QuotaBar"
        };
        _retry.Tick += Retry;
    }

    // Explorer binds a GUID to an executable path. Portable copies need distinct IDs.
    internal static Guid Identity(string path) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes("QuotaBar.Tray|" + path.ToUpperInvariant())).AsSpan(0, 16));

    internal Point? Anchor()
    {
        var id = new IconId { Size = Marshal.SizeOf<IconId>(), Window = _data.Window, Guid = _data.Guid, Id = _data.Id };
        return Registered && IconRect(ref id, out var r) == 0 && r.Right > r.Left && r.Bottom > r.Top
            ? new Point((r.Left + r.Right) / 2, (r.Top + r.Bottom) / 2) : null;
    }

    public void Update(TrayBadge badge, int size)
    {
        if (_disposed) return;
        bool redraw = _rendered != (badge.Percent, size);
        if (!redraw && _data.Tip == badge.Tip) return;
        if (redraw)
        {
            var next = TrayRaster.Create(badge.Percent, size);
            if (next == 0)
            {
                if (_data.Icon == 0) Availability?.Invoke(false);
                return;
            }
            if (_data.Icon != 0) DestroyIcon(_data.Icon);
            _data.Icon = next;
            _rendered = (badge.Percent, size);
        }
        _data.Tip = badge.Tip;
        if (!_retry.IsEnabled) Publish();
    }

    internal void Recover()
    {
        if (_disposed || _data.Icon == 0) return;
        _retry.Stop();
        _attempts = 0;
        Registered = false;
        Publish();
    }

    private void Publish()
    {
        _data.Flags = GuidFlag | IconFlag | MessageFlag | TipFlag | ShowTip;
        bool ok = Registered && Notify(Modify, ref _data);
        if (!ok)
        {
            // Modify also handles a duplicate TaskbarCreated broadcast without adding a second icon.
            ok = (Notify(Add, ref _data) || Notify(Modify, ref _data)) && Notify(SetVersion, ref _data);
            if (!ok) Notify(Delete, ref _data);
        }
        Registered = ok;
        if (ok) _attempts = 0;
        else if (_attempts < 5)
        {
            _retry.Interval = TimeSpan.FromSeconds(1 << _attempts++);
            _retry.Start();
        }
        Availability?.Invoke(ok);
    }

    private void Retry(object? sender, EventArgs e)
    {
        _retry.Stop();
        if (!_disposed) Publish();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _retry.Stop();
        _retry.Tick -= Retry;
        if (Registered) Notify(Delete, ref _data);
        Registered = false;
        if (_data.Icon != 0) DestroyIcon(_data.Icon);
        _data.Icon = 0;
    }
}

internal enum TrayAction { None, Show, Refresh, Privacy, Settings, Exit, ToggleBar, BarOptions, Interactive, Account = 100 }

internal static class TrayMenu
{
    internal static TrayAction Show(nint hwnd, Point at, Dashboard board, int selected, char? shortcut)
    {
        nint menu = CreatePopupMenu();
        if (menu == 0) return TrayAction.None;
        try
        {
            string T(string ru, string en) => board.IsEnglish ? en : ru;
            void Item(TrayAction id, string label, bool active = false) =>
                AppendMenu(menu, active ? 8u : 0u, (nuint)id, label);
            void Separator() => AppendMenu(menu, 0x800, 0, null);

            Item(TrayAction.Show, T("Открыть QuotaBar", "Open QuotaBar") +
                (shortcut is char key ? $"\tCtrl+Alt+{key}" : ""));
            Item(TrayAction.Refresh, T("Обновить", "Refresh"));
            Item(TrayAction.Privacy, T("Скрыть имена", "Hide names"), board.IsPrivate);
            Item(TrayAction.Settings, T("Настройки", "Settings"));
            Separator();
            Item(TrayAction.ToggleBar, T("Плавающая полоса", "Floating bar") +
                (board.BarShortcut?.Letter is char letter ? $"\tCtrl+Alt+{letter}" : ""), board.Bar.Enabled);
            Item(TrayAction.BarOptions, T("Настроить полосу", "Floating bar settings"));
            if (board.Bar.PassThrough)
                Item(TrayAction.Interactive, T("Вернуть клики по полосе", "Enable bar clicks"));
            Separator();
            AppendMenu(menu, 1, 0, T("Аккаунт на значке", "Tray account"));
            if (board.DataContext is BoardModel model)
                foreach (var card in model.Cards.OrderBy(c => c.Slot))
                    Item(TrayAction.Account + card.Slot, $"{card.Service} · {card.Alias.Replace("&", "&&")}", card.Slot == selected);
            Separator();
            Item(TrayAction.Exit, T("Выход", "Exit"));
            SetForegroundWindow(hwnd);
            // TPM_RETURNCMD | TPM_NONOTIFY | TPM_RIGHTBUTTON | TPM_RIGHTALIGN | TPM_BOTTOMALIGN
            return (TrayAction)TrackPopupMenuEx(menu, 0x1aa, at.X, at.Y, hwnd, 0);
        }
        finally
        {
            PostMessage(hwnd, 0, 0, 0);
            DestroyMenu(menu);
        }
    }
}
