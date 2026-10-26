using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Rog20Monitor;

namespace Rog20Control;

/// <summary>
/// A fan curve as a chart: temperature 20-100 °C across, duty 0-100 % up. Points drag (kept between their
/// neighbours), a double-click adds one, a right-click removes one. The live sensor temperature is a dashed line
/// and the curve's current output a dot on it. Drawn with WPF so the text matches the rest of the app.
/// </summary>
public sealed class CurveChart : FrameworkElement
{
    public static readonly DependencyProperty CurveProperty = DependencyProperty.Register(nameof(Curve), typeof(FanCurveModel), typeof(CurveChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, (d, e) => ((CurveChart)d).OnCurve(e)));

    public FanCurveModel? Curve { get => (FanCurveModel?)GetValue(CurveProperty); set => SetValue(CurveProperty, value); }

    private const double TMin = 20, TMax = 100, PadL = 44, PadR = 14, PadT = 14, PadB = 30, HitRadius = 10;

    private static readonly Brush Grid = Res("Edge"), Axis = Res("EdgeStrong"), Label = Res("Faint"), Gold = Res("Gold"), Bg = Res("Surface"),
        Cool = Res("Cool"), Text = Res("Text");
    private static readonly Brush Fill = new LinearGradientBrush(Color.FromArgb(0x40, 0xE5, 0xB5, 0x44), Color.FromArgb(0x04, 0xE5, 0xB5, 0x44), 90);
    private static readonly Pen GridPen = new(Grid, 1), AxisPen = new(Axis, 1), LinePen = new(Gold, 2) { LineJoin = PenLineJoin.Round },
        PointPen = new(Bg, 2), LivePen = new(Cool, 1.2) { DashStyle = new DashStyle([4, 3], 0) };
    private static readonly Typeface Face = new(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Typeface Bold = new(Res<FontFamily>("Display"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

    private CurvePointModel? _drag, _hover;

    public CurveChart()
    {
        Focusable = false;
        ClipToBounds = true;
        Unloaded += (_, _) => { if (Curve != null) Curve.Redraw -= InvalidateVisual; };
        Loaded += (_, _) => { if (Curve != null) { Curve.Redraw -= InvalidateVisual; Curve.Redraw += InvalidateVisual; } };
    }

    private void OnCurve(DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is FanCurveModel old) old.Redraw -= InvalidateVisual;
        if (e.NewValue is FanCurveModel now) now.Redraw += InvalidateVisual;
        _drag = _hover = null;
    }

    // ---------------------------------------------------------------- mapping
    private Rect Plot => new(PadL, PadT, Math.Max(1, ActualWidth - PadL - PadR), Math.Max(1, ActualHeight - PadT - PadB));
    private double X(double t) => Plot.Left + (Math.Clamp(t, TMin, TMax) - TMin) / (TMax - TMin) * Plot.Width;
    private double Y(double p) => Plot.Bottom - Math.Clamp(p, 0, 100) / 100 * Plot.Height;
    private double T(double x) => TMin + (x - Plot.Left) / Plot.Width * (TMax - TMin);
    private double P(double y) => (Plot.Bottom - y) / Plot.Height * 100;

    // ---------------------------------------------------------------- drawing
    protected override void OnRender(DrawingContext dc)
    {
        var plot = Plot;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize)); // hit-testable everywhere, for double-click

        for (int p = 0; p <= 100; p += 20)
        {
            double y = Math.Round(Y(p)) + 0.5;
            dc.DrawLine(p == 0 ? AxisPen : GridPen, new Point(plot.Left, y), new Point(plot.Right, y));
            var label = Format($"{p}", Label, 11, dpi);
            dc.DrawText(label, new Point(plot.Left - 10 - label.Width, y - label.Height / 2));
        }
        for (int t = (int)TMin; t <= TMax; t += 10)
        {
            double x = Math.Round(X(t)) + 0.5;
            dc.DrawLine(t == TMin ? AxisPen : GridPen, new Point(x, plot.Top), new Point(x, plot.Bottom));
            var label = Format($"{t}°", Label, 11, dpi);
            dc.DrawText(label, new Point(x - label.Width / 2, plot.Bottom + 8));
        }

        if (Curve is not { } curve) return;
        var pts = curve.Curve.Points;

        // The curve, flat beyond its end points (as FanMath.Interp evaluates it), with a wash under it.
        var line = new StreamGeometry();
        var area = new StreamGeometry();
        var samples = new List<Point> { new(X(TMin), Y(FanMath.Interp(pts, TMin))) };
        samples.AddRange(pts.Where(p => p.T > TMin && p.T < TMax).Select(p => new Point(X(p.T), Y(p.P))));
        samples.Add(new Point(X(TMax), Y(FanMath.Interp(pts, TMax))));
        using (var g = line.Open())
        {
            g.BeginFigure(samples[0], false, false);
            g.PolyLineTo(samples.Skip(1).ToList(), true, true);
        }
        using (var g = area.Open())
        {
            g.BeginFigure(new Point(plot.Left, plot.Bottom), true, true);
            g.PolyLineTo(samples.Append(new Point(plot.Right, plot.Bottom)).ToList(), false, true);
        }
        dc.DrawGeometry(Fill, null, area);
        dc.DrawGeometry(null, LinePen, line);

        // Live: where the sensor is, and what the curve gives after hysteresis.
        if (curve.HasLive)
        {
            double x = X(curve.Temp);
            dc.DrawLine(LivePen, new Point(x, plot.Top), new Point(x, plot.Bottom));
            double used = float.IsNaN(curve.Used) ? curve.Temp : curve.Used;
            double output = float.IsNaN(curve.Output) ? FanMath.Interp(pts, used) : curve.Output;
            var dot = new Point(X(used), Y(output));
            dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(0x40, 0xF4, 0xF2, 0xEE)), null, dot, 10, 10);
            dc.DrawEllipse(Text, PointPen, dot, 5.5, 5.5);
            var tag = Format($"{curve.Temp:0.0} °C  →  {output:0} %", Cool, 12, dpi, Bold);
            double tx = x + 8 + tag.Width > plot.Right ? x - 8 - tag.Width : x + 8;
            dc.DrawText(tag, new Point(tx, plot.Top + 2));
        }

        foreach (var m in curve.Points)
        {
            var p = m.Point;
            bool outside = p.T < TMin || p.T > TMax;
            var c = new Point(X(p.T), Y(p.P));
            if (m == _drag || m == _hover) dc.DrawEllipse(Res("GoldWash2"), null, c, 12, 12);
            // Points off the chart (FanControl's 0 °C anchors) sit on its edge, hollow.
            dc.DrawEllipse(outside ? Bg : Gold, outside ? new Pen(Gold, 2) : PointPen, c, m == _drag ? 7 : 6, m == _drag ? 7 : 6);
        }

        if (_drag != null)
        {
            var tip = Format($"{_drag.Point.T:0} °C  ·  {_drag.Point.P:0} %", Text, 12, dpi, Bold);
            var c = new Point(X(_drag.Point.T), Y(_drag.Point.P));
            double tx = Math.Clamp(c.X - tip.Width / 2, plot.Left, plot.Right - tip.Width);
            double ty = c.Y - 34 < plot.Top ? c.Y + 16 : c.Y - 34;
            dc.DrawRoundedRectangle(Res("Surface3"), new Pen(Axis, 1), new Rect(tx - 8, ty - 3, tip.Width + 16, tip.Height + 6), 6, 6);
            dc.DrawText(tip, new Point(tx, ty));
        }
    }

    private static FormattedText Format(string s, Brush brush, double size, double dpi, Typeface? face = null) =>
        new(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face ?? Face, size, brush, dpi);

    // ---------------------------------------------------------------- mouse
    private CurvePointModel? HitTest(Point at) =>
        Curve?.Points.Select(m => (m, d: (new Point(X(m.Point.T), Y(m.Point.P)) - at).Length)).Where(x => x.d <= HitRadius)
            .OrderBy(x => x.d).Select(x => x.m).FirstOrDefault();

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (Curve is not { } curve) return;
        var at = e.GetPosition(this);
        if (e.ClickCount == 2 && HitTest(at) == null)
        {
            _drag = curve.AddPoint(Math.Clamp(T(at.X), TMin, TMax), P(at.Y));
            CaptureMouse();
        }
        else if (HitTest(at) is { } hit)
        {
            _drag = hit;
            CaptureMouse();
        }
        e.Handled = true;
        InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var at = e.GetPosition(this);
        if (_drag != null && Curve != null && IsMouseCaptured)
        {
            Curve.MovePoint(_drag, T(at.X), P(at.Y), clampToNeighbours: true);
            return;
        }
        var hover = HitTest(at);
        Cursor = hover != null ? Cursors.Hand : Cursors.Cross;
        ToolTip = hover == null ? "Double-click to add a point" : "Drag to move · right-click to remove";
        if (hover == _hover) return;
        _hover = hover;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        _drag = null;
        ReleaseMouseCapture();
        InvalidateVisual();
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        if (Curve != null && HitTest(e.GetPosition(this)) is { } hit)
        {
            Curve.RemovePoint(hit);
            _hover = null;
            e.Handled = true;
        }
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        _hover = null;
        InvalidateVisual();
    }

    private static Brush Res(string key) => Res<Brush>(key);
    private static T2 Res<T2>(string key) => (T2)Application.Current.FindResource(key);
}
