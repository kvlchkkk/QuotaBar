using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace QuotaBar.App;

public sealed class MeterBar : Control
{
    public static readonly DependencyProperty FractionProperty = DependencyProperty.Register(
        nameof(Fraction), typeof(double), typeof(MeterBar), new FrameworkPropertyMetadata(
            0d, FrameworkPropertyMetadataOptions.AffectsRender));

    public double Fraction
    {
        get => (double)GetValue(FractionProperty);
        set => SetValue(FractionProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var h = ActualHeight;
        dc.DrawRoundedRectangle(Background, null, new Rect(0, 0, ActualWidth, h), h / 2, h / 2);
        if (Fraction > 0)
            dc.DrawRoundedRectangle(Foreground, null, new Rect(0, 0, Math.Max(1, Fraction * ActualWidth), h), h / 2, h / 2);
    }
}

// Solid ring that starts at the top and runs clockwise. Two of them nest inside a taskbar tile.
public sealed class QuotaRing : Control
{
    private const double Stroke = 3.5;
    public static readonly DependencyProperty FractionProperty = DependencyProperty.Register(
        nameof(Fraction), typeof(double), typeof(QuotaRing), new FrameworkPropertyMetadata(
            0d, FrameworkPropertyMetadataOptions.AffectsRender));
    public double Fraction
    {
        get => (double)GetValue(FractionProperty);
        set => SetValue(FractionProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double half = Math.Min(ActualWidth, ActualHeight) / 2, r = half - Stroke / 2;
        if (r <= 0) return;
        var center = new Point(half, half);
        dc.DrawEllipse(null, new Pen(Background, Stroke), center, r, r);
        double part = Math.Clamp(Fraction, 0, 1);
        if (part <= 0) return;
        var pen = new Pen(Foreground, Stroke) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        if (part > .995) { dc.DrawEllipse(null, pen, center, r, r); return; }
        double angle = part * 2 * Math.PI;
        var arc = new StreamGeometry();
        using (var g = arc.Open())
        {
            g.BeginFigure(new Point(half, half - r), false, false);
            g.ArcTo(new Point(half + r * Math.Sin(angle), half - r * Math.Cos(angle)), new Size(r, r), 0,
                part > .5, SweepDirection.Clockwise, true, false);
        }
        arc.Freeze();
        dc.DrawGeometry(null, pen, arc);
    }
}

public sealed class CountdownDial : Control
{
    public static readonly DependencyProperty FractionProperty = DependencyProperty.Register(
        nameof(Fraction), typeof(double), typeof(CountdownDial), new FrameworkPropertyMetadata(
            0d, FrameworkPropertyMetadataOptions.AffectsRender));
    public double Fraction
    {
        get => (double)GetValue(FractionProperty);
        set => SetValue(FractionProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var r = Math.Min(ActualWidth, ActualHeight) * .5;
        Point P(double angle, double radius) => new(r + radius * Math.Sin(angle), r - radius * Math.Cos(angle));
        for (int i = 0; i < 40; ++i)
        {
            double a = i * Math.PI / 20;
            var pen = new Pen(i < Fraction * 40 ? Foreground : Background, 2.15)
            { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            dc.DrawLine(pen, P(a, r - 6), P(a, r - 1.5));
        }
    }
}
