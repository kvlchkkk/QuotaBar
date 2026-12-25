using System.Text.Json.Serialization;

namespace QuotaBar.App;

internal enum BarMode { Both, Numbers, Segments, Compact, Rings, Reset }
internal enum BarPeriod { Short, Week, Minimum }
internal enum BarGroup { All, Codex, Claude, Favorites }
internal enum BarEdge { Free, Top, Bottom, Left, Right }

internal sealed record BarSettings(bool Enabled = true, bool Vertical = false, BarMode Mode = BarMode.Both,
    BarPeriod Period = BarPeriod.Short, BarGroup Group = BarGroup.All, Guid[]? Favorites = null,
    BarEdge Edge = BarEdge.Top, int? X = null, int? Y = null, int Scale = 100, int Opacity = 100,
    bool Topmost = true, bool Locked = false, bool PassThrough = false, bool AutoHide = false,
    bool HideFullscreen = true, char? Shortcut = 'F')
{
    [JsonIgnore]
    internal bool Valid => Enum.IsDefined(Mode) && Enum.IsDefined(Period) && Enum.IsDefined(Group)
        && Enum.IsDefined(Edge) && Scale is >= 75 and <= 125 && Opacity is >= 35 and <= 100
        && (Shortcut == null || Shortcut is >= 'A' and <= 'Z') && X.HasValue == Y.HasValue;

    internal static BarSettings DefaultFor(char? panelKey) => new(Shortcut: panelKey == 'F' ? null : 'F');
}

internal sealed record BarCell(Card Profile, Meter Main, string Label, string Title, string Detail, string Hint)
{
    internal static BarCell[] Build(BoardModel model, BarSettings settings, bool english)
    {
        string T(string ru, string en) => english ? en : ru;
        bool Show(Card c) => settings.Group switch
        {
            BarGroup.Codex => !c.Manual,
            BarGroup.Claude => c.Manual,
            BarGroup.Favorites => settings.Favorites?.Contains(c.Id) == true,
            _ => true
        };
        return model.Cards.Where(Show).OrderBy(c => c.Slot).Select(c =>
        {
            Meter[] pair = [c.Short, c.Weekly];
            var main = settings.Period switch
            {
                BarPeriod.Week => c.Weekly,
                BarPeriod.Minimum => pair.Where(m => m.Remaining != null).MinBy(m => m.Remaining) ?? c.Short,
                _ => c.Short
            };
            var next = pair.Where(m => m.Deadline != null).MinBy(m => m.Deadline);
            if (settings.Mode == BarMode.Reset && next != null) main = next;
            string marker = main == c.Short ? T("5ч", "5h") : T("7д", "7d");
            string label = settings.Mode == BarMode.Reset && next == null ? "" : marker;
            string hint = $"{c.Service} · {c.Alias}\n{c.Short.Label}   {c.Short.Text}   ·   {c.Short.Date}\n" +
                $"{c.Weekly.Label}   {c.Weekly.Text}   ·   {c.Weekly.Date}\n{c.Source}";
            if (c.Note.Length > 0) hint += " · " + c.Note;
            if (c.Manual) hint += T("\nНажмите для ручного ввода", "\nClick for manual entry");
            var detail = next?.Until ?? (c.Manual ? T("Вручную", "Manual") : "—");
            return new BarCell(c, main, label, c.Alias, detail, hint);
        }).ToArray();
    }
}

internal static class BarPlacement
{
    internal static Native.Bounds Fit(Native.Bounds area, BarSettings settings, int width, int height, int margin)
    {
        int pad = Math.Max(0, Math.Min(margin, Math.Min((area.Right - area.Left - 1) / 2, (area.Bottom - area.Top - 1) / 2)));
        width = Math.Clamp(width, 1, Math.Max(1, area.Right - area.Left - 2 * pad));
        height = Math.Clamp(height, 1, Math.Max(1, area.Bottom - area.Top - 2 * pad));
        int left = area.Left + pad, right = area.Right - pad - width;
        int top = area.Top + pad, bottom = area.Bottom - pad - height;
        int x = settings.Edge switch
        {
            BarEdge.Left => left, BarEdge.Right => right,
            _ => Math.Clamp(settings.X ?? left + (right - left) / 2, left, right)
        };
        int y = settings.Edge switch
        {
            BarEdge.Top => top, BarEdge.Bottom => bottom,
            _ => Math.Clamp(settings.Y ?? top + (bottom - top) / 2, top, bottom)
        };
        return new() { Left = x, Top = y, Right = x + width, Bottom = y + height };
    }

    internal static BarEdge Snap(Native.Bounds area, Native.Bounds bar, int distance)
    {
        var edges = new[] { (BarEdge.Top, Math.Abs(bar.Top - area.Top)), (BarEdge.Bottom, Math.Abs(area.Bottom - bar.Bottom)),
            (BarEdge.Left, Math.Abs(bar.Left - area.Left)), (BarEdge.Right, Math.Abs(area.Right - bar.Right)) };
        var nearest = edges.MinBy(pair => pair.Item2);
        return nearest.Item2 <= distance ? nearest.Item1 : BarEdge.Free;
    }
}
