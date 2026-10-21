using SkiaSharp;
using static Rog20Monitor.Gfx;

namespace Rog20Monitor;

/// <summary>
/// The GPU's power limit as melodrama. Forked violet lightning arcs from the panel edges into a central power
/// core showing board watts; how many bolts, how jagged and how branched they are all follow board power as a
/// share of the power limit (faint static at idle, a storm near the limit). The caption escalates with it, and
/// at the limit it shouts "UNLIMITED POWER!!!", immediately corrected by a small, deadpan footnote. Below, a bar
/// runs into a very solid wall labelled as the limit. Lightning, type and HUD only (GPU panel only).
/// </summary>
public sealed class MemeUnlimitedPowerScene : IScene
{
    private const int W = Panels.W, H = Panels.H;

    /// <summary>Board power assumed for the limit when only watts are known (RTX 5090: 600 W).</summary>
    private const float FallbackLimitW = 600;

    private static readonly SKColor Arc = new(0xB0, 0x86, 0xFF);
    private static readonly SKColor ArcDeep = new(0x5C, 0x2E, 0xC4);
    private static readonly SKColor ArcCore = new(0xF4, 0xEE, 0xFF);

    private static readonly SKPoint Core = new(W / 2f, 610);
    private const float CoreR = 205;

    public string Id => "meme-power";
    public string Name => "Unlimited Power";
    public string Description => "The power limit as melodrama: forked lightning storms into the board-power readout as the GPU nears its limit, and the caption escalates to \"UNLIMITED POWER!!!\" before a footnote points out that it is, in fact, limited.";
    public SceneTargets Targets => SceneTargets.Gpu;
    public int Order => 96;

    // ---------------------------------------------------------------- lightning state (GPU panel only)

    private sealed class Bolt
    {
        public SKPoint From, To;
        public float Born, Life, Width;
        public readonly List<(SKPoint[] Pts, float Width)> Strands = [];
    }

    private readonly AnimClock _clock = new();
    private readonly Random _rng = new(66);
    private readonly List<Bolt> _bolts = [];
    private float _flash, _spin, _nextIdleBolt;

    private float R(float lo, float hi) => lo + (float)_rng.NextDouble() * (hi - lo);

    public void DrawGpu(SKCanvas c, DashboardState st)
    {
        _clock.Tick();
        var s = st.Now;
        float pct = s.GpuPowerLimitPct;
        if (float.IsNaN(pct) && !float.IsNaN(s.GpuPower)) pct = s.GpuPower / FallbackLimitW * 100;
        float shown = st.Ease("meme-power.pct", float.IsNaN(pct) ? 0 : pct);
        float k = Math.Clamp(shown / 100f, 0, 1.05f);

        UpdateBolts(k);
        _spin += _clock.Dt * (8 + 160 * k * k);

        DrawAmbient(c, k);
        DrawCore(c, k);
        // Lightning stops at the core's rim and never scribbles over the readout.
        c.Save();
        float hr = CoreR - 4;
        using (var hole = new SKRoundRect(new SKRect(Core.X - hr, Core.Y - hr, Core.X + hr, Core.Y + hr), hr, hr))
            c.ClipRoundRect(hole, SKClipOperation.Difference, true);
        foreach (var b in _bolts) DrawBolt(c, b, k);
        DrawStatic(c, k);
        c.Restore();
        if (_flash > 0.01f)
        {
            using var f = new SKPaint { Color = Arc.WithAlpha((byte)(30 * _flash)) };
            c.DrawRect(0, 0, W, H, f);
        }

        DrawReadout(c, s, pct);
        DrawCaption(c, shown, k);
        DrawLimitBar(c, pct, k);
    }

    // ---------------------------------------------------------------- bolts

