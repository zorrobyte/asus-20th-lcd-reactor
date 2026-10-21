using System.Diagnostics;
using SkiaSharp;
using static Rog20Monitor.Gfx;

namespace Rog20Monitor;

/// <summary>
/// Clock for one animated canvas. Motion advances by phase (speed x elapsed time) rather than
/// absolute time, so speeds can follow live load without things jumping.
/// </summary>
public sealed class AnimClock
{
    private readonly Stopwatch _sw = Stopwatch.StartNew();
    private double _last;

    public float Time { get; private set; }
    public float Dt { get; private set; }

    public void Tick()
    {
        double now = _sw.Elapsed.TotalSeconds;
        Dt = (float)Math.Min(now - _last, 0.25);
        _last = now;
        Time = (float)now;
    }
}

/// <summary>Animated "theme" scenes with live stats overlaid.</summary>
public static partial class Panels
{
    // ---------------------------------------------------------------- AIO: instrument dial across both screens
    private sealed class ReactorState
    {
        public readonly AnimClock Clock = new();
        public float Spin;
        public readonly (float X, float Y, float Vx, float Vy, float Size, float Phase)[] Dust = MakeDust();

        private static (float, float, float, float, float, float)[] MakeDust()
        {
            var rng = new Random(20);
            return Enumerable.Range(0, 70).Select(_ => (
                rng.NextSingle() * W, rng.NextSingle() * H * 2,
                (rng.NextSingle() - 0.5f) * 14, -4 - rng.NextSingle() * 10,
                1.5f + rng.NextSingle() * 2.5f, rng.NextSingle() * MathF.Tau)).ToArray();
        }
    }

    private static readonly ReactorState Reactor = new();

    /// <summary>Dial rotation speed in radians/s: a slow drift that quickens under CPU load.</summary>
    public static float ReactorSpinRate(Snapshot s) => 0.04f + (float.IsNaN(s.CpuLoad) ? 0 : s.CpuLoad / 100f) * 0.5f;

    /// <summary>
    /// When set (on the screens), supplies the dial rotation from the PC instead of integrating it locally,
    /// so the top and bottom AIO halves of the dial stay aligned across the seam.
    /// </summary>
    public static Func<float>? ReactorSpinSource { get; set; }

