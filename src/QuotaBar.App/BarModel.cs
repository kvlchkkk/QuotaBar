using System.Text.Json.Serialization;

namespace QuotaBar.App;

internal enum BarMode { Both, Numbers, Segments, Compact, Rings, Reset }
// Taskbar tiles from the richest to the smallest.
internal enum BarView { Full, Times, Percents, Rings }
internal enum BarPeriod { Short, Week, Minimum }
internal enum BarGroup { All, Codex, Claude, Favorites }
internal enum BarEdge { Free, Top, Bottom, Left, Right }

internal sealed record BarSettings(bool Enabled = true, bool Vertical = false, BarMode Mode = BarMode.Both,
    BarPeriod Period = BarPeriod.Short, BarGroup Group = BarGroup.All, Guid[]? Favorites = null,
    BarEdge Edge = BarEdge.Top, int? X = null, int? Y = null, int Scale = 100, int Opacity = 100,
    bool Topmost = true, bool Locked = false, bool PassThrough = false, bool AutoHide = false,
    bool HideFullscreen = true, char? Shortcut = 'F',
    int? TaskbarPosition = null, bool TaskbarLocked = true)
{
    [JsonIgnore] internal bool Docked => TaskbarPosition.HasValue;
    [JsonIgnore] internal bool FixedPosition => Docked ? TaskbarLocked : Locked;
    [JsonIgnore]
    internal bool Valid => Enum.IsDefined(Mode) && Enum.IsDefined(Period) && Enum.IsDefined(Group)
        && Enum.IsDefined(Edge) && Scale is >= 75 and <= 125 && Opacity is >= 35 and <= 100
        && TaskbarPosition is null or (>= 0 and <= 100)
        && (Shortcut == null || Shortcut is >= 'A' and <= 'Z') && X.HasValue == Y.HasValue;

    internal static BarSettings DefaultFor(char? panelKey) => new(Shortcut: panelKey == 'F' ? null : 'F');
}

internal sealed record BarCell(Card Profile, Meter Main, string Label, string Title, string Detail, string Hint)
{
    // One or two characters that tell accounts apart when the name does not fit.
    public string Mark
    {
        get
        {
            var word = Title.Split(' ', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "";
            return word.Length <= 2 ? word : System.Globalization.StringInfo.GetNextTextElement(word).ToUpperInvariant();
        }
    }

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
            if (c.ChatApp is { } app) hint += T($"\nОткрыть {app} · правый клик — лимиты",
                $"\nOpen {app} · right-click for limits");
            if (c.Manual && !c.ClaudeLinked) hint += c.Live && c.Short.Remaining == null && c.Weekly.Remaining == null
                ? T("\nНажмите, чтобы подключить", "\nClick to connect")
                : T("\nНажмите для ручного ввода", "\nClick for manual entry");
            var detail = next?.Until ?? (c.ClaudeLinked ? c.Note : c.Manual ? T("Вручную", "Manual") : "—");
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

    // All bounds are in physical screen pixels, including negative monitor coordinates.
    internal static Native.Bounds Avoid(Native.Bounds area, Native.Bounds panel, Native.Bounds bar, double dpi)
    {
        int gap = (int)Math.Ceiling(12 * dpi), pad = (int)Math.Round(8 * dpi);
        if (panel.Right + gap <= bar.Left || panel.Left >= bar.Right + gap ||
            panel.Bottom + gap <= bar.Top || panel.Top >= bar.Bottom + gap) return panel;

        int width = panel.Right - panel.Left, height = panel.Bottom - panel.Top;
        int left = area.Left + pad, right = area.Right - pad;
        int top = area.Top + pad, bottom = area.Bottom - pad;
        var candidates = new List<Native.Bounds>(4);

        void TryPlace(int x, int y, int h)
        {
            if (x < left || x + width > right || y < top || y + h > bottom ||
                h < Math.Min(height, (int)Math.Ceiling(160 * dpi))) return;
            candidates.Add(new() { Left = x, Top = y, Right = x + width, Bottom = y + h });
        }

        // The settings page scrolls vertically. Preserve its width and prefer the full height.
        int above = Math.Min(height, bar.Top - gap - top);
        TryPlace(panel.Left, bar.Top - gap - above, above);
        TryPlace(panel.Left, bar.Bottom + gap, Math.Min(height, bottom - bar.Bottom - gap));
        TryPlace(bar.Left - gap - width, panel.Top, height);
        TryPlace(bar.Right + gap, panel.Top, height);

        return candidates.OrderByDescending(r => r.Bottom - r.Top)
            .ThenBy(r => Math.Abs(r.Left - panel.Left) + Math.Abs(r.Top - panel.Top))
            .FirstOrDefault(panel);
    }

    internal static BarEdge Snap(Native.Bounds area, Native.Bounds bar, int distance)
    {
        var edges = new[] { (BarEdge.Top, Math.Abs(bar.Top - area.Top)), (BarEdge.Bottom, Math.Abs(area.Bottom - bar.Bottom)),
            (BarEdge.Left, Math.Abs(bar.Left - area.Left)), (BarEdge.Right, Math.Abs(area.Right - bar.Right)) };
        var nearest = edges.MinBy(pair => pair.Item2);
        return nearest.Item2 <= distance ? nearest.Item1 : BarEdge.Free;
    }
}