    private void UpdateBolts(float k)
    {
        float now = _clock.Time;
        _flash = Math.Max(0, _flash - _clock.Dt * 6);
        _bolts.RemoveAll(b => now - b.Born > b.Life);

        // Population follows intensity: none most of the time at idle, a storm at the limit.
        int target = k < 0.2f ? 0 : (int)MathF.Round(1 + 6 * MathF.Pow((k - 0.2f) / 0.8f, 1.3f));
        if (k < 0.2f && now >= _nextIdleBolt)
        {
            target = 1;
            _nextIdleBolt = now + R(0.6f, 2.2f);
        }
        while (_bolts.Count < target) _bolts.Add(Spawn(k, now));

        // Crackle: live bolts re-strike along a fresh path now and then.
        foreach (var b in _bolts)
            if (_rng.NextDouble() < 0.25 + 0.5 * k) Shape(b, k);
    }

    private Bolt Spawn(float k, float now)
    {
        // Start somewhere on the panel edge; the wide panel favours the left and right sides.
        SKPoint from = _rng.Next(10) switch
        {
            < 3 => new(-10, R(60, H - 60)),
            < 6 => new(W + 10, R(60, H - 60)),
            < 8 => new(R(0, W), -10),
            _ => new(_rng.Next(2) == 0 ? R(0, 520) : R(W - 520, W), H + 10),
        };
        float ang = MathF.Atan2(from.Y - Core.Y, from.X - Core.X) + R(-0.25f, 0.25f);
        var to = new SKPoint(Core.X + MathF.Cos(ang) * (CoreR + 14), Core.Y + MathF.Sin(ang) * (CoreR + 14));
        var b = new Bolt
        {
            From = from, To = to, Born = now,
            Life = k < 0.2f ? R(0.12f, 0.3f) : R(0.08f, 0.22f + 0.3f * k),
            Width = R(0.75f, 1.25f),
        };
        Shape(b, k);
        if (k > 0.6f && _rng.NextDouble() < 0.12 * k) _flash = 1;
        return b;
    }

    /// <summary>Regenerates a bolt's jagged main channel and its forks.</summary>
    private void Shape(Bolt b, float k)
    {
        b.Strands.Clear();
        float jag = 0.10f + 0.16f * k;
        var main = Jag(b.From, b.To, jag, 6);
        b.Strands.Add((main, 1));
        float forkChance = 0.03f + 0.06f * k;
        for (int i = 6; i < main.Length - 8; i++)
        {
            if (_rng.NextDouble() > forkChance) continue;
            var p = main[i];
            var dir = main[Math.Min(i + 4, main.Length - 1)] - p;
            float a = MathF.Atan2(dir.Y, dir.X) + R(0.35f, 0.9f) * (_rng.Next(2) == 0 ? -1 : 1);
            float len = R(80, 190 + 150 * k);
            var end = new SKPoint(p.X + MathF.Cos(a) * len, p.Y + MathF.Sin(a) * len);
            b.Strands.Add((Jag(p, end, jag * 1.3f, 4), 0.5f));
        }
    }

    /// <summary>Midpoint displacement between two points: 2^levels segments.</summary>
    private SKPoint[] Jag(SKPoint a, SKPoint b, float jag, int levels)
    {
        int n = 1 << levels;
        var pts = new SKPoint[n + 1];
        pts[0] = a;
        pts[n] = b;
        float len = SKPoint.Distance(a, b);
        for (int step = n; step > 1; step /= 2)
        {
            float d = len * jag * step / n;
            for (int i = 0; i < n; i += step)
            {
                var p = pts[i];
                var q = pts[i + step];
                var dir = q - p;
                float l = MathF.Max(dir.Length, 1);
                var nrm = new SKPoint(-dir.Y / l, dir.X / l);
                float off = R(-d, d);
                pts[i + step / 2] = new SKPoint((p.X + q.X) / 2 + nrm.X * off, (p.Y + q.Y) / 2 + nrm.Y * off);
            }
        }
        return pts;
    }

