using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Rog20Control;

/// <summary>
/// A compact colour picker (WPF has none): a saturation/value square for the current hue, a hue strip, a hex box
/// and swatches. <see cref="Value"/> is "#RRGGBB". Hue and saturation are kept separately from the value, so
/// dragging to black or white doesn't lose the hue.
/// </summary>
public partial class ColorPicker : UserControl
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(string), typeof(ColorPicker),
        new FrameworkPropertyMetadata("#FFFFFF", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((ColorPicker)d).FromValue()));

    public static readonly DependencyProperty BoxHeightProperty = DependencyProperty.Register(nameof(BoxHeight), typeof(double), typeof(ColorPicker),
        new PropertyMetadata(120.0));

    /// <summary>Colours that read well on the rig: white, the Edition 20 gold, ROG red, and the usual primaries.</summary>
    public static readonly string[] Presets = ["#FFFFFF", "#E5B544", "#FF2A1F", "#FF7A00", "#00FF00", "#00E5FF", "#0040FF", "#9B30FF", "#FF00A0"];

    private double _h, _s, _v = 1;
    private bool _pushing;

    public ColorPicker()
    {
        InitializeComponent();
        Swatches.ItemsSource = Presets;
        SvBox.SizeChanged += (_, _) => Place();
        HueBox.SizeChanged += (_, _) => Place();
        Loaded += (_, _) => FromValue();
    }

    public string Value { get => (string)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double BoxHeight { get => (double)GetValue(BoxHeightProperty); set => SetValue(BoxHeightProperty, value); }

    // ---------------------------------------------------------------- value <-> HSV
    private void FromValue()
    {
        if (_pushing || ParseHex(Value) is not { } c) { Place(); return; }
        var (h, s, v) = ToHsv(c);
        // Greys and black have no hue of their own: keep the one the strip shows.
        if (s > 0 && v > 0) _h = h;
        if (v > 0) _s = s;
        _v = v;
        Place();
    }

    private void Push()
    {
        _pushing = true;
        Value = Hex(FromHsv(_h, _s, _v));
        _pushing = false;
        Place();
    }

    private void Place()
    {
        HueFill.Fill = new SolidColorBrush(FromHsv(_h, 1, 1));
        double w = SvBox.ActualWidth - 2, h = SvBox.ActualHeight - 2;
        Canvas.SetLeft(SvKnob, _s * w - 7);
        Canvas.SetTop(SvKnob, (1 - _v) * h - 7);
        Canvas.SetLeft(HueKnob, _h / 360 * Math.Max(0, HueBox.ActualWidth - 6));
        var current = ParseHex(Value) ?? Colors.White;
        Preview.Background = new SolidColorBrush(current);
        if (!HexBox.IsKeyboardFocused) HexBox.Text = Hex(current);
    }

    // ---------------------------------------------------------------- mouse
    private void OnSvDown(object sender, MouseButtonEventArgs e)
    {
        SvBox.CaptureMouse();
        SvAt(e.GetPosition(SvBox));
    }

    private void OnSvMove(object sender, MouseEventArgs e)
    {
        if (SvBox.IsMouseCaptured) SvAt(e.GetPosition(SvBox));
    }

    private void SvAt(Point p)
    {
        _s = Math.Clamp(p.X / Math.Max(1, SvBox.ActualWidth - 2), 0, 1);
        _v = Math.Clamp(1 - p.Y / Math.Max(1, SvBox.ActualHeight - 2), 0, 1);
        Push();
    }

    private void OnHueDown(object sender, MouseButtonEventArgs e)
    {
        HueBox.CaptureMouse();
        HueAt(e.GetPosition(HueBox));
    }

    private void OnHueMove(object sender, MouseEventArgs e)
    {
        if (HueBox.IsMouseCaptured) HueAt(e.GetPosition(HueBox));
    }

    private void HueAt(Point p)
    {
        _h = Math.Clamp(p.X / Math.Max(1, HueBox.ActualWidth), 0, 1) * 359.9;
        if (_s == 0 || _v == 0) (_s, _v) = (1, 1); // picking a hue on white or black should show that hue
        Push();
    }

    private void OnUp(object sender, MouseButtonEventArgs e) => ((UIElement)sender).ReleaseMouseCapture();

    private void OnSwatch(object sender, RoutedEventArgs e) => Value = (string)((Button)sender).Tag;

    private void OnHexCommit(object sender, RoutedEventArgs e)
    {
        if (ParseHex(HexBox.Text) is { } c) Value = Hex(c);
        HexBox.Text = Hex(ParseHex(Value) ?? Colors.White);
    }

    private void OnHexKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        OnHexCommit(sender, e);
        Keyboard.ClearFocus();
    }

    // ---------------------------------------------------------------- helpers
    /// <summary>"#RRGGBB", "RRGGBB" or "#RGB"; null for anything else.</summary>
    public static Color? ParseHex(string? text)
    {
        text = text?.Trim().TrimStart('#');
        if (text is { Length: 3 }) text = string.Concat(text.Select(ch => $"{ch}{ch}"));
        if (text is not { Length: 6 } || !uint.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint rgb)) return null;
        return Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    }

    public static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    public static (double H, double S, double V) ToHsv(Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
        double h = d == 0 ? 0 : max == r ? 60 * ((g - b) / d % 6) : max == g ? 60 * ((b - r) / d + 2) : 60 * ((r - g) / d + 4);
        return (h < 0 ? h + 360 : h, max == 0 ? 0 : d / max, max);
    }

    public static Color FromHsv(double h, double s, double v)
    {
        double c = v * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = v - c;
        var (r, g, b) = (int)(h / 60) switch
        {
            0 => (c, x, 0.0), 1 => (x, c, 0.0), 2 => (0.0, c, x), 3 => (0.0, x, c), 4 => (x, 0.0, c), _ => (c, 0.0, x),
        };
        return Color.FromRgb((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
    }
}