    /// <summary>
    /// A precision-instrument dial centred on the seam between the two AIO screens: a rotating tick bezel,
    /// one fine radial bar per CPU thread (length = load), a CPU temperature arc, and the seam itself drawn
    /// as the dial's divider, with temperature above it and package power below it so no number is cut.
    /// </summary>
    public static void ReactorAio(SKCanvas c, DashboardState st)
    {
        var s = st.Now;
        var r = Reactor;
        r.Clock.Tick();
        float load = float.IsNaN(s.CpuLoad) ? 0 : s.CpuLoad / 100f;
        r.Spin = ReactorSpinSource?.Invoke() ?? r.Spin + r.Clock.Dt * ReactorSpinRate(s);

        var center = new SKPoint(W / 2f, H);
        // Gold until the CPU runs hot, then towards red; the cool blue of the dashboards would clash here.
        var heat = float.IsNaN(s.CpuTemp) || s.CpuTemp <= 70 ? Gold : Lerp(Gold, Hot, Math.Clamp((s.CpuTemp - 70) / 20, 0, 1));
        float tempFrac = st.Ease("dialT", s.CpuTemp / 95f);

        c.Clear(Bg);
        using (var glow = new SKPaint
        {
            Shader = SKShader.CreateRadialGradient(center, 1000,
                [Gold.WithAlpha((byte)(22 + 30 * load)), SKColors.Transparent], SKShaderTileMode.Clamp),
        })
            c.DrawRect(0, 0, W, H * 2, glow);

        // Dust: a few faint specks drifting upward.
        using (var dust = new SKPaint { IsAntialias = true })
        {
            for (int i = 0; i < r.Dust.Length; i++)
            {
                ref var d = ref r.Dust[i];
                d.X = (d.X + d.Vx * r.Clock.Dt + W) % W;
                d.Y += d.Vy * r.Clock.Dt * (1 + load * 2);
                if (d.Y < 0) d.Y += H * 2;
                float tw = 0.5f + 0.5f * MathF.Sin(r.Clock.Time * 0.8f + d.Phase);
                dust.Color = Gold.WithAlpha((byte)(25 + 45 * tw));
                c.DrawCircle(d.X, d.Y, d.Size, dust);
            }
        }

        using var hair = new SKPaint { IsStroke = true, IsAntialias = true, StrokeCap = SKStrokeCap.Round };

        // Bezel: hairline ring with 120 ticks, slowly counter-rotating.
        hair.Color = GoldDim; hair.StrokeWidth = 3;
        c.DrawCircle(center, 900, hair);
        for (int i = 0; i < 120; i++)
        {
            float a = i * MathF.Tau / 120 - r.Spin * 0.35f;
            float len = i % 10 == 0 ? 44 : i % 5 == 0 ? 26 : 14;
            hair.StrokeWidth = i % 10 == 0 ? 5 : 3;
            hair.Color = i % 10 == 0 ? Gold.WithAlpha(200) : GoldDim;
            var u = new SKPoint(MathF.Cos(a), MathF.Sin(a));
            c.DrawLine(center.X + u.X * (900 - len), center.Y + u.Y * (900 - len), center.X + u.X * 900, center.Y + u.Y * 900, hair);
        }

        // Thread sunburst: one fine bar per logical thread, rotating with the spin.
        int n = s.CoreLoads.Length;
        using (var bar = new SKPaint { IsStroke = true, IsAntialias = true, StrokeCap = SKStrokeCap.Round, StrokeWidth = 12 })
        {
            const float inner = 600, maxLen = 230;
            for (int i = 0; i < n; i++)
            {
                float a = i * MathF.Tau / n + r.Spin - MathF.PI / 2;
                float f = st.Ease($"rx{i}", s.CoreLoads[i] / 100f);
                float len = 18 + maxLen * f;
                var u = new SKPoint(MathF.Cos(a), MathF.Sin(a));
                var p0 = new SKPoint(center.X + u.X * inner, center.Y + u.Y * inner);
                var p1 = new SKPoint(center.X + u.X * (inner + len), center.Y + u.Y * (inner + len));
                var tip = f > 0.6f ? Lerp(Gold, Hot, (f - 0.6f) / 0.4f) : Gold;
                bar.Shader = SKShader.CreateLinearGradient(p0, p1, [GoldDim, tip], SKShaderTileMode.Clamp);
                c.DrawLine(p0, p1, bar);
                bar.Shader.Dispose();
                bar.Shader = null;
            }
        }

        // Inner rings and the temperature arc (270 degrees, open at the bottom-left like a gauge).
        hair.Color = Gold.WithAlpha(120); hair.StrokeWidth = 3;
        c.DrawCircle(center, 560, hair);
        var arcRect = new SKRect(center.X - 500, center.Y - 500, center.X + 500, center.Y + 500);
        using (var track = new SKPaint { Color = Track, IsStroke = true, StrokeWidth = 16, IsAntialias = true, StrokeCap = SKStrokeCap.Round })
            c.DrawArc(arcRect, 135, 270, false, track);
        if (tempFrac > 0.01f)
        {
            using var arcGlow = new SKPaint
            {
                Color = heat.WithAlpha(90), IsStroke = true, StrokeWidth = 34, IsAntialias = true, StrokeCap = SKStrokeCap.Round,
                MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 14),
            };
            using var arc = new SKPaint { Color = heat, IsStroke = true, StrokeWidth = 16, IsAntialias = true, StrokeCap = SKStrokeCap.Round };
            c.DrawArc(arcRect, 135, 270 * Math.Clamp(tempFrac, 0, 1), false, arcGlow);
            c.DrawArc(arcRect, 135, 270 * Math.Clamp(tempFrac, 0, 1), false, arc);
        }

        // The seam: the physical gap between the screens, drawn as the dial's divider.
        using (var seam = new SKPaint
        {
            IsAntialias = true, StrokeWidth = 3,
            Shader = SKShader.CreateLinearGradient(new SKPoint(center.X - 420, 0), new SKPoint(center.X + 420, 0),
                [SKColors.Transparent, Gold.WithAlpha(150), SKColors.Transparent], SKShaderTileMode.Clamp),
        })
            c.DrawLine(center.X - 420, H, center.X + 420, H, seam);

        // Dial readouts: temperature above the seam, package power below it.
        Label(c, "CPU", center.X, H - 330, 54, Gold, SKTextAlign.Center, bold: true);
        Value(c, F0(s.CpuTemp), "°C", center.X, H - 70, 250, Text, SKTextAlign.Center);
        Value(c, F0(s.CpuPower), "W", center.X, H + 250, 200, Text, SKTextAlign.Center);
        Label(c, "PACKAGE POWER", center.X, H + 340, 48, Dim, SKTextAlign.Center, bold: true);

