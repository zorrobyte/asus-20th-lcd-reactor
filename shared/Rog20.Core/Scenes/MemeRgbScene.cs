using SkiaSharp;
using static Rog20Monitor.Gfx;

namespace Rog20Monitor;

/// <summary>
/// Meme: the sacred law of PC gaming, "RGB = more FPS", presented as a perfectly serious performance dashboard.
/// GPU load drives an "RGB intensity": the light strips flow faster, brighter and more saturated as the card works,
/// and at idle collapse to a single breathing gold glow (RGB off, -0 FPS). The intensity is converted into a
/// fake FPS bonus (a share of the real frame rate while gaming, +1 FPS per 10 % load otherwise) and shown in a
/// benchmark table whose axis very much does not start at zero. The real load, temperature, power and FPS are
/// shown, unaltered, alongside (GPU panel only).
/// </summary>
public sealed class MemeRgbScene : IScene
{
    private const int W = Panels.W, H = Panels.H;

    /// <summary>Length of one rainbow cycle along a strip, in layout px.</summary>
    private const float Period = 1100;

    public string Id => "meme-rgb";
    public string Name => "RGB = More FPS";
    public string Description => "The sacred law of PC gaming, taken seriously: GPU load drives flowing rainbow lighting, which produces a scientifically dubious FPS bonus in a benchmark table with a very dramatic axis. Real load, temperature and FPS included.";
    public SceneTargets Targets => SceneTargets.Gpu;
    public int Order => 98;

    // GPU panel only, so one set of animation state is enough.
    private readonly AnimClock _clock = new();
    private bool _primed;
    private float _intensity, _phase, _spin;

    private readonly SKColor[] _stops = new SKColor[8];

    public void DrawGpu(SKCanvas c, DashboardState st)
    {
        var s = st.Now;
        _clock.Tick();
        float dt = _clock.Dt, t = _clock.Time;

        float load = float.IsNaN(s.GpuLoad) ? 0 : Math.Clamp(s.GpuLoad / 100, 0, 1);        if (!_primed) { _intensity = load; _primed = true; }
        _intensity += (load - _intensity) * (1 - MathF.Exp(-dt * 2.5f));
        float k = _intensity;
        // How much of the rainbow survives: none at idle (gold only), all of it from ~30 % load.
        float mix = Smooth((k - 0.08f) / 0.22f);
        _phase = (_phase + dt * (50 + 650 * k)) % Period;
        _spin = (_spin + dt * (20 + 220 * k)) % 360;
        float breath = 0.5f + 0.5f * MathF.Sin(t * MathF.Tau / 4.5f);
        BuildStops(k, mix, breath);

        var game = st.Game;
        bool gaming = game != null && !float.IsNaN(game.Fps) && game.Fps > 0;
        float fps = gaming ? game!.Fps : float.NaN;
        int bonus = gaming ? (int)MathF.Round(fps * 0.09f * k) : (int)MathF.Round(k * 10);

        Background(c, W, H);
        Header(c, mix);
        Strip(c, new SKRect(48, 128, W - 48, 140), mix);

        Hero(c, new SKRect(48, 172, 1000, 700), gaming, fps, bonus, game?.Name, k, mix);
        Bench(c, new SKRect(1032, 172, 2192, 700), gaming, fps, bonus, mix);
        Meter(c, new SKRect(48, 732, 1100, 1030), k, mix, t);
        Telemetry(c, new SKRect(1132, 732, 2192, 1030), s, fps);
    }

    private static float Smooth(float x)
    {
        x = Math.Clamp(x, 0, 1);
        return x * x * (3 - 2 * x);
    }

    // ---------------------------------------------------------------- colour

    /// <summary>Rainbow stops for this frame: hue cycle, saturated and bright with load, all gold at idle.</summary>
    private void BuildStops(float k, float mix, float breath)
    {
        var gold = Lerp(GoldDim, Gold, 0.35f + 0.65f * breath);
        float sat = 55 + 45 * k, val = 60 + 40 * k;
        for (int i = 0; i < _stops.Length; i++)
            _stops[i] = Lerp(gold, SKColor.FromHsv(i * 360f / (_stops.Length - 1) % 360, sat, val), mix);
    }