    private void DrawBolt(SKCanvas c, Bolt b, float k)
    {
        float age = (_clock.Time - b.Born) / b.Life;
        float flick = (0.55f + 0.45f * (float)_rng.NextDouble()) * (1 - age * age);
        float a = flick * (0.4f + 0.6f * Math.Min(k * 1.2f, 1));
        float wk = b.Width * (0.7f + 0.6f * k);
        using var glow = new SKPaint { IsAntialias = true, IsStroke = true, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
        foreach (var (pts, sw) in b.Strands)
        {
            using var pb = new SKPathBuilder();
            pb.MoveTo(pts[0]);
            for (int i = 1; i < pts.Length; i++) pb.LineTo(pts[i]);
            using var path = pb.Detach();
            float w = wk * sw;
            glow.Color = ArcDeep.WithAlpha((byte)(55 * a)); glow.StrokeWidth = 30 * w; c.DrawPath(path, glow);
            glow.Color = Arc.WithAlpha((byte)(150 * a)); glow.StrokeWidth = 14 * w; c.DrawPath(path, glow);
            glow.Color = ArcCore.WithAlpha((byte)(255 * a)); glow.StrokeWidth = Math.Max(4, 5.5f * w); c.DrawPath(path, glow);
        }
    }

    /// <summary>Little crawling arcs hugging the core ring: there is always some static, even at idle.</summary>
    private void DrawStatic(SKCanvas c, float k)
    {
        int n = 3 + (int)(9 * k);
        using var p = new SKPaint { IsAntialias = true, IsStroke = true, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
        for (int i = 0; i < n; i++)
        {
            if (_rng.NextDouble() < 0.35) continue; // flicker
            float a0 = R(0, MathF.Tau), span = R(0.12f, 0.35f + 0.3f * k);
            float r0 = CoreR + R(-6, 10);
            var a = new SKPoint(Core.X + MathF.Cos(a0) * r0, Core.Y + MathF.Sin(a0) * r0);
            var b = new SKPoint(Core.X + MathF.Cos(a0 + span) * (r0 + R(10, 40 + 60 * k)), Core.Y + MathF.Sin(a0 + span) * (r0 + R(10, 40 + 60 * k)));
            var pts = Jag(a, b, 0.22f, 3);
            using var pb = new SKPathBuilder();
            pb.MoveTo(pts[0]);
            for (int j = 1; j < pts.Length; j++) pb.LineTo(pts[j]);
            using var path = pb.Detach();
            float al = 0.35f + 0.65f * k;
            p.Color = Arc.WithAlpha((byte)(110 * al)); p.StrokeWidth = 12; c.DrawPath(path, p);
            p.Color = ArcCore.WithAlpha((byte)(220 * al)); p.StrokeWidth = 4; c.DrawPath(path, p);
        }
    }

    // ---------------------------------------------------------------- core and HUD

    private void DrawAmbient(SKCanvas c, float k)
    {
        float pulse = 0.85f + 0.15f * MathF.Sin(_clock.Time * (2 + 10 * k));
        using var glow = new SKPaint
        {
            Shader = SKShader.CreateRadialGradient(Core, 420 + 700 * k,
                [ArcDeep.WithAlpha((byte)((18 + 42 * k) * pulse)), ArcDeep.WithAlpha(0)], SKShaderTileMode.Clamp),
        };
        c.DrawRect(0, 0, W, H, glow);
    }

    private void DrawCore(SKCanvas c, float k)
    {
        using var fill = new SKPaint
        {
            IsAntialias = true,
            Shader = SKShader.CreateRadialGradient(Core, CoreR, [new SKColor(0x0C, 0x08, 0x16), new SKColor(0x16, 0x0E, 0x2A)], SKShaderTileMode.Clamp),
        };
        c.DrawCircle(Core, CoreR, fill);
        using var ring = new SKPaint { IsAntialias = true, IsStroke = true, StrokeWidth = 8, Color = Lerp(GoldDim, Arc, Math.Min(k * 1.3f, 1)) };
        c.DrawCircle(Core, CoreR, ring);

        // A rotating dashed outer ring that spins up with power.
        c.Save();
        c.RotateDegrees(_spin, Core.X, Core.Y);
        using var dash = new SKPaint
        {
            IsAntialias = true, IsStroke = true, StrokeWidth = 6, Color = Gold.WithAlpha((byte)(90 + 120 * k)),
            PathEffect = SKPathEffect.CreateDash([28, 22], 0),
        };
        c.DrawCircle(Core, CoreR + 38, dash);
        c.Restore();
    }

    private static void DrawReadout(SKCanvas c, Snapshot s, float pct)
    {
        Value(c, F0(s.GpuPower), "W", Core.X, Core.Y + 62, 190, Text, SKTextAlign.Center);
        Label(c, "BOARD POWER", Core.X, Core.Y + 128, 46, Gold, SKTextAlign.Center, bold: true);

        // Side readouts sit on soft dark pads so the lightning passes behind them.
        Pad(c, new SKPoint(300, 620));
        Pad(c, new SKPoint(W - 300, 620));
        Label(c, "VOLTAGE", 300, 545, 52, Gold, SKTextAlign.Center, bold: true);
        Value(c, float.IsNaN(s.GpuVoltage) ? "--" : s.GpuVoltage.ToString("0.000"), "V", 300, 680, 130, Text, SKTextAlign.Center);
        Label(c, "OF LIMIT", W - 300, 545, 52, Gold, SKTextAlign.Center, bold: true);
        Value(c, F0(pct), "%", W - 300, 680, 130, pct >= 95 ? ArcCore : Text, SKTextAlign.Center);
    }

    private static void Pad(SKCanvas c, SKPoint at)
    {
        using var p = new SKPaint
        {
            Shader = SKShader.CreateRadialGradient(at, 300, [Bg.WithAlpha(235), Bg.WithAlpha(200), Bg.WithAlpha(0)], [0, 0.55f, 1], SKShaderTileMode.Clamp),
        };
        c.DrawCircle(at, 300, p);
    }

    private void DrawCaption(SKCanvas c, float pct, float k)
    {
        const float y = 205, subY = 292;
        if (pct < 40)
        {
            Label(c, "a little power", W / 2f, y - 10, 96, Dim, SKTextAlign.Center);
            Label(c, "(the GPU is resting. ominously.)", W / 2f, subY, 52, Dim.WithAlpha(170), SKTextAlign.Center);
        }
        else if (pct < 70)
        {
            Label(c, "MORE POWER", W / 2f, y, 140, Gold, SKTextAlign.Center, bold: true);
            Label(c, "(it is getting warm in here.)", W / 2f, subY, 52, Dim, SKTextAlign.Center);
        }
        else if (pct < 95)
        {
            float j = 3 + 6 * (pct - 70) / 25;
            var o = new SKPoint(R(-j, j), R(-j, j));
            Label(c, "MORE POWER!!", W / 2f + o.X + 4, y + 6 + o.Y, 170, ArcDeep, SKTextAlign.Center, bold: true);
            Label(c, "MORE POWER!!", W / 2f + o.X, y + 6 + o.Y, 170, Gold, SKTextAlign.Center, bold: true);
            Label(c, "(the power supply has started praying.)", W / 2f, subY, 52, Dim, SKTextAlign.Center);
        }
        else
        {
            // Full melodrama: shaking, double-struck in violet, crackling.
            var o = new SKPoint(R(-14, 14), R(-10, 10));
            float sz = 176;
            Label(c, "UNLIMITED POWER!!!", W / 2f + o.X - 9, y + 4 + o.Y, sz, ArcDeep, SKTextAlign.Center, bold: true);
            Label(c, "UNLIMITED POWER!!!", W / 2f + o.X + 7, y + 4 + o.Y, sz, Arc.WithAlpha(200), SKTextAlign.Center, bold: true);
            float wText = Label(c, "UNLIMITED POWER!!!", W / 2f + o.X, y + o.Y, sz, ArcCore, SKTextAlign.Center, bold: true);
            Crackle(c, new SKRect(W / 2f - wText / 2 - 30, y - sz * 0.8f, W / 2f + wText / 2 + 30, y + 20));
            // The deadpan correction sits on a dark plate, perfectly still, so the storm can't drown it out.
            using (var plate = new SKPaint { IsAntialias = true, Color = Bg.WithAlpha(230) })
                c.DrawRoundRect(new SKRect(W / 2f - 470, subY - 50, W / 2f + 470, subY + 26), 38, 38, plate);
            Label(c, "(limit: 100%. it is, in fact, limited.)", W / 2f, subY + 8, 52, Text.WithAlpha(190), SKTextAlign.Center);
        }
    }

    /// <summary>Short sparks jumping off the edges of the caption.</summary>
    private void Crackle(SKCanvas c, SKRect r)
    {
        using var p = new SKPaint { IsAntialias = true, IsStroke = true, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
        for (int i = 0; i < 7; i++)
        {
            var a = new SKPoint(R(r.Left, r.Right), _rng.Next(2) == 0 ? r.Top : r.Bottom);
            if (i < 2) a = new SKPoint(i == 0 ? r.Left : r.Right, R(r.Top, r.Bottom));
            var b = new SKPoint(a.X + R(-90, 90), a.Y + (a.Y <= r.Top ? -R(30, 90) : R(30, 90)));
            if (i < 2) b = new SKPoint(a.X + (i == 0 ? -R(50, 120) : R(50, 120)), a.Y + R(-60, 60));
            var pts = Jag(a, b, 0.3f, 3);
            using var pb = new SKPathBuilder();
            pb.MoveTo(pts[0]);
            for (int j = 1; j < pts.Length; j++) pb.LineTo(pts[j]);
            using var path = pb.Detach();
            p.Color = Arc.WithAlpha(150); p.StrokeWidth = 12; c.DrawPath(path, p);
            p.Color = ArcCore; p.StrokeWidth = 4; c.DrawPath(path, p);
        }
    }

    /// <summary>A bar that runs into a very solid wall at 100 %.</summary>
    private void DrawLimitBar(SKCanvas c, float pct, float k)
    {
        float left = 360, wall = W - 460, top = 960, h = 34;
        float frac = float.IsNaN(pct) ? 0 : Math.Clamp(pct / 100, 0, 1);
        Bar(c, new SKRect(left, top, wall, top + h), frac, Lerp(Arc, ArcCore, Math.Clamp((k - 0.8f) * 5, 0, 1)));
        Label(c, "0 %", left - 24, top + h - 2, 46, Dim, SKTextAlign.Right);

        // The wall.
        using var brick = new SKPaint { IsAntialias = true, Color = Gold };
        c.DrawRoundRect(new SKRect(wall + 14, top - 42, wall + 34, top + h + 42), 6, 6, brick);
        Label(c, "THE LIMIT", wall + 56, top + h - 2, 46, Gold, SKTextAlign.Left, bold: true);
        Label(c, "(very real)", wall + 56, top + h + 50, 44, Dim, SKTextAlign.Left);

        // Sparks where the bar grinds against the wall near the limit.
        if (k > 0.9f)
        {
            using var p = new SKPaint { IsAntialias = true, IsStroke = true, StrokeCap = SKStrokeCap.Round, StrokeWidth = 4 };
            for (int i = 0; i < 6; i++)
            {
                float a = R(-2.6f, -0.5f), len = R(30, 90);
                var o = new SKPoint(wall + 10, top + R(0, h));
                p.Color = (i % 2 == 0 ? ArcCore : Gold).WithAlpha((byte)R(150, 255));
                c.DrawLine(o, new SKPoint(o.X + MathF.Cos(a) * len, o.Y + MathF.Sin(a) * len), p);
            }
        }
    }
}
