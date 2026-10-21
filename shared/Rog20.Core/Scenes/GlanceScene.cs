using System.Diagnostics;
using SkiaSharp;
using static Rog20Monitor.Gfx;

namespace Rog20Monitor;

/// <summary>
/// Radical minimalism for reading across the room: CPU and GPU temperature and load plus the time, in huge
/// type on pure black. The only graphics are thin heat-coloured accents (the degree ring and a load hairline),
/// so very few pixels are lit, and the whole layout drifts a few pixels over minutes to spare the OLEDs.
/// </summary>
public sealed class GlanceScene : IScene
{
    private const int W = Panels.W, H = Panels.H;

    // Slow Lissajous drift of the whole layout (burn-in protection): a few pixels over several minutes.
    private const float DriftX = 18, DriftY = 12;
    private static readonly Stopwatch Clock = Stopwatch.StartNew();

    private static readonly SKTypeface BoldFace = Face("BarlowSemiCondensed-Bold.ttf");
    private static readonly SKTypeface SemiFace = Face("BarlowSemiCondensed-SemiBold.ttf");

    public string Id => "glance";
    public string Name => "Glance";
    public string Description => "Just the numbers that matter, readable from across the room: CPU and GPU temperature and load and the time, in huge type with thin heat-coloured accents on black.";
    public SceneTargets Targets => SceneTargets.Both;
    public int Order => 47;

    public void DrawGpu(SKCanvas c, DashboardState st)
    {
        c.Save();
        Drift(c);
        var now = SceneClock.Now;
        Tracked(c, now.ToString("HH:mm"), W / 2f, 196, 150, Text.WithAlpha(215), BoldFace, 6);
        Pair(c, st, top: 240, scale: 1.04f, "gpu-");
        c.Restore();
    }

    public void DrawAio(SKCanvas c, DashboardState st)
    {
        c.Save();
        Drift(c);
        var now = SceneClock.Now;

        // Top screen: a watch face. The time, the weekday and date in gold.
        Tracked(c, now.ToString("HH:mm"), W / 2f, 690, 520, Text, BoldFace, 10);
        Tracked(c, now.ToString("dddd  d MMMM").ToUpperInvariant(), W / 2f, 880, 72, Gold, SemiFace, 14);

        // Bottom screen: the two temperatures and loads.
        c.Translate(0, H);
        Pair(c, st, top: 90, scale: 1.2f, "aio-");
        c.Restore();
    }

    /// <summary>CPU on the left, GPU on the right, each a column starting at <paramref name="top"/>.</summary>
    private static void Pair(SKCanvas c, DashboardState st, float top, float scale, string key)
    {
        var s = st.Now;
        Column(c, st, key + "cpu", "CPU", s.CpuTemp, s.CpuLoad, Heat(s.CpuTemp, 35, 70, 90), W * 0.27f, top, scale);
        Column(c, st, key + "gpu", "GPU", s.GpuTemp, s.GpuLoad, Heat(s.GpuTemp, 35, 65, 85), W * 0.73f, top, scale);

        // A hairline divider between the columns, barely there.
        using var div = new SKPaint { Color = Track, StrokeWidth = 4, IsAntialias = true };
        c.DrawLine(W / 2f, top + 150 * scale, W / 2f, top + 690 * scale, div);
    }

    private static void Column(SKCanvas c, DashboardState st, string key, string label, float temp, float load,
        SKColor heat, float cx, float top, float scale)
    {
        // Label, tracked out in gold.
        Tracked(c, label, cx, top + 70 * scale, 64 * scale, Gold, SemiFace, 18 * scale);

        // Temperature: huge numerals with a heat-coloured degree ring.
        float size = 440 * scale;
        Temperature(c, F0(temp), cx, top + 470 * scale, size, heat);

        // Load hairline: track plus a heat-coloured fill whose length is the load.
        float half = 280 * scale, y = top + 560 * scale;
        float frac = st.Ease(key, float.IsNaN(load) ? 0 : load / 100f);
        using (var p = new SKPaint { IsAntialias = true, StrokeWidth = 8, StrokeCap = SKStrokeCap.Round })
        {
            p.Color = Track;
            c.DrawLine(cx - half, y, cx + half, y, p);
            if (frac > 0.005f)
            {
                p.Color = heat;
                c.DrawLine(cx - half, y, cx - half + 2 * half * Math.Clamp(frac, 0, 1), y, p);
            }
        }

        // Load number.
        // Load number, centred on the axis like the temperature, with the "%" hanging off to the right.
        string num = F0(load);
        float lsize = 140 * scale, baseline = top + 720 * scale;
        using var big = new SKFont(BoldFace, lsize) { Edging = SKFontEdging.Antialias };
        using var small = new SKFont(SemiFace, lsize * 0.38f) { Edging = SKFontEdging.Antialias };
        float wNum = big.MeasureText(num);
        using var pNum = new SKPaint { Color = Text.WithAlpha(200), IsAntialias = true };
        using var pUnit = new SKPaint { Color = Dim, IsAntialias = true };
        c.DrawText(num, cx - wNum / 2, baseline, SKTextAlign.Left, big, pNum);
        c.DrawText("%", cx + wNum / 2 + lsize * 0.06f, baseline, SKTextAlign.Left, small, pUnit);
    }

    private static void Temperature(SKCanvas c, string number, float cx, float baseline, float size, SKColor heat)
    {
        using var font = new SKFont(BoldFace, size) { Edging = SKFontEdging.Antialias };
        float wNum = font.MeasureText(number);
        float cap = font.Metrics.CapHeight;
        float r = size * 0.075f, stroke = size * 0.028f, gap = size * 0.05f;
        // The numerals sit on the column axis; the ring hangs off to the right like a superscript.
        float left = cx - wNum / 2;
        using var paint = new SKPaint { Color = Text, IsAntialias = true };
        c.DrawText(number, left, baseline, SKTextAlign.Left, font, paint);
        using var ring = new SKPaint { Color = heat, IsAntialias = true, IsStroke = true, StrokeWidth = stroke };
        c.DrawCircle(left + wNum + gap + r, baseline - cap + r, r - stroke / 2, ring);
    }

    /// <summary>Centered text with extra letter spacing (tracking).</summary>
    private static void Tracked(SKCanvas c, string text, float cx, float baseline, float size, SKColor color,
        SKTypeface face, float tracking)
    {
        using var font = new SKFont(face, size) { Edging = SKFontEdging.Antialias };
        using var paint = new SKPaint { Color = color, IsAntialias = true };
        Span<float> widths = stackalloc float[text.Length];
        float total = 0;
        for (int i = 0; i < text.Length; i++)
        {
            widths[i] = font.MeasureText(text.AsSpan(i, 1));
            total += widths[i];
        }
        total += tracking * (text.Length - 1);
        float x = cx - total / 2;
        for (int i = 0; i < text.Length; i++)
        {
            c.DrawText(text.Substring(i, 1), x, baseline, SKTextAlign.Left, font, paint);
            x += widths[i] + tracking;
        }
    }

    private static void Drift(SKCanvas c)
    {
        double t = Clock.Elapsed.TotalSeconds;
        float dx = DriftX * (float)Math.Sin(t * Math.Tau / 247.0);
        float dy = DriftY * (float)Math.Sin(t * Math.Tau / 331.0 + 1.3);
        c.Translate(dx, dy);
    }

    private static SKTypeface Face(string file)
    {
        using var stream = typeof(Gfx).Assembly.GetManifestResourceStream("Fonts." + file);
        return stream == null ? SKTypeface.Default : SKTypeface.FromStream(stream) ?? SKTypeface.Default;
    }
}
