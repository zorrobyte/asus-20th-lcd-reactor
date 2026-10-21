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
    // ---------------------------------------------------------------- AIO: reactor core across both screens
    private sealed class ReactorState
    {
        public readonly AnimClock Clock = new();
        public float Spin, Pulse;
        public readonly (float Radius, float Angle, float Speed, float Size, float Twinkle)[] Motes = MakeMotes();

        private static (float, float, float, float, float)[] MakeMotes()
        {
            var rng = new Random(20);
            return Enumerable.Range(0, 260).Select(_ => (
                220f + MathF.Pow(rng.NextSingle(), 0.7f) * 900f,
                rng.NextSingle() * MathF.Tau,
                (0.05f + rng.NextSingle() * 0.25f) * (rng.Next(2) == 0 ? 1 : -1),
                2f + rng.NextSingle() * 5f,
                rng.NextSingle() * MathF.Tau)).ToArray();
        }
    }

    private static readonly ReactorState Reactor = new();

    public static void ReactorAio(SKCanvas c, DashboardState st)
    {
        var s = st.Now;
        var r = Reactor;
        r.Clock.Tick();
        float load = float.IsNaN(s.CpuLoad) ? 0 : s.CpuLoad / 100f;
        float energy = 0.25f + load * 1.5f;
        r.Spin += r.Clock.Dt * energy;
        r.Pulse += r.Clock.Dt * (1.2f + load * 5f);

        var center = new SKPoint(W / 2f, H); // on the seam between the two screens
        var heat = Heat(s.CpuTemp, 35, 70, 90);

        c.Clear(Bg);
        using (var glow = new SKPaint
        {
            Shader = SKShader.CreateRadialGradient(center, 1100,
                [heat.WithAlpha((byte)(60 + 60 * load)), Gold.WithAlpha(18), SKColors.Transparent], [0, 0.45f, 1], SKShaderTileMode.Clamp),
        })
            c.DrawRect(0, 0, W, H * 2, glow);

        // Orbiting motes
        using (var mote = new SKPaint { IsAntialias = true })
        {
            foreach (var m in r.Motes)
            {
                float a = m.Angle + r.Spin * m.Speed * 3;
                var p = new SKPoint(center.X + MathF.Cos(a) * m.Radius, center.Y + MathF.Sin(a) * m.Radius * 0.92f);
                float tw = 0.5f + 0.5f * MathF.Sin(r.Clock.Time * 2 + m.Twinkle);
                mote.Color = Lerp(Gold, Text, tw * 0.4f).WithAlpha((byte)(70 + 150 * tw));
                c.DrawCircle(p, m.Size, mote);
            }
        }

        // Outer tick ring, counter-rotating
        using (var tick = new SKPaint { Color = GoldDim, StrokeWidth = 4, IsAntialias = true, StrokeCap = SKStrokeCap.Round })
        {
            for (int i = 0; i < 120; i++)
            {
                float a = i * MathF.Tau / 120 - r.Spin * 0.3f;
                float len = i % 10 == 0 ? 46 : 20;
                var dir = new SKPoint(MathF.Cos(a), MathF.Sin(a));
                c.DrawLine(center.X + dir.X * 640, center.Y + dir.Y * 640, center.X + dir.X * (640 + len), center.Y + dir.Y * (640 + len), tick);
            }
        }

        // Thread ring: one segment per logical thread, brightness = load
        int n = s.CoreLoads.Length;
        if (n > 0)
        {
            var rect = new SKRect(center.X - 470, center.Y - 470, center.X + 470, center.Y + 470);
            float seg = 360f / n;
            using var track = new SKPaint { Color = Track, IsStroke = true, StrokeWidth = 46, IsAntialias = true };
            using var lit = new SKPaint { IsStroke = true, StrokeWidth = 46, IsAntialias = true };
            using var bloom = new SKPaint { IsStroke = true, StrokeWidth = 80, IsAntialias = true, MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 18) };
            float start = r.Spin * 12;
            for (int i = 0; i < n; i++)
            {
                float a0 = start + i * seg, sweep = seg - 2.2f;
                c.DrawArc(rect, a0, sweep, false, track);
                float f = st.Ease($"rx{i}", s.CoreLoads[i] / 100f);
                if (f < 0.03f) continue;
                var col = Heat(s.CoreLoads[i], 0, 50, 100);
                bloom.Color = col.WithAlpha((byte)(120 * f));
                lit.Color = col.WithAlpha((byte)(90 + 165 * f));
                c.DrawArc(rect, a0, sweep, false, bloom);
                c.DrawArc(rect, a0, sweep, false, lit);
            }
        }

        // Inner dashed ring
        using (var dash = new SKPaint
        {
            Color = Gold.WithAlpha(170), IsStroke = true, StrokeWidth = 10, IsAntialias = true,
            PathEffect = SKPathEffect.CreateDash([60, 34], r.Spin * 120),
        })
            c.DrawCircle(center, 330, dash);

        // Core
        float pulse = 0.5f + 0.5f * MathF.Sin(r.Pulse * 2);
        float coreR = 170 + 18 * pulse + 40 * load;
        using (var halo = new SKPaint { Color = heat.WithAlpha((byte)(110 + 80 * pulse)), MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 70), IsAntialias = true })
            c.DrawCircle(center, coreR * 1.25f, halo);
        using (var core = new SKPaint
        {
            IsAntialias = true,
            Shader = SKShader.CreateRadialGradient(center, coreR, [SKColors.White, Lerp(heat, SKColors.White, 0.35f), heat], [0, 0.35f, 1], SKShaderTileMode.Clamp),
        })
            c.DrawCircle(center, coreR, core);

        // Overlays: top screen = CPU, bottom screen = cooling and memory
        Label(c, "CPU", 90, 120, 56, Gold, bold: true);
        Value(c, F0(s.CpuTemp), "°C", 90, 340, 230, Text);
        Label(c, "LOAD " + F0(s.CpuLoad) + "%", 96, 440, 60, Dim, bold: true);
        Label(c, "POWER", W - 90, 120, 56, Gold, SKTextAlign.Right, bold: true);
        Value(c, F0(s.CpuPower), "W", W - 90, 340, 230, Text, SKTextAlign.Right);
        Label(c, (float.IsNaN(s.CpuClock) ? "--" : (s.CpuClock / 1000f).ToString("0.00")) + " GHz", W - 96, 440, 60, Dim, SKTextAlign.Right, bold: true);

        Label(c, "PUMP", 90, H * 2 - 400, 56, Gold, bold: true);
        Value(c, F0(s.PumpRpm), "RPM", 90, H * 2 - 190, 200, Cool);
        Label(c, "MEMORY", W - 90, H * 2 - 400, 56, Gold, SKTextAlign.Right, bold: true);
        Value(c, F1(s.RamUsedGb), "GB", W - 90, H * 2 - 190, 200, Text, SKTextAlign.Right);
        Label(c, DateTime.Now.ToString("HH:mm"), W / 2f, H * 2 - 90, 90, Text, SKTextAlign.Center, bold: true);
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
        Label(c, DateTime.Now.ToString("HH:mm"), W / 2f, 1010, 64, Dim, SKTextAlign.Center, bold: true);
    }
}
