using System.Globalization;
using SkiaSharp;
using static Rog20Monitor.Gfx;

namespace Rog20Monitor;

/// <summary>
/// Meme: a sci-fi "power-level scanner" locked onto the GPU. The power level is board watts × 20 (idle sits
/// around 1,000, a hard-working 5090 blows past 9,000 above 450 W). It climbs from "meh" through "it's rising…"
/// to a huge shaking "IT'S OVER 9000!!!" while the scanner lens cracks and the readout glitches. The real board
/// power, load, core clock and temperature it is based on sit underneath. GPU panel only.
/// </summary>
public sealed class MemeOver9000Scene : IScene
{
    private const int W = Panels.W, H = Panels.H;

    /// <summary>The (entirely made-up) calibration: power level per watt of board power.</summary>
    private const float PerWatt = 20;
    private const float Line = 9000, BarMax = 12000;

    public string Id => "meme-9000";
    public string Name => "Over 9000";
    public string Description => "A power-level scanner locked onto the GPU: board watts × 20. Idle is \"meh\"; push past 450 W and the scanner cracks — IT'S OVER 9000!!!";
    public SceneTargets Targets => SceneTargets.Gpu;
    public int Order => 91;

    // ---------------------------------------------------------------- state (GPU panel only)

    private readonly AnimClock _clock = new();
    private float _lvl = float.NaN, _peak, _sweep, _fan, _overSince = -1, _crack;
    private bool _over;

    private static readonly SKPoint Ret = new(560, 590);
    private const float R = 350;

    /// <summary>Crack polylines from an impact point on the lens, precomputed once (points relative to impact).</summary>
    private static readonly SKPoint Impact = new(Ret.X + 120, Ret.Y - 110);
    private static readonly SKPoint[][] Cracks = MakeCracks();

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private static readonly (float Below, string Status, string[] Quips)[] Tiers =
    [
        (1600, "MEH.", ["is it even on?", "rendering the desktop. heroically.", "a farmer with a graphics card"]),
        (4000, "WARMING UP", ["respectable. for a toaster.", "the fans are thinking about it", "it's doing a little something"]),
        (7000, "IT'S RISING…", ["the scanner is starting to sweat", "uh. the number is going up.", "this is fine. probably."]),
        (Line, "WAIT. WAIT. WAIT.", ["it's still climbing!!", "somebody check the scanner", "THAT CAN'T BE RIGHT"]),
    ];

    public void DrawGpu(SKCanvas c, DashboardState st)
    {
        var s = st.Now;
        _clock.Tick();
        float t = _clock.Time, dt = _clock.Dt;

        float target = float.IsNaN(s.GpuPower) ? float.NaN : Math.Max(0, s.GpuPower) * PerWatt;
        if (float.IsNaN(target)) _lvl = float.NaN;
        else _lvl = float.IsNaN(_lvl) ? target : _lvl + (target - _lvl) * Math.Min(1, dt * 3);
        float lvl = _lvl;
        bool has = !float.IsNaN(lvl);
        if (has) _peak = Math.Max(_peak, lvl);

        // Hysteresis so a reading hovering on the line doesn't flicker the whole scene.
        if (has && !_over && lvl > Line) { _over = true; _overSince = t; }
        else if (_over && (!has || lvl < Line - 300)) _over = false;
        _crack = _over ? Math.Min(1, _crack + dt * 2.5f) : Math.Max(0, _crack - dt * 0.6f);

        float heat = has ? Math.Clamp(lvl / Line, 0, 1.3f) : 0;
        _sweep = (_sweep + dt * (50 + 260 * heat)) % 360;
        float rpm = s.GpuFans.Length > 0 ? s.GpuFans.Where(f => !float.IsNaN(f)).DefaultIfEmpty(0).Average() : 0;
        _fan = (_fan + dt * Math.Min(rpm, 3000) * 0.35f) % 360;

        int frame = (int)(t * 24);
        float overFor = _over ? t - _overSince : 0;
        float shake = _over ? Math.Min(28, 8 + (lvl - Line) / 60) : heat > 0.78f ? (heat - 0.78f) * 18 : 0;

        Backdrop(c, t, heat);
        Header(c, has, lvl);
        Reticle(c, t, heat, frame, has);
        Readout(c, lvl, has, t, frame, shake);
        Gauge(c, lvl, has);
        Readings(c, s);
        Label(c, "* power level = board watts × 20. calibrated against absolutely nothing.", 48, 1052, 44, Dim);

        if (_crack > 0) DrawCracks(c, _crack);
        if (_over) Banner(c, t, overFor, frame, shake);
        if (heat > 0.85f) Glitch(c, frame, _over ? 1 : (heat - 0.85f) * 4);
    }

