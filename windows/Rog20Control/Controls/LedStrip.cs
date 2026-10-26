using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Rog20Control;

/// <summary>
/// One zone's LEDs as a flowing grid of cells (a 130-key keyboard wraps onto a few rows). Click paints a cell
/// with the brush colour, dragging paints a run, right-click picks a cell's colour up as the brush. One element
/// per zone instead of one per LED keeps a whole rig of LEDs cheap to lay out and redraw.
/// </summary>
public sealed class LedStrip : FrameworkElement
{
    public static readonly DependencyProperty ZoneProperty = DependencyProperty.Register(nameof(Zone), typeof(LedZone), typeof(LedStrip),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender,
            (d, e) => ((LedStrip)d).OnZone(e)));

    public LedZone? Zone { get => (LedZone?)GetValue(ZoneProperty); set => SetValue(ZoneProperty, value); }

    private const double Cell = 17, Gap = 3;
    private static readonly Pen CellPen = new(new SolidColorBrush(Color.FromArgb(0x40, 0, 0, 0)), 1);
    private static readonly Pen HoverPen = new((Brush)Application.Current.FindResource("Text"), 1.5);
    private int _hover = -1, _last = -1;

    public LedStrip()
    {
        Cursor = Cursors.Pen;
        ToolTipService.SetInitialShowDelay(this, 250);
        Loaded += (_, _) => Listen(Zone, true);
        Unloaded += (_, _) => Listen(Zone, false);
    }

    private void OnZone(DependencyPropertyChangedEventArgs e)
    {
        Listen(e.OldValue as LedZone, false);
        if (IsLoaded) Listen(e.NewValue as LedZone, true);
    }

    private void Listen(LedZone? zone, bool on)
    {
        if (zone == null) return;
        zone.Device.Rgb.LedsChanged -= InvalidateVisual;
        if (on) zone.Device.Rgb.LedsChanged += InvalidateVisual;
    }

    private int PerRow(double width) => Math.Max(1, (int)((width + Gap) / (Cell + Gap)));

    /// <summary>Cells per row as measured: layout rounding can arrange the strip a fraction narrower, which mustn't wrap a cell.</summary>
    private int _perRow = 1;

    protected override Size MeasureOverride(Size available)
    {
        int count = Zone?.Count ?? 0;
        if (count == 0) return new Size(0, 0);
        double width = double.IsInfinity(available.Width) ? count * (Cell + Gap) : available.Width;
        int perRow = _perRow = Math.Min(count, PerRow(width)), rows = (count + perRow - 1) / perRow;
        return new Size(perRow * (Cell + Gap) - Gap, rows * (Cell + Gap) - Gap);
    }

    private Rect CellRect(int k, int perRow) => new(k % perRow * (Cell + Gap), k / perRow * (Cell + Gap), Cell, Cell);

    protected override void OnRender(DrawingContext dc)
    {
        if (Zone is not { } zone) return;
        int perRow = _perRow;
        var leds = zone.Device.Leds;
        for (int k = 0; k < zone.Count; k++)
        {
            var c = zone.Device.ColorAt(zone.Start + k, leds);
            dc.DrawRoundedRectangle(new SolidColorBrush(c), k == _hover ? HoverPen : CellPen, CellRect(k, perRow), 4, 4);
        }
    }

    private int At(Point p)
    {
        if (Zone is not { } zone) return -1;
        int perRow = _perRow;
        int col = (int)(p.X / (Cell + Gap)), row = (int)(p.Y / (Cell + Gap));
        if (p.X < 0 || p.Y < 0 || col >= perRow) return -1;
        int k = row * perRow + col;
        return k < zone.Count ? k : -1;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        int k = At(e.GetPosition(this));
        if (k < 0 || Zone == null) return;
        CaptureMouse();
        _last = k;
        Zone.Device.Paint([Zone.Start + k]);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int k = At(e.GetPosition(this));
        if (IsMouseCaptured && Zone != null && k >= 0 && k != _last)
        {
            // A fast drag skips cells: paint the whole run between the last cell and this one.
            int from = Math.Min(_last < 0 ? k : _last, k), to = Math.Max(_last < 0 ? k : _last, k);
            Zone.Device.Paint(Enumerable.Range(Zone.Start + from, to - from + 1));
            _last = k;
        }
        if (k == _hover) return;
        _hover = k;
        ToolTip = k < 0 || Zone == null ? null
            : $"{Zone.Device.LedName(Zone.Start + k)}  ·  {ColorPicker.Hex(Zone.Device.ColorAt(Zone.Start + k, Zone.Device.Leds))}";
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        ReleaseMouseCapture();
        _last = -1;
    }

    /// <summary>The eyedropper.</summary>
    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        int k = At(e.GetPosition(this));
        if (k < 0 || Zone == null) return;
        Zone.Device.Rgb.PaintColor = ColorPicker.Hex(Zone.Device.ColorAt(Zone.Start + k, Zone.Device.Leds));
        e.Handled = true;
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        _hover = -1;
        InvalidateVisual();
    }
}
