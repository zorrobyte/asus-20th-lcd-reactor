using SkiaSharp;

namespace Rog20Monitor;

/// <summary>Edition 20 palette (black and gold) and drawing helpers shared by all panels.</summary>
public static class Gfx
{
    public static readonly SKColor Bg = new(0x06, 0x06, 0x09);
    public static readonly SKColor CardFill = new(0x10, 0x10, 0x16);
    public static readonly SKColor CardEdge = new(0x26, 0x24, 0x2E);
    public static readonly SKColor Gold = new(0xE5, 0xB5, 0x44);
    public static readonly SKColor GoldDim = new(0x6B, 0x55, 0x22);
    public static readonly SKColor Text = new(0xF4, 0xF2, 0xEE);
    public static readonly SKColor Dim = new(0x8C, 0x8A, 0x96);
    public static readonly SKColor Track = new(0x22, 0x21, 0x2A);
    public static readonly SKColor Cool = new(0x3F, 0xC1, 0xFF);
    public static readonly SKColor Hot = new(0xFF, 0x3B, 0x30);

    private static readonly SKTypeface Bold = Face("BarlowSemiCondensed-Bold.ttf");
    private static readonly SKTypeface Semi = Face("BarlowSemiCondensed-SemiBold.ttf");

    /// <summary>Loads a font bundled in this assembly, so Windows and the screens draw identical text.</summary>
    private static SKTypeface Face(string file)
    {
        using var stream = typeof(Gfx).Assembly.GetManifestResourceStream("Fonts." + file)
                           ?? throw new InvalidOperationException($"font resource {file} missing");
        return SKTypeface.FromStream(stream) ?? SKTypeface.Default;
    }

    /// <summary>Cool below <paramref name="lo"/>, gold around <paramref name="mid"/>, red at <paramref name="hi"/>.</summary>
    /// <summary>
    /// The DIMM temperature scale everywhere: JEDEC DDR5's normal operating limit is 85 °C (refresh doubles above
    /// it, up to 95 °C extended), so a DIMM is cool up to 45 °C, gold ("warm") at 70 °C and red only at the 85 °C
    /// limit. This rig's RAM is stress-tested stable at 75 °C. (The modules' SPD sensors raise a "high" event at 55 °C;
    /// that's an alert threshold, not a limit, and once made 59 °C look red.)
    /// </summary>
    public const float DimmCool = 45, DimmWarm = 70, DimmLimit = 85, DimmExtended = 95;

    public static SKColor DimmHeat(float v) => Heat(v, DimmCool, DimmWarm, DimmLimit);

    public static SKColor Heat(float v, float lo, float mid, float hi)
    {
        if (float.IsNaN(v)) return Dim;
        if (v <= mid) return Lerp(Cool, Gold, Math.Clamp((v - lo) / (mid - lo), 0, 1));
        return Lerp(Gold, Hot, Math.Clamp((v - mid) / (hi - mid), 0, 1));
    }

    public static SKColor Lerp(SKColor a, SKColor b, float t) => new(
        (byte)(a.Red + (b.Red - a.Red) * t),
        (byte)(a.Green + (b.Green - a.Green) * t),
        (byte)(a.Blue + (b.Blue - a.Blue) * t));

    public static void Background(SKCanvas c, int w, int h)
    {
        c.Clear(Bg);
        using var glow = new SKPaint
        {
            Shader = SKShader.CreateRadialGradient(new SKPoint(w * 0.15f, -h * 0.1f), w * 0.7f,
                [Gold.WithAlpha(38), SKColors.Transparent], SKShaderTileMode.Clamp),
        };
        c.DrawRect(0, 0, w, h, glow);
        // Faint diagonal streaks, a nod to the Edition 20 artwork.
        using var streak = new SKPaint { Color = Gold.WithAlpha(10), StrokeWidth = 3, IsAntialias = true };
        for (int x = -h; x < w; x += 90) c.DrawLine(x, h, x + h, 0, streak);
    }

    public static void Card(SKCanvas c, SKRect r, string? title = null)
    {
        using var fill = new SKPaint { Color = CardFill.WithAlpha(225), IsAntialias = true };
        using var edge = new SKPaint { Color = CardEdge, IsStroke = true, StrokeWidth = 3, IsAntialias = true };
        c.DrawRoundRect(r, 28, 28, fill);
        c.DrawRoundRect(r, 28, 28, edge);
        if (title != null)
        {
            using var accent = new SKPaint { Color = Gold, IsAntialias = true };
            c.DrawRoundRect(new SKRect(r.Left + 36, r.Top + 40, r.Left + 46, r.Top + 92), 4, 4, accent);
            Label(c, title, r.Left + 64, r.Top + 88, 54, Gold);
        }
    }

    /// <summary>Width <see cref="Label"/> would draw <paramref name="text"/> at.</summary>
    public static float TextWidth(string text, float size, bool bold = false)
    {
        using var font = new SKFont(bold ? Bold : Semi, size);
        return font.MeasureText(text);
    }

    public static float Label(SKCanvas c, string text, float x, float y, float size, SKColor color,
        SKTextAlign align = SKTextAlign.Left, bool bold = false)
    {
        using var font = new SKFont(bold ? Bold : Semi, size) { Edging = SKFontEdging.SubpixelAntialias };
        using var paint = new SKPaint { Color = color, IsAntialias = true };
        c.DrawText(text, x, y, align, font, paint);
        return font.MeasureText(text);
    }