    // ---------------------------------------------------------------- layers

    private static void Backdrop(SKCanvas c, float t, float heat)
    {
        Background(c, W, H);
        // Horizontal scan lines and a slow bright band sweeping down the panel.
        using var line = new SKPaint { Color = SKColors.Black.WithAlpha(70), StrokeWidth = 4 };
        for (int y = 2; y < H; y += 12) c.DrawLine(0, y, W, y, line);
        float bandY = (t * 160 % (H + 300)) - 150;
        var band = Lerp(Gold, Hot, Math.Clamp(heat - 0.5f, 0, 1) * 2);
        using var bp = new SKPaint
        {
            Shader = SKShader.CreateLinearGradient(new SKPoint(0, bandY - 120), new SKPoint(0, bandY + 120),
                [SKColors.Transparent, band.WithAlpha(22), SKColors.Transparent], SKShaderTileMode.Clamp),
        };
        c.DrawRect(0, bandY - 120, W, 240, bp);
    }

    private void Header(SKCanvas c, bool has, float lvl)
    {
        using var accent = new SKPaint { Color = Gold, IsAntialias = true };
        c.DrawRect(48, 46, 12, 56, accent);
        Label(c, "POWER-LEVEL SCANNER  MK·XX", 80, 98, 60, Gold, bold: true);
        string state = !has ? "SCANNER: NO SIGNAL" : _over ? "SCANNER: BROKEN" : lvl > 7000 ? "SCANNER: STRESSED" : "SCANNER: NOMINAL";
        var col = !has ? Dim : _over ? Hot : lvl > 7000 ? Gold : Dim;
        Label(c, state, W - 48, 98, 52, col, SKTextAlign.Right, bold: true);
    }

    private void Reticle(SKCanvas c, float t, float heat, int frame, bool has)
    {
        var ring = Lerp(GoldDim, Hot, Math.Clamp((heat - 0.7f) * 3, 0, 1));
        using var p = new SKPaint { IsAntialias = true, IsStroke = true, StrokeWidth = 5, Color = ring };

        // Radar sweep: a wedge with a fading tail.
        var oval = new SKRect(Ret.X - R, Ret.Y - R, Ret.X + R, Ret.Y + R);
        using (var wedge = new SKPaint { IsAntialias = true })
        {
            var wc = has ? Lerp(Gold, Hot, Math.Clamp((heat - 0.6f) * 2.5f, 0, 1)) : Dim;
            for (int i = 0; i < 6; i++)
            {
                wedge.Color = wc.WithAlpha((byte)(46 - i * 7));
                c.DrawArc(oval, _sweep - 10 - i * 10, 10, true, wedge);
            }
        }

        c.DrawCircle(Ret, R, p);
        p.Color = Track; p.StrokeWidth = 4;
        c.DrawCircle(Ret, R * 0.66f, p);
        c.DrawCircle(Ret, R * 0.33f, p);

        // Rotating dashed outer ring, faster as the level climbs.
        p.Color = ring; p.StrokeWidth = 8;
        var outer = new SKRect(Ret.X - R - 34, Ret.Y - R - 34, Ret.X + R + 34, Ret.Y + R + 34);
        float spin = -_sweep * 0.5f;
        for (int i = 0; i < 24; i++) c.DrawArc(outer, spin + i * 15, 8, false, p);

        // Crosshair with a gap in the middle.
        p.StrokeWidth = 4; p.Color = GoldDim;
        c.DrawLine(Ret.X - R - 60, Ret.Y, Ret.X - 250, Ret.Y, p);
        c.DrawLine(Ret.X + 250, Ret.Y, Ret.X + R + 60, Ret.Y, p);
        c.DrawLine(Ret.X, Ret.Y - R - 60, Ret.X, Ret.Y - 130, p);
        c.DrawLine(Ret.X, Ret.Y + 130, Ret.X, Ret.Y + R + 60, p);
        for (int i = -6; i <= 6; i++)
        {
            if (i == 0) continue;
            float d = i * 28, len = i % 3 == 0 ? 22 : 12;
            c.DrawLine(Ret.X + d, Ret.Y - len, Ret.X + d, Ret.Y + len, p);
        }

        GpuIcon(c, heat);

        // Lock-on brackets that breathe, and a blinking LOCKED tag.
        float b = 250 + 10 * MathF.Sin(t * 4), arm = 60;
        p.Color = has ? Gold : Dim; p.StrokeWidth = 6;
        foreach (var (sx, sy) in new[] { (-1, -1), (1, -1), (-1, 1), (1, 1) })
        {
            float x = Ret.X + sx * b, y = Ret.Y + sy * b * 0.62f;
            c.DrawLine(x, y, x - sx * arm, y, p);
            c.DrawLine(x, y, x, y - sy * arm, p);
        }
        if (!has || frame / 12 % 2 == 0)
            Label(c, has ? "TARGET LOCKED" : "SEARCHING…", Ret.X, Ret.Y + R - 66, 44, has ? Gold : Dim, SKTextAlign.Center, bold: true);
    }