    /// <summary>One repeating rainbow cycle along x, shifted by the flow phase.</summary>
    private SKShader Flow(float y, float offset = 0)
    {
        float x0 = _phase + offset;
        return SKShader.CreateLinearGradient(new SKPoint(x0, y), new SKPoint(x0 + Period, y + Period * 0.18f), _stops, null, SKShaderTileMode.Repeat);
    }

    /// <summary>The same colours wrapped around a point, rotating.</summary>
    private SKShader Sweep(SKPoint center) =>
        SKShader.CreateSweepGradient(center, _stops, null, SKShaderTileMode.Clamp, 0, 360,
            SKMatrix.CreateRotationDegrees(_spin, center.X, center.Y));

    /// <summary>Text painted with <paramref name="shader"/> instead of a flat colour.</summary>
    private static void ShadedText(SKCanvas c, SKShader shader, Action<SKCanvas> draw, SKRect bounds)
    {
        c.SaveLayer(bounds, null);
        draw(c);
        using var p = new SKPaint { Shader = shader, BlendMode = SKBlendMode.SrcIn };
        c.DrawRect(bounds, p);
        c.Restore();
    }

    private void Strip(SKCanvas c, SKRect r, float mix)
    {
        using var shader = Flow(r.MidY);
        using var glow = new SKPaint
        {
            Shader = shader, IsAntialias = true, Color = SKColors.White.WithAlpha((byte)(70 + 80 * mix)),
            MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 14),
        };
        using var core = new SKPaint { Shader = shader, IsAntialias = true };
        c.DrawRoundRect(r, r.Height / 2, r.Height / 2, glow);
        c.DrawRoundRect(r, r.Height / 2, r.Height / 2, core);
    }

    // ---------------------------------------------------------------- layout

    private void Header(SKCanvas c, float mix)
    {
        const float y = 100;
        using var shader = Flow(y);
        float wRgb = 0;
        ShadedText(c, shader, cv => wRgb = Label(cv, "RGB", 60, y, 76, SKColors.White, bold: true), new SKRect(40, 20, 260, 120));
        float w = Label(c, "= MORE FPS", 60 + wRgb + 22, y, 76, Gold, bold: true);
        Label(c, "PERFORMANCE LIGHTING TELEMETRY", 60 + wRgb + 22 + w + 40, y, 46, Dim);
        Label(c, SceneClock.Now.ToString("HH:mm"), W - 60, y, 72, Text, SKTextAlign.Right, bold: true);
    }

    private void Hero(SKCanvas c, SKRect r, bool gaming, float fps, int bonus, string? name, float k, float mix)
    {
        Card(c, r, gaming ? "FRAME RATE · RGB-ASSISTED" : "RGB FPS BONUS");
        RainbowEdge(c, r, k);
        float cx = r.MidX;
        if (gaming)
        {
            Value(c, F0(fps), "FPS", cx, r.Top + 340, 250, Text, SKTextAlign.Center);
            using var sh = Flow(r.Top + 430, 300);
            ShadedText(c, sh, cv => Label(cv, $"(+{bonus} FROM RGB)", cx, r.Top + 440, 84, SKColors.White, SKTextAlign.Center, bold: true),
                new SKRect(r.Left, r.Top + 360, r.Right, r.Top + 465));
            string game = string.IsNullOrWhiteSpace(name) ? "IN GAME" : "IN " + name.ToUpperInvariant();
            if (game.Length > 30) game = game[..29] + "…";
            Label(c, game, cx, r.Bottom - 40, 46, Dim, SKTextAlign.Center);
        }
        else
        {
            using var sh = Flow(r.Top + 300, 300);
            ShadedText(c, sh, cv => Value(cv, $"+{bonus}", "FPS", cx, r.Top + 340, 250, SKColors.White, SKTextAlign.Center),
                new SKRect(r.Left, r.Top + 120, r.Right, r.Top + 370));
            Label(c, mix < 0.05f ? "RGB IN STANDBY  ·  -0 FPS" : "FROM RGB ALONE", cx, r.Top + 435, 72, mix < 0.05f ? Gold : Text,
                SKTextAlign.Center, bold: true);
            Label(c, "NO GAME RUNNING · BONUS BANKED FOR LATER", cx, r.Bottom - 40, 46, Dim, SKTextAlign.Center);
        }
    }

    /// <summary>A rotating rainbow outline on the hero card; a calm gold one at idle.</summary>
    private void RainbowEdge(SKCanvas c, SKRect r, float k)
    {
        var rr = new SKRect(r.Left + 3, r.Top + 3, r.Right - 3, r.Bottom - 3);
        using var shader = Sweep(new SKPoint(r.MidX, r.MidY));
        using var glow = new SKPaint
        {
            Shader = shader, IsStroke = true, StrokeWidth = 14, IsAntialias = true, Color = SKColors.White.WithAlpha((byte)(60 + 110 * k)),
            MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 10 + 12 * k),
        };
        using var line = new SKPaint { Shader = shader, IsStroke = true, StrokeWidth = 6, IsAntialias = true };
        c.DrawRoundRect(rr, 26, 26, glow);
        c.DrawRoundRect(rr, 26, 26, line);
    }

    private void Bench(SKCanvas c, SKRect r, bool gaming, float fps, int bonus, float mix)
    {
        Card(c, r, gaming ? "BENCHMARK RESULTS" : "PROJECTED GAINS");
        Label(c, "VERIFIED BY VIBES", r.Right - 48, r.Top + 88, 44, Dim, SKTextAlign.Right);

        float on = gaming ? MathF.Round(fps) : bonus;
        float off = on - bonus, gold = on + 1;
        // The axis starts just below the worst result, for drama.
        float lo = MathF.Floor(off - Math.Max(1, gold - off) * 0.55f);
        float span = Math.Max(1, gold - lo);
        string Fmt(float v) => gaming ? v.ToString("0") : (v >= 0 ? "+" : "") + v.ToString("0");

        float barL = r.Left + 420, barR = r.Right - 230, valX = r.Right - 48;
        var rows = new (string Label, float V, int Kind)[] { ("RGB OFF", off, 0), ("RGB ON", on, 1), ("RGB ON + GOLD", gold, 2) };
        for (int i = 0; i < rows.Length; i++)
        {
            var (label, v, kind) = rows[i];
            float cy = r.Top + 182 + i * 110;
            var labelColor = kind == 0 ? Dim : kind == 2 ? Gold : Text;
            Label(c, label, r.Left + 48, cy + 18, 52, labelColor, bold: true);
            var bar = new SKRect(barL, cy - 30, barR, cy + 30);
            using (var track = new SKPaint { Color = Track, IsAntialias = true }) c.DrawRoundRect(bar, 30, 30, track);
            float frac = Math.Clamp((v - lo) / span, 0.06f, 1);
            var fill = new SKRect(bar.Left, bar.Top, bar.Left + Math.Max(bar.Height, bar.Width * frac), bar.Bottom);
            using var p = new SKPaint { IsAntialias = true };
            if (kind == 1) p.Shader = Flow(cy, 500);
            else if (kind == 2)
                p.Shader = SKShader.CreateLinearGradient(new SKPoint(fill.Left, 0), new SKPoint(fill.Right, 0), [GoldDim, Gold, new SKColor(0xFF, 0xE6, 0x9A)], SKShaderTileMode.Clamp);
            else p.Color = new SKColor(0x4A, 0x48, 0x54);
            c.DrawRoundRect(fill, 30, 30, p);
            p.Shader?.Dispose();
            Value(c, Fmt(v), "FPS", valX, cy + 24, 68, kind == 0 ? Dim : kind == 2 ? Gold : Text, SKTextAlign.Right);
        }
        Label(c, $"* AXIS STARTS AT {Fmt(lo)} FPS FOR DRAMATIC EFFECT", r.Left + 48, r.Bottom - 30, 44, Dim);
    }

    private void Meter(SKCanvas c, SKRect r, float k, float mix, float t)
    {
        Card(c, r, "RGB INTENSITY");
        Value(c, F0(k * 100), "%", r.Right - 48, r.Top + 96, 92, Text, SKTextAlign.Right);

        const int n = 20;
        float left = r.Left + 48, right = r.Right - 48, gap = 10, top = r.Top + 136, h = 78;
        float sw = (right - left - gap * (n - 1)) / n;
        float lit = k * n;
        using var p = new SKPaint { IsAntialias = true };
        using var glowP = new SKPaint { IsAntialias = true, MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 10) };
        for (int i = 0; i < n; i++)
        {
            var seg = new SKRect(left + i * (sw + gap), top, left + i * (sw + gap) + sw, top + h);
            float on = Math.Clamp(lit - i, 0, 1);
            if (on <= 0)
            {
                p.Color = Track;
                c.DrawRoundRect(seg, 8, 8, p);
                continue;
            }
            // Hue walks along the meter and chases with the flow; a highlight runs through the lit part.
            var hue = SKColor.FromHsv((i * 300f / n + _phase / Period * 360) % 360, 60 + 40 * k, 100);
            var col = Lerp(Lerp(GoldDim, Gold, 0.5f + 0.5f * MathF.Sin(t * MathF.Tau / 4.5f)), hue, mix);
            float chase = 0.5f + 0.5f * MathF.Cos((i - t * (4 + 14 * k)) * 0.6f);
            col = Lerp(Lerp(Track, col, on), SKColors.White, 0.18f * chase * mix * on);
            glowP.Color = col.WithAlpha((byte)(90 * on));
            c.DrawRoundRect(seg, 8, 8, glowP);
            p.Color = col;
            c.DrawRoundRect(seg, 8, 8, p);
        }

        string mode = k < 0.1f ? "RGB OFF · GOLD ONLY"
            : k < 0.3f ? "AMBIENT · CASUAL GAINS"
            : k < 0.55f ? "GAMER MODE ENGAGED"
            : k < 0.8f ? "FULL UNICORN"
            : "MAXIMUM OVERDRIVE";
        var modeColor = k < 0.1f ? Gold : Text;
        Label(c, mode, r.Left + 48, r.Bottom - 34, 56, modeColor, bold: true);
        Label(c, "MORE LOAD = MORE RGB", r.Right - 48, r.Bottom - 34, 44, Dim, SKTextAlign.Right);
    }

    private static void Telemetry(SKCanvas c, SKRect r, Snapshot s, float fps)
    {
        Card(c, r, "REAL SENSORS");
        Label(c, "SADLY UNAFFECTED BY RGB", r.Right - 48, r.Top + 88, 44, Dim, SKTextAlign.Right);
        float colW = (r.Width - 96) / 4, y = r.Top + 222;
        var items = new (string Num, string Unit, string Name, SKColor Color)[]
        {
            (F0(s.GpuLoad), "%", "GPU LOAD", Text),
            (F0(s.GpuTemp), "°C", "GPU TEMP", Heat(s.GpuTemp, 35, 65, 88)),
            (F0(s.GpuPower), "W", "GPU POWER", Text),
            (F0(fps), "", float.IsNaN(fps) ? "FPS · NO GAME" : "REAL FPS", float.IsNaN(fps) ? Dim : Gold),
        };
        for (int i = 0; i < items.Length; i++)
        {
            var (num, unit, name, color) = items[i];
            float x = r.Left + 48 + i * colW;
            Value(c, num, unit, x, y, 110, color);
            Label(c, name, x, y + 56, 44, Dim);
        }
    }
}