        // Corners
        Corner(c, 90, 130, "LOAD", F0(s.CpuLoad), "%", SKTextAlign.Left);
        Corner(c, W - 90, 130, "CLOCK", float.IsNaN(s.CpuClock) ? "--" : (s.CpuClock / 1000f).ToString("0.00"), "GHz", SKTextAlign.Right);
        Corner(c, 90, H * 2 - 250, "PUMP", F0(s.PumpRpm), "RPM", SKTextAlign.Left);
        Corner(c, W - 90, H * 2 - 250, "MEMORY", F1(s.RamUsedGb), "GB", SKTextAlign.Right);
        Label(c, SceneClock.Now.ToString("HH:mm"), center.X, H * 2 - 80, 72, Dim, SKTextAlign.Center, bold: true);
    }

    /// <summary>Small gold label with a thin rule under it and the value below.</summary>
    private static void Corner(SKCanvas c, float x, float y, string label, string value, string unit, SKTextAlign align)
    {
        float w = Label(c, label, x, y, 50, Gold, align, bold: true);
        using var rule = new SKPaint { Color = GoldDim, StrokeWidth = 3, IsAntialias = true };
        float x0 = align == SKTextAlign.Right ? x - Math.Max(w, 220) : x;
        c.DrawLine(x0, y + 22, x0 + Math.Max(w, 220), y + 22, rule);
        Value(c, value, unit, x, y + 170, 140, Text, align);
    }

    // ---------------------------------------------------------------- Astral 5090 panel: warp streaks
    private sealed class WarpState
    {
        public readonly AnimClock Clock = new();
        public readonly (float X, float Y, float Speed, float Length, float Width, float Bright)[] Streaks = Make();

        private static (float, float, float, float, float, float)[] Make()
        {
            var rng = new Random(2026);
            return Enumerable.Range(0, 150).Select(_ => (
                rng.NextSingle() * (W + 900) - 450, rng.NextSingle() * (H + 400) - 200,
                0.5f + rng.NextSingle(), 120 + rng.NextSingle() * 380, 2 + rng.NextSingle() * 7, rng.NextSingle())).ToArray();
        }
    }

    private static readonly WarpState Warp = new();

    public static void WarpGpu(SKCanvas c, DashboardState st)
    {
        var s = st.Now;
        var w = Warp;
        w.Clock.Tick();
        float load = float.IsNaN(s.GpuLoad) ? 0 : s.GpuLoad / 100f;
        float speed = 120 + 2200 * load; // px/s
        var heat = Heat(s.GpuTemp, 35, 65, 85);

        c.Clear(Bg);
        using (var glow = new SKPaint
        {
            Shader = SKShader.CreateRadialGradient(new SKPoint(W * 0.3f, H * 0.55f), W * 0.75f,
                [heat.WithAlpha((byte)(45 + 70 * load)), SKColors.Transparent], SKShaderTileMode.Clamp),
        })
            c.DrawRect(0, 0, W, H, glow);

        // Streaks travel along a shallow diagonal, like the Edition 20 light beams.
        var dir = new SKPoint(MathF.Cos(-0.42f), MathF.Sin(-0.42f));
        using var p = new SKPaint { IsAntialias = true, StrokeCap = SKStrokeCap.Round };
        float spanX = W + 900, spanY = H + 400;
        for (int i = 0; i < w.Streaks.Length; i++)
        {
            ref var k = ref w.Streaks[i];
            k.X += dir.X * speed * k.Speed * w.Clock.Dt;
            k.Y += dir.Y * speed * k.Speed * w.Clock.Dt;
            if (k.X > W + 450) k.X -= spanX;
            if (k.Y < -200) k.Y += spanY;
            float len = k.Length * (0.5f + load);
            var tail = new SKPoint(k.X - dir.X * len, k.Y - dir.Y * len);
            var col = Lerp(Gold, k.Bright > 0.85f ? SKColors.White : heat, 0.35f);
            p.StrokeWidth = k.Width;
            p.Shader = SKShader.CreateLinearGradient(tail, new SKPoint(k.X, k.Y),
                [col.WithAlpha(0), col.WithAlpha((byte)(80 + 150 * k.Bright))], SKShaderTileMode.Clamp);
            c.DrawLine(tail.X, tail.Y, k.X, k.Y, p);
            p.Shader?.Dispose();
            p.Shader = null;
        }

        // Overlays
        Label(c, "RTX 5090", 80, 120, 64, Gold, bold: true);
        Value(c, F0(s.GpuTemp), "°C", 80, 470, 300, Text);
        Label(c, "MEMORY " + F0(s.GpuMemJunction) + "°C", 90, 580, 60, Dim, bold: true);
        Label(c, "POWER", W - 80, 120, 64, Gold, SKTextAlign.Right, bold: true);
        Value(c, F0(s.GpuPower), "W", W - 80, 470, 300, Text, SKTextAlign.Right);
        Label(c, "VRAM " + F1(s.VramUsedMb / 1024f) + " GB", W - 90, 580, 60, Dim, SKTextAlign.Right, bold: true);
        Label(c, "LOAD", 80, 900, 56, Gold, bold: true);
        Bar(c, new SKRect(260, 862, W - 260, 912), st.Ease("warpL", load), Gold);
        Label(c, F0(s.GpuLoad) + "%", W - 80, 900, 64, Text, SKTextAlign.Right, bold: true);
        Label(c, SceneClock.Now.ToString("HH:mm"), W / 2f, 1010, 64, Dim, SKTextAlign.Center, bold: true);
    }
}
