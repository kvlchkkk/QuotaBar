using System.Runtime.InteropServices;
using System.Windows.Automation;
using static QuotaBar.App.Native;

namespace QuotaBar.App;

// Reads where Explorer has drawn Start, widgets and app buttons. Positions only, no names.
internal static class TaskbarIcons
{
    internal static Bounds[]? Scan(nint taskbar)
    {
        try
        {
            var request = new CacheRequest { AutomationElementMode = AutomationElementMode.None };
            request.Add(AutomationElement.BoundingRectangleProperty);
            var root = AutomationElement.FromHandle(taskbar);
            using var active = request.Activate();
            var buttons = root.FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
            return [.. buttons.Cast<AutomationElement>().Select(b => b.Cached.BoundingRectangle)
                .Where(r => !r.IsEmpty && r.Width > 0 && r.Height > 0)
                .Select(r => new Bounds
                {
                    Left = (int)Math.Floor(r.Left), Top = (int)Math.Floor(r.Top),
                    Right = (int)Math.Ceiling(r.Right), Bottom = (int)Math.Ceiling(r.Bottom)
                }).OrderBy(r => r.Left)];
        }
        // Explorer may restart or stop answering at any moment. The bar then keeps its plain placement.
        catch (Exception ex) when (ex is ElementNotAvailableException or COMException or ArgumentException
            or InvalidOperationException or TimeoutException or UnauthorizedAccessException) { return null; }
    }

    internal static Bounds[] Gaps(Bounds area, Bounds[] icons)
    {
        var gaps = new List<Bounds>();
        int start = area.Left;
        foreach (var icon in icons.OrderBy(i => i.Left))
        {
            if (icon.Bottom <= area.Top || icon.Top >= area.Bottom || icon.Right <= start) continue;
            if (icon.Left >= area.Right) break;
            if (icon.Left > start) gaps.Add(area with { Left = start, Right = icon.Left });
            start = icon.Right;
        }
        if (start < area.Right) gaps.Add(area with { Left = start });
        return [.. gaps];
    }

    // Widths run from the richest view to the smallest. The gap nearest to the chosen position wins,
    // then the richest view that fits into it. Without any gap the smallest view stays where it was asked to be.
    internal static (int View, Bounds Area) Choose(Bounds area, Bounds[] gaps, int position, int[] widths, int pad)
    {
        int smallest = widths[^1];
        int wanted = TaskbarDock.Fit(area, position, smallest, 1, pad).Left;
        var room = gaps.Where(g => g.Right - g.Left >= smallest + 2 * pad)
            .OrderBy(g => Math.Abs(Math.Clamp(wanted, g.Left + pad, g.Right - pad - smallest) - wanted)).ToArray();
        if (room.Length == 0) return (widths.Length - 1, area);
        return (Array.FindIndex(widths, w => w + 2 * pad <= room[0].Right - room[0].Left), room[0]);
    }
}