    /// <summary>Big number with a smaller unit after it, e.g. "56" + "°C". Returns the total width.</summary>
    public static float Value(SKCanvas c, string number, string unit, float x, float y, float size, SKColor color,
        SKTextAlign align = SKTextAlign.Left)
    {
        using var big = new SKFont(Bold, size);
        using var small = new SKFont(Semi, size * 0.38f);
        float wNum = big.MeasureText(number), wUnit = small.MeasureText(unit), gap = size * 0.06f;
        float total = wNum + gap + wUnit;
        float left = align switch { SKTextAlign.Center => x - total / 2, SKTextAlign.Right => x - total, _ => x };
        using var pNum = new SKPaint { Color = color, IsAntialias = true };
        using var pUnit = new SKPaint { Color = Dim, IsAntialias = true };
        c.DrawText(number, left, y, SKTextAlign.Left, big, pNum);
        c.DrawText(unit, left + wNum + gap, y, SKTextAlign.Left, small, pUnit);
        return total;
    }

    /// <summary>270° gauge arc; <paramref name="frac"/> in 0..1.</summary>
    public static void Gauge(SKCanvas c, SKPoint center, float radius, float stroke, float frac, SKColor color)
    {
        var rect = new SKRect(center.X - radius, center.Y - radius, center.X + radius, center.Y + radius);
        using var track = new SKPaint { Color = Track, IsStroke = true, StrokeWidth = stroke, StrokeCap = SKStrokeCap.Round, IsAntialias = true };
        c.DrawArc(rect, 135, 270, false, track);
        if (frac <= 0.001f) return;
        using var glow = new SKPaint
        {
            Color = color.WithAlpha(90), IsStroke = true, StrokeWidth = stroke * 1.8f, StrokeCap = SKStrokeCap.Round,
            IsAntialias = true, MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, stroke * 0.6f),
        };
        using var arc = new SKPaint { Color = color, IsStroke = true, StrokeWidth = stroke, StrokeCap = SKStrokeCap.Round, IsAntialias = true };
        float sweep = 270 * Math.Clamp(frac, 0, 1);
        c.DrawArc(rect, 135, sweep, false, glow);
        c.DrawArc(rect, 135, sweep, false, arc);
    }

    public static void Bar(SKCanvas c, SKRect r, float frac, SKColor color)
    {
        float rad = r.Height / 2;
        using var track = new SKPaint { Color = Track, IsAntialias = true };
        c.DrawRoundRect(r, rad, rad, track);
        frac = Math.Clamp(float.IsNaN(frac) ? 0 : frac, 0, 1);
        if (frac <= 0) return;
        var fill = new SKRect(r.Left, r.Top, r.Left + Math.Max(r.Height, r.Width * frac), r.Bottom);
        using var p = new SKPaint
        {
            IsAntialias = true,
            Shader = SKShader.CreateLinearGradient(new SKPoint(r.Left, 0), new SKPoint(r.Right, 0),
                [color.WithAlpha(150), color], SKShaderTileMode.Clamp),
        };
        c.DrawRoundRect(fill, rad, rad, p);
    }

    /// <summary>Filled line graph of <paramref name="values"/> scaled to 0..<paramref name="max"/>.</summary>
    /// Samples before the first valid value (history not filled yet) are skipped.
    public static void Spark(SKCanvas c, SKRect r, float[] values, float max, SKColor color)
    {
        int first = Array.FindIndex(values, v => !float.IsNaN(v));
        if (first < 0 || values.Length - first < 2) return;
        float dx = r.Width / (values.Length - 1);
        var line = new SKPathBuilder();
        var fillShape = new SKPathBuilder();
        fillShape.MoveTo(r.Left + first * dx, r.Bottom);
        for (int i = first; i < values.Length; i++)
        {
            float v = float.IsNaN(values[i]) ? 0 : Math.Clamp(values[i] / max, 0, 1);
            var pt = new SKPoint(r.Left + i * dx, r.Bottom - v * r.Height);
            if (i == first) line.MoveTo(pt); else line.LineTo(pt);
            fillShape.LineTo(pt);
        }
        fillShape.LineTo(r.Right, r.Bottom);
        fillShape.Close();
        using var path = line.Detach();
        using var area = fillShape.Detach();
        using var fill = new SKPaint
        {
            IsAntialias = true,
            Shader = SKShader.CreateLinearGradient(new SKPoint(0, r.Top), new SKPoint(0, r.Bottom),
                [color.WithAlpha(110), color.WithAlpha(0)], SKShaderTileMode.Clamp),
        };
        using var stroke = new SKPaint { Color = color, IsStroke = true, StrokeWidth = 6, IsAntialias = true, StrokeJoin = SKStrokeJoin.Round };
        c.DrawPath(area, fill);
        c.DrawPath(path, stroke);
    }

    public static string F0(float v) => float.IsNaN(v) ? "--" : MathF.Round(v).ToString("0");
    public static string F1(float v) => float.IsNaN(v) ? "--" : v.ToString("0.0");

    /// <summary>Bytes/s as a short value + unit pair.</summary>
    public static (string, string) Rate(float bps)
    {
        if (float.IsNaN(bps)) return ("--", "B/s");
        if (bps >= 1e9f) return ((bps / 1e9f).ToString("0.0"), "GB/s");
        if (bps >= 1e6f) return ((bps / 1e6f).ToString(bps >= 1e8f ? "0" : "0.0"), "MB/s");
        if (bps >= 1e3f) return ((bps / 1e3f).ToString("0"), "KB/s");
        return (bps.ToString("0"), "B/s");
    }
}
