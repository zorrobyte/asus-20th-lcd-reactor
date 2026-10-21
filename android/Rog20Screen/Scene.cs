using SkiaSharp;

namespace Rog20Screen;

/// <summary>Representative dashboard test scene: bezel rings/ticks, big number, blurred glows, data text.</summary>
public sealed class Scene : IDisposable
{
    private static readonly SKColor Gold = new(0xD4, 0xAF, 0x37);
    private static readonly SKColor GoldDim = new(0xD4, 0xAF, 0x37, 0x60);

    private readonly SKPaint _hair = new() { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1f, Color = Gold };
    private readonly SKPaint _tick = new() { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2f, Color = Gold, StrokeCap = SKStrokeCap.Round };
    private readonly SKPaint _fill = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPaint _glow = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPaint _text = new() { IsAntialias = true, Color = SKColors.White };
    private readonly SKMaskFilter _blurBig = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 60f);
    private readonly SKMaskFilter _blurMid = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 24f);
    private readonly SKFont _bigFont;
    private readonly SKFont _midFont;
    private readonly SKFont _smallFont;
    public string TypefaceName { get; }

    public bool Blur { get; set; } = true;
    public string Role { get; set; } = "gpu";
    public string ViewKind { get; set; } = "gl";

    public Scene()
    {
        var bold = SKTypeface.FromFamilyName("sans-serif", SKFontStyle.Bold) ?? SKTypeface.Default;
        var reg = SKTypeface.FromFamilyName("sans-serif-condensed", SKFontStyle.Normal) ?? SKTypeface.Default;
        TypefaceName = $"{bold.FamilyName} / {reg.FamilyName}";
        _bigFont = new SKFont(bold, 300f) { Edging = SKFontEdging.Antialias, Subpixel = true };
        _midFont = new SKFont(reg, 56f) { Edging = SKFontEdging.Antialias };
        _smallFont = new SKFont(reg, 30f) { Edging = SKFontEdging.Antialias };
    }

    public void Draw(SKCanvas c, int w, int h, double t, Telemetry? data, bool connected, string stats)
    {
        c.Clear(new SKColor(0x05, 0x05, 0x08));

        // --- blurred glows (the expensive bit) ---
        _glow.MaskFilter = Blur ? _blurBig : null;
        for (int i = 0; i < 3; i++)
        {
            double a = t * (0.3 + 0.17 * i) + i * 2.1;
            float gx = w * 0.5f + (float)Math.Cos(a) * w * 0.32f;
            float gy = h * 0.5f + (float)Math.Sin(a * 1.3) * h * 0.30f;
            _glow.Color = i switch { 0 => new SKColor(0xFF, 0x30, 0x10, 0x90), 1 => new SKColor(0x20, 0x80, 0xFF, 0x80), _ => new SKColor(0xD4, 0xAF, 0x37, 0x70) };
            c.DrawCircle(gx, gy, 170f, _glow);
        }

        // --- watch bezel: rings + rotating ticks, left side ---
        float cx = h * 0.55f, cy = h * 0.5f, R = h * 0.44f;
        c.DrawCircle(cx, cy, R, _hair);
        c.DrawCircle(cx, cy, R * 0.92f, _hair);
        c.DrawCircle(cx, cy, R * 0.70f, _hair);
        c.Save();
        c.RotateDegrees((float)(t * 12.0 % 360.0), cx, cy);
        for (int i = 0; i < 120; i++)
        {
            float len = i % 10 == 0 ? 34f : (i % 5 == 0 ? 20f : 10f);
            _tick.StrokeWidth = i % 10 == 0 ? 3f : 1.25f;
            float ang = i * MathF.PI * 2 / 120f;
            float sx = MathF.Cos(ang), sy = MathF.Sin(ang);
            c.DrawLine(cx + sx * (R * 0.92f), cy + sy * (R * 0.92f), cx + sx * (R * 0.92f - len), cy + sy * (R * 0.92f - len), _tick);
        }
        c.Restore();
        // counter-rotating inner ring of dots
        c.Save();
        c.RotateDegrees((float)(-t * 30.0 % 360.0), cx, cy);
        _fill.Color = GoldDim;
        for (int i = 0; i < 60; i++)
        {
            float ang = i * MathF.PI * 2 / 60f;
            c.DrawCircle(cx + MathF.Cos(ang) * R * 0.62f, cy + MathF.Sin(ang) * R * 0.62f, i % 5 == 0 ? 4f : 2f, _fill);
        }
        c.Restore();
        // sweeping arc
        _tick.StrokeWidth = 6f;
        float sweep = (float)((Math.Sin(t * 0.7) * 0.5 + 0.5) * 300.0);
        c.DrawArc(new SKRect(cx - R * 0.80f, cy - R * 0.80f, cx + R * 0.80f, cy + R * 0.80f), 120f, sweep, false, _tick);
        _tick.StrokeWidth = 2f;

        // --- big moving number ---
        double cpu = data != null && !double.IsNaN(data.CpuTemp) ? data.CpuTemp : 50 + 30 * Math.Sin(t * 0.5);
        string big = cpu.ToString("0.0");
        _text.Color = SKColors.White;
        c.DrawText(big, cx, cy + 100f, SKTextAlign.Center, _bigFont, _text);
        _text.Color = Gold;
        c.DrawText("CPU °C", cx, cy + 170f, SKTextAlign.Center, _smallFont, _text);

        // --- right column: role, data, stats ---
        float rx = w * 0.56f;
        _text.Color = Gold;
        c.DrawText($"ROLE: {Role.ToUpperInvariant()}", rx, 140f, SKTextAlign.Left, _midFont, _text);
        _text.Color = SKColors.White;
        string txt = data?.Text is { Length: > 0 } s ? s : "(no data yet)";
        c.DrawText(txt, rx, 240f, SKTextAlign.Left, _midFont, _text);
        _text.Color = connected ? new SKColor(0x40, 0xFF, 0x80) : new SKColor(0xFF, 0x60, 0x40);
        string link = data == null ? "link: waiting on 127.0.0.1:47020" :
            $"link: {(connected ? "up" : "down")}  lines={data.Lines}  t={data.T:0.00}  age={(Environment.TickCount64 - data.ReceivedTicks)}ms";
        c.DrawText(link, rx, 310f, SKTextAlign.Left, _smallFont, _text);
        _text.Color = new SKColor(0xB0, 0xB0, 0xB0);
        c.DrawText($"view={ViewKind}  blur={(Blur ? "on" : "off")}  {w}x{h}", rx, 380f, SKTextAlign.Left, _smallFont, _text);
        c.DrawText(stats, rx, 425f, SKTextAlign.Left, _smallFont, _text);

        // horizontal scrolling bar graph to add per-frame geometry
        _fill.Color = new SKColor(0xD4, 0xAF, 0x37, 0xA0);
        for (int i = 0; i < 48; i++)
        {
            float v = (float)(0.5 + 0.5 * Math.Sin(t * 2 + i * 0.35));
            float bx = rx + i * 20f;
            c.DrawRect(bx, h - 120f - v * 300f, 14f, v * 300f, _fill);
        }
        c.DrawLine(rx, h - 120f, rx + 48 * 20f, h - 120f, _hair);
    }

    public void Dispose()
    {
        _hair.Dispose(); _tick.Dispose(); _fill.Dispose(); _glow.Dispose(); _text.Dispose();
        _blurBig.Dispose(); _blurMid.Dispose(); _bigFont.Dispose(); _midFont.Dispose(); _smallFont.Dispose();
    }
}