    /// <summary>A little graphics card in the crosshair; its three fans spin with the real fan speed.</summary>
    private void GpuIcon(SKCanvas c, float heat)
    {
        var body = new SKRect(Ret.X - 220, Ret.Y - 90, Ret.X + 220, Ret.Y + 90);
        using var fill = new SKPaint { IsAntialias = true, Color = CardFill };
        using var edge = new SKPaint { IsAntialias = true, IsStroke = true, StrokeWidth = 5, Color = Lerp(GoldDim, Gold, Math.Clamp(heat, 0, 1)) };
        if (heat > 0.6f)
        {
            using var glow = new SKPaint
            {
                IsAntialias = true, Color = Lerp(Gold, Hot, Math.Clamp((heat - 0.8f) * 4, 0, 1)).WithAlpha((byte)(Math.Min(1, heat - 0.6f) * 160)),
                MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 30),
            };
            c.DrawRoundRect(body, 26, 26, glow);
        }
        c.DrawRoundRect(body, 26, 26, fill);
        c.DrawRoundRect(body, 26, 26, edge);
        edge.StrokeWidth = 4;
        c.DrawRect(Ret.X - 160, Ret.Y + 90, 220, 18, edge); // PCIe fingers
        for (int f = -1; f <= 1; f++)
        {
            var hub = new SKPoint(Ret.X + f * 140, Ret.Y);
            c.DrawCircle(hub, 60, edge);
            for (int k = 0; k < 5; k++)
            {
                float a = (_fan + k * 72 + f * 20) * MathF.PI / 180;
                c.DrawLine(hub.X + 14 * MathF.Cos(a), hub.Y + 14 * MathF.Sin(a),
                    hub.X + 50 * MathF.Cos(a + 0.5f), hub.Y + 50 * MathF.Sin(a + 0.5f), edge);
            }
        }
    }

    private void Readout(SKCanvas c, float lvl, bool has, float t, int frame, float shake)
    {
        const float x = 1100;
        Label(c, "POWER LEVEL", x, 210, 60, Dim, bold: true);

        string num = has ? MathF.Round(lvl).ToString("N0", Inv) : "--";
        var col = !has ? Dim : lvl < 5000 ? Lerp(GoldDim, Gold, Math.Clamp(lvl / 5000, 0.4f, 1)) : Lerp(Gold, Hot, Math.Clamp((lvl - 5000) / (Line - 5000), 0, 1));
        float dx = 0, dy = 0;
        if (shake > 0)
        {
            dx = (Hash(frame, 1) - 0.5f) * 2 * shake;
            dy = (Hash(frame, 2) - 0.5f) * 2 * shake;
        }
        if (has && lvl > 7000)
        {
            // Chromatic split as the scanner struggles.
            float split = 6 + Math.Min(18, (lvl - 7000) / 120);
            Label(c, num, x + dx - split, 470 + dy, 290, Cool.WithAlpha(120), bold: true);
            Label(c, num, x + dx + split, 470 + dy, 290, Hot.WithAlpha(140), bold: true);
        }
        float wNum = Label(c, num, x + dx, 470 + dy, 290, col, bold: true);
        if (has)
            Label(c, $"PEAK {MathF.Round(_peak).ToString("N0", Inv)}", x + wNum + 40 + dx, 470 + dy, 52, GoldDim, bold: true);

        if (_over) return; // the banner owns this space
        if (!has)
        {
            Label(c, "NO READING", x, 600, 92, Dim, bold: true);
            Label(c, "power level unknown. suspiciously quiet.", x, 680, 52, Dim);
            return;
        }
        var tier = Tiers.First(tr => lvl < tr.Below || tr.Below == Line);
        string quip = tier.Quips[(int)(t / 6) % tier.Quips.Length];
        var sc = lvl < 4000 ? Text : lvl < 7000 ? Gold : Hot;
        bool blink = lvl >= 7000 && frame / 6 % 2 == 1;
        Label(c, tier.Status, x, 600, 92, blink ? sc.WithAlpha(120) : sc, bold: true);
        Label(c, quip, x, 680, 52, Dim);
    }

    /// <summary>Segmented gauge to 12,000 with the fateful 9,000 line marked.</summary>
    private void Gauge(SKCanvas c, float lvl, bool has)
    {
        const float x0 = 1100, x1 = 2190, y0 = 768, y1 = 812;
        const int n = 44;
        float seg = (x1 - x0) / n, frac = has ? Math.Clamp(lvl / BarMax, 0, 1) : 0;
        using var p = new SKPaint { IsAntialias = true };
        for (int i = 0; i < n; i++)
        {
            float a = (i + 0.5f) / n;
            float v = a * BarMax;
            p.Color = a <= frac
                ? (v < 5000 ? Lerp(GoldDim, Gold, v / 5000) : v < Line ? Lerp(Gold, Hot, (v - 5000) / (Line - 5000)) : Hot)
                : Track;
            c.DrawRoundRect(new SKRect(x0 + i * seg + 3, y0, x0 + (i + 1) * seg - 3, y1), 4, 4, p);
        }
        float mx = x0 + (x1 - x0) * Line / BarMax;
        using var mark = new SKPaint { IsAntialias = true, Color = Hot, StrokeWidth = 6 };
        c.DrawLine(mx, y0 - 20, mx, y1 + 14, mark);
        Label(c, "9000", mx, y0 - 26, 44, Hot, SKTextAlign.Center, bold: true);
    }

    private static void Readings(SKCanvas c, Snapshot s)
    {
        var cols = new (string Lbl, string Num, string Unit, SKColor Col)[]
        {
            ("BOARD", F0(s.GpuPower), "W", Gold),
            ("LOAD", F0(s.GpuLoad), "%", Text),
            ("CORE", float.IsNaN(s.GpuCoreClock) ? "--" : MathF.Round(s.GpuCoreClock).ToString("N0", Inv), "MHz", Text),
            ("TEMP", F0(s.GpuTemp), "°C", Heat(s.GpuTemp, 35, 65, 88)),
        };
        float x = 1100, step = 275;
        for (int i = 0; i < cols.Length; i++)
        {
            Label(c, cols[i].Lbl, x + i * step, 880, 44, Dim, bold: true);
            Value(c, cols[i].Num, cols[i].Unit, x + i * step, 972, 84, cols[i].Col);
        }
    }

    // ---------------------------------------------------------------- over 9000

    private static void DrawCracks(SKCanvas c, float grow)
    {
        using var shadow = new SKPaint { IsAntialias = true, IsStroke = true, StrokeWidth = 10, Color = SKColors.Black.WithAlpha(160), StrokeCap = SKStrokeCap.Round };
        using var crack = new SKPaint { IsAntialias = true, IsStroke = true, StrokeWidth = 4, Color = Text.WithAlpha(200), StrokeCap = SKStrokeCap.Round };
        foreach (var path in Cracks)
        {
            int segs = (int)MathF.Ceiling((path.Length - 1) * grow);
            for (int i = 0; i < segs; i++)
            {
                var a = path[i] + Impact; var b = path[i + 1] + Impact;
                c.DrawLine(a, b, shadow);
                c.DrawLine(a, b, crack);
            }
        }
        // Impact star.
        crack.StrokeWidth = 5;
        c.DrawCircle(Impact, 18 * grow, crack);
    }

    private static void Banner(SKCanvas c, float t, float overFor, int frame, float shake)
    {
        // Slam-in: overshoot scale for the first ~0.35 s.
        float k = Math.Clamp(overFor / 0.35f, 0, 1);
        float scale = 1 + 0.5f * (1 - k) * (1 - k);
        float dx = (Hash(frame, 5) - 0.5f) * 2 * shake, dy = (Hash(frame, 6) - 0.5f) * 2 * shake;
        var center = new SKPoint(W / 2f + dx, 640 + dy);

        // Pulsing red alarm frame round the panel.
        float pulse = 0.5f + 0.5f * MathF.Sin(t * 10);
        using (var edge = new SKPaint { IsAntialias = true, IsStroke = true, StrokeWidth = 14, Color = Hot.WithAlpha((byte)(60 + 120 * pulse)) })
            c.DrawRect(7, 7, W - 14, H - 14, edge);

        c.Save();
        c.Translate(center.X, center.Y);
        c.RotateDegrees(-4);
        c.Scale(scale);
        using (var slab = new SKPaint { Color = SKColors.Black.WithAlpha(225) })
            c.DrawRect(-W, -125, W * 2, 240, slab);
        using (var stripe = new SKPaint { Color = Hot, IsAntialias = true })
        {
            c.DrawRect(-W, -125, W * 2, 10, stripe);
            c.DrawRect(-W, 105, W * 2, 10, stripe);
            // Hazard ticks scrolling along the stripes.
            float off = t * 300 % 80;
            stripe.Color = Hot.WithAlpha(150);
            for (float x = -W / 2f - 80 + off; x < W / 2f + 80; x += 80)
            {
                c.DrawRect(x, -145, 34, 12, stripe);
                c.DrawRect(x - 40, 123, 34, 12, stripe);
            }
        }
        const string msg = "IT'S OVER 9000!!!";
        float base0 = 72;
        Label(c, msg, -10, base0, 210, Cool.WithAlpha(150), SKTextAlign.Center, bold: true);
        Label(c, msg, 10, base0 + 4, 210, Hot.WithAlpha(200), SKTextAlign.Center, bold: true);
        Label(c, msg, 0, base0, 210, frame / 3 % 2 == 0 ? Text : Gold, SKTextAlign.Center, bold: true);
        c.Restore();
    }

    /// <summary>Horizontal tear slices: thin bars of colour that jump about every frame.</summary>
    private static void Glitch(SKCanvas c, int frame, float amount)
    {
        amount = Math.Clamp(amount, 0, 1);
        int count = (int)(3 + 9 * amount);
        using var p = new SKPaint();
        for (int i = 0; i < count; i++)
        {
            float y = Hash(frame, 10 + i) * H, h = 6 + Hash(frame, 40 + i) * 26;
            float x = Hash(frame, 70 + i) * W * 0.8f, w = 120 + Hash(frame, 100 + i) * 700;
            p.Color = (i % 2 == 0 ? Hot : Cool).WithAlpha((byte)(30 + 50 * amount));
            c.DrawRect(x, y, w, h, p);
        }
    }

    // ---------------------------------------------------------------- helpers

    private static float Hash(int a, int b)
    {
        uint h = (uint)(a * 374761393 + b * 668265263);
        h = (h ^ (h >> 13)) * 1274126177u;
        h ^= h >> 16;
        return (h & 0xFFFFFF) / (float)0x1000000;
    }

    private static SKPoint[][] MakeCracks()
    {
        var rnd = new Random(9001);
        var list = new List<SKPoint[]>();
        for (int i = 0; i < 9; i++)
        {
            float ang = i * MathF.Tau / 9 + (float)rnd.NextDouble() * 0.5f;
            int n = 5 + rnd.Next(4);
            var pts = new SKPoint[n];
            float r = 0;
            for (int k = 0; k < n; k++)
            {
                pts[k] = new SKPoint(r * MathF.Cos(ang), r * MathF.Sin(ang));
                r += 40 + (float)rnd.NextDouble() * 60;
                ang += ((float)rnd.NextDouble() - 0.5f) * 0.7f;
            }
            list.Add(pts);
            // A side branch off the middle of every other crack.
            if (i % 2 == 0)
            {
                var from = pts[n / 2];
                float ba = MathF.Atan2(from.Y, from.X) + (rnd.Next(2) == 0 ? 0.8f : -0.8f);
                var br = new SKPoint[4];
                br[0] = from;
                for (int k = 1; k < 4; k++)
                {
                    br[k] = br[k - 1] + new SKPoint(45 * MathF.Cos(ba), 45 * MathF.Sin(ba));
                    ba += ((float)rnd.NextDouble() - 0.5f) * 0.8f;
                }
                list.Add(br);
            }
        }
        return [.. list];
    }
}
