using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace QuotaBar.App;

public sealed class Segments : Control
{
    public static readonly DependencyProperty FractionProperty = DependencyProperty.Register(
        nameof(Fraction), typeof(double), typeof(Segments), new FrameworkPropertyMetadata(
            0d, FrameworkPropertyMetadataOptions.AffectsRender));
    public double Fraction
    {
        get => (double)GetValue(FractionProperty);
        set => SetValue(FractionProperty, value);
    }
    protected override void OnRender(DrawingContext dc)
    {
        double step = (ActualWidth + 2) / 10;
        for (int i = 0; i < 10; i++)
        {
            var r = new Rect(i * step, 0, Math.Max(0, step - 2), ActualHeight);
            dc.DrawRoundedRectangle(Background, null, r, 2, 2);
            r.Width *= Math.Clamp(Fraction * 10 - i, 0, 1);
            if (r.Width > 0) dc.DrawRoundedRectangle(Foreground, null, r, 2, 2);
        }
    }
}

public partial class BarFace : UserControl
{
    internal event Action<Guid>? OpenCard;
    internal event Action<Guid>? OpenChat;
    internal event Action? OpenOptions;
    private (Palette, bool)? _palette;
    private BarCell[] _cells = [];
    private BarSettings? _options;
    private bool _folded;
    private BarView _view;
    private readonly Size?[] _sizes = new Size?[Enum.GetValues<BarView>().Length];

    // Natural size of the rendered view, remembered until the content changes.
    internal Size? Known(BarView view) => _sizes[(int)view];
    internal Size MeasureNatural()
    {
        LayoutTransform = Transform.Identity;
        UpdateLayout();
        Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        _sizes[(int)_view] = DesiredSize;
        return DesiredSize;
    }

    public BarFace() => InitializeComponent();

    private void OptionsClick(object sender, RoutedEventArgs e) => OpenOptions?.Invoke();

    internal void Render(BoardModel model, BarSettings options, Palette palette, bool english, bool folded,
        BarView view = BarView.Full)
    {
        bool appearanceChanged = _palette != (palette, english);
        if (appearanceChanged)
        {
            Appearance.Apply(Resources, palette, english);
            _palette = (palette, english);
        }
        var cells = BarCell.Build(model, options, english);
        var vertical = options.Vertical && !options.Docked;
        string T(string ru, string en) => english ? en : ru;
        Options.ToolTip = T("Настроить полосу", "Floating bar settings");
        AutomationProperties.SetName(Options, (string)Options.ToolTip);
        Grip.ToolTip = options.FixedPosition ? T("Положение закреплено", "Position locked") : T("Перетащите полосу", "Drag to move");
        Grip.Cursor = options.FixedPosition ? Cursors.Arrow : Cursors.SizeAll;
        bool same = !appearanceChanged && _options?.Vertical == options.Vertical && _options.Docked == options.Docked && _options.FixedPosition == options.FixedPosition && _options.Mode == options.Mode && _options.Group == options.Group
            && _folded == folded && _cells.SequenceEqual(cells);
        if (same && _view == view) return;
        if (!same) Array.Clear(_sizes);
        _view = view;
        _options = options;
        _cells = cells;
        _folded = folded;
        Strip.Orientation = Tiles.Orientation = vertical ? Orientation.Vertical : Orientation.Horizontal;
        Grip.Width = vertical ? double.NaN : 21;
        Grip.Height = vertical ? 20 : double.NaN;
        Dots.LayoutTransform = new RotateTransform(vertical ? 90 : 0);
        // The taskbar leaves about 44 units of height, so spend them on text instead of padding.
        Frame.Padding = options.Docked ? new Thickness(3, .5, 3, .5) : new Thickness(5);
        Frame.CornerRadius = new CornerRadius(options.Docked ? 9 : 14);
        Options.Width = vertical ? double.NaN : options.Docked ? 26 : 31;
        Options.Height = vertical ? 28 : double.NaN;
        Grip.Visibility = Tiles.Visibility = folded ? Visibility.Collapsed : Visibility.Visible;
        if (options.Docked && options.FixedPosition) Grip.Visibility = Visibility.Collapsed;
        Tiles.Children.Clear();
        if (folded)
        {
            Options.Width = 32;
            Options.Height = 26;
            UpdateLayout();
            return;
        }
        var template = options.Docked && options.Mode == BarMode.Both ? view switch
        {
            BarView.Times => "TileTimes",
            BarView.Percents => "TilePercents",
            BarView.Rings => "TileMark",
            _ => "TileTaskbar"
        } : "Tile" + options.Mode;
        foreach (var cell in cells)
        {
            var button = new Button
            {
                Content = cell, ContentTemplate = (DataTemplate)Resources[template],
                Margin = vertical ? new Thickness(0, 0, 0, 4) : new Thickness(0, 0, 4, 0),
                Height = double.NaN, ToolTip = (options.Docked && view != BarView.Full ? cell.Title + "\n" : "") + cell.Hint, Focusable = false,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Center
            };
            button.SetResourceReference(BackgroundProperty, "Surface");
            AutomationProperties.SetName(button, cell.Hint);
            button.Cursor = Cursors.Hand;
            button.Click += (_, _) =>
            {
                if (cell.Profile.ChatApp != null) OpenChat?.Invoke(cell.Profile.Id);
                else OpenCard?.Invoke(cell.Profile.Id);
            };
            button.MouseRightButtonUp += (_, e) =>
            {
                e.Handled = true;
                OpenCard?.Invoke(cell.Profile.Id);
            };
            Tiles.Children.Add(button);
        }
        if (cells.Length == 0) Tiles.Children.Add(new TextBlock
        {
            Text = options.Group == BarGroup.Favorites ? T("Выберите избранные", "Choose favorites") : T("Нет профилей", "No profiles"), Margin = new Thickness(8, 5, 10, 5)
        });
        // Flush the child layout before measuring the new orientation or folded grip.
        UpdateLayout();
    }
}
