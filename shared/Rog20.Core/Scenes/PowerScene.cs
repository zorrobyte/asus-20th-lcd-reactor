using System.Diagnostics;
using SkiaSharp;
using static Rog20Monitor.Gfx;

namespace Rog20Monitor;

/// <summary>
/// Where the watts go: two streams of energy leave a power source and flow into the CPU and the GPU, each as
/// thick and as fast as the power it carries. Also the combined CPU + GPU draw, two minutes of GPU power and an
/// estimate of the energy used since the engine started showing this scene.
/// </summary>
public sealed class PowerScene : IScene
{
    private const int W = Panels.W, H = Panels.H;
    private const float GpuMax = 600, CpuMax = 230;   // full-scale bars, as on the monitor scene
    private const int Particles = 44;

    public string Id => "power";
    public string Name => "Power";
    public string Description => "Live energy streams into the CPU and GPU, sized by their watts, with total CPU + GPU draw, GPU power history and an estimate of the energy used this session.";
    public SceneTargets Targets => SceneTargets.Both;
    public int Order => 41;

    // ---------------------------------------------------------------- animation and energy state
    /// <summary>Per target: the two targets are drawn on different threads.</summary>
    private sealed class FlowState
    {
        public readonly AnimClock Clock = new();
        public float CpuPhase, GpuPhase;
    }

    private static readonly FlowState GpuFlow = new(), AioFlow = new();

    // Particle layout: position along the stream, lateral offset, size and visibility threshold (0..1 each).
    private static readonly (float Offset, float Lane, float Size, float Gate)[] Dots = MakeDots();

    private static (float, float, float, float)[] MakeDots()
    {
        var rng = new Random(41);
        return Enumerable.Range(0, Particles).Select(i => (
            (i + rng.NextSingle() * 0.6f) / Particles, rng.NextSingle(), rng.NextSingle(), rng.NextSingle())).ToArray();
    }

    // Energy since the scene was first drawn, shared by both targets (trapezoid rule over wall time).
    private static readonly object EnergyGate = new();
    private static readonly Stopwatch EnergyClock = Stopwatch.StartNew();
    private static double _energyJ, _seconds, _lastT = -1, _lastW;

    private static (double Wh, double Seconds) Integrate(float watts)
    {
        lock (EnergyGate)
        {
            double t = EnergyClock.Elapsed.TotalSeconds;
            if (_lastT >= 0)
            {
                double dt = t - _lastT;
                // A long gap means the PC slept or the engine stalled; don't invent energy for it.
                if (dt < 600)
                {
                    _energyJ += (_lastW + watts) / 2 * dt;
                    _seconds += dt;
                }
            }
            _lastT = t;
            _lastW = watts;
            return (_energyJ / 3600, _seconds);
        }
    }

    private readonly record struct Reading(float Cpu, float Gpu, float CpuF, float GpuF, string Total, string What, double Wh, double Sec);

    private static Reading Read(DashboardState st)
    {
        var s = st.Now;
        bool hasC = !float.IsNaN(s.CpuPower), hasG = !float.IsNaN(s.GpuPower);
        float cpu = hasC ? Math.Max(s.CpuPower, 0) : 0, gpu = hasG ? Math.Max(s.GpuPower, 0) : 0;
        var (wh, sec) = Integrate(cpu + gpu);
        string what = hasC && hasG ? "CPU + GPU" : hasG ? "GPU ONLY" : hasC ? "CPU ONLY" : "NO SENSORS";
        return new Reading(cpu, gpu, st.Ease("pwCpu", cpu / GpuMax), st.Ease("pwGpu", gpu / GpuMax),
            hasC || hasG ? F0(cpu + gpu) : "--", what, wh, sec);
    }

    // ---------------------------------------------------------------- Astral RTX 5090 panel
    public void DrawGpu(SKCanvas c, DashboardState st)
    {
        var s = st.Now;
        var r = Read(st);
        Background(c, W, H);
        Header(c, 100);

        // Source: the total draw and the session energy.
        var src = new SKRect(48, 140, 700, 800);
        Card(c, src, "SYSTEM DRAW");
        Value(c, r.Total, "W", 100, 410, 180, Text);
        Split(c, new SKRect(100, 448, 610, 480), r);
        Label(c, r.What, 100, 545, 48, Dim);
        Label(c, "SESSION", 100, 630, 50, Gold, bold: true);
        Label(c, Duration(r.Sec), 648, 630, 46, Dim, SKTextAlign.Right);
        var (ev, eu) = Energy(r.Wh);
        Value(c, ev, eu, 100, 755, 120, Text);

        // Consumers
        var cpuCard = new SKRect(1460, 140, 2192, 460);
        var gpuCard = new SKRect(1460, 480, 2192, 800);
        Consumer(c, st, cpuCard, "CPU", "", s.CpuPower, r.Cpu + r.Gpu, CpuMax, Cool, "pwCpuBar", 88, 238, 262);
        Consumer(c, st, gpuCard, "GPU", "", s.GpuPower, r.Cpu + r.Gpu, GpuMax, Gold, "pwGpuBar", 88, 238, 262);

        Flow(c, GpuFlow, new SKPoint(src.Right, 470), new SKPoint(cpuCard.Left, cpuCard.MidY),
            new SKPoint(gpuCard.Left, gpuCard.MidY), r, 1f);
        Hub(c, new SKPoint(src.Right, 470));

        // History
        History(c, st, new SKRect(48, 832, 2192, 1048), new SKRect(460, 862, 2160, 1022), 905, 965, 1025, 44);
    }

    // ---------------------------------------------------------------- Ryujin AIO pair
    public void DrawAio(SKCanvas c, DashboardState st)
    {
        var s = st.Now;
        var r = Read(st);
        Background(c, W, H * 2);

        // Top screen: totals and history.
        Header(c, 100);
        var tot = new SKRect(48, 140, 1100, 640);
        Card(c, tot, "SYSTEM DRAW");
        Value(c, r.Total, "W", 110, 458, 240, Text);
        Split(c, new SKRect(110, 500, 1040, 536), r);
        Label(c, r.What, 110, 604, 52, Dim);

        var ses = new SKRect(1132, 140, 2192, 640);
        Card(c, ses, "SESSION ENERGY");
        var (ev, eu) = Energy(r.Wh);
        Value(c, ev, eu, 1194, 458, 180, Text);
        string avg = r.Sec > 1 ? F0((float)(r.Wh * 3600 / r.Sec)) + " W AVG" : "-- W AVG";
        Label(c, $"{avg}  ·  {Duration(r.Sec)}", 1194, 604, 52, Dim);

        History(c, st, new SKRect(48, 672, 2192, 1040), new SKRect(560, 704, 2150, 1010), 790, 880, 970, 50);

        // Bottom screen: the power flow (kept clear of the seam at y = 1080).
        c.Save();
        c.Translate(0, H);
        var psu = new SKPoint(300, 540);
        Source(c, AioFlow, psu, r);
        var cpuCard = new SKRect(1320, 40, 2192, 520);
        var gpuCard = new SKRect(1320, 560, 2192, 1040);
        Consumer(c, st, cpuCard, "CPU", "PACKAGE", s.CpuPower, r.Cpu + r.Gpu, CpuMax, Cool, "pwCpuBarA", 110, 330, 380);
        Consumer(c, st, gpuCard, "GPU", "BOARD", s.GpuPower, r.Cpu + r.Gpu, GpuMax, Gold, "pwGpuBarA", 110, 330, 380);
        Flow(c, AioFlow, new SKPoint(psu.X + 150, psu.Y), new SKPoint(cpuCard.Left, cpuCard.MidY),
            new SKPoint(gpuCard.Left, gpuCard.MidY), r, 1.25f);
        c.Restore();
    }

    // ---------------------------------------------------------------- pieces
    private static void Header(SKCanvas c, float y)
    {
        float w = Label(c, "POWER", 60, y, 68, Gold, bold: true);
        Label(c, "WHERE THE WATTS GO", 60 + w + 36, y, 46, Dim);
        Label(c, SceneClock.Now.ToString("HH:mm"), W - 60, y, 68, Text, SKTextAlign.Right, bold: true);
    }

    /// <summary>A card for one consumer: name, watts, share of the total and a bar against its usual maximum.</summary>
    private static void Consumer(SKCanvas c, DashboardState st, SKRect r, string name, string part, float watts,
        float total, float max, SKColor color, string key, float yLabel, float yValue, float yBar)
    {
        Card(c, r);
        float x = r.Left + 64, right = r.Right - 56;
        using (var tag = new SKPaint { Color = color, IsAntialias = true })
            c.DrawRoundRect(new SKRect(r.Left + 36, r.Top + yLabel - 44, r.Left + 46, r.Top + yLabel + 4), 4, 4, tag);
        float w = Label(c, name, x, r.Top + yLabel, 56, color, bold: true);
        if (part.Length > 0) Label(c, part, x + w + 20, r.Top + yLabel, 46, Dim);
        string share = float.IsNaN(watts) || total <= 0 ? "--" : F0(100 * watts / total);
        float sw = Label(c, share + "%", right, r.Top + yLabel, 60, Text, SKTextAlign.Right, bold: true);
        Label(c, "OF TOTAL", right - sw - 18, r.Top + yLabel, 46, Dim, SKTextAlign.Right);
        float size = r.Height > 400 ? 210 : 150;
        Value(c, F0(watts), "W", x, r.Top + yValue, size, Text);
        Bar(c, new SKRect(x, r.Top + yBar, right, r.Top + yBar + 32), st.Ease(key, watts / max), color);
    }

    /// <summary>The power source on the AIO: a bolt in a ring that pulses with the total draw.</summary>
    private static void Source(SKCanvas c, FlowState f, SKPoint p, Reading r)
    {
        float load = Math.Clamp((r.CpuF + r.GpuF), 0, 1);
        float t = f.Clock.Time;
        float pulse = 0.5f + 0.5f * MathF.Sin(t * (2 + 6 * load));
        using (var glow = new SKPaint
        {
            Shader = SKShader.CreateRadialGradient(p, 330, [Gold.WithAlpha((byte)(40 + 50 * load * pulse)), SKColors.Transparent], SKShaderTileMode.Clamp),
        })
            c.DrawCircle(p, 330, glow);
        using var fill = new SKPaint { Color = CardFill, IsAntialias = true };
        c.DrawCircle(p, 150, fill);
        using var ring = new SKPaint { Color = GoldDim, IsStroke = true, StrokeWidth = 10, IsAntialias = true };
        c.DrawCircle(p, 150, ring);
        // Rotating arc: speed follows the total draw.
        ring.Color = Gold;
        ring.StrokeWidth = 12;
        ring.StrokeCap = SKStrokeCap.Round;
        float a = t * (40 + 260 * load) % 360;
        var box = new SKRect(p.X - 150, p.Y - 150, p.X + 150, p.Y + 150);
        c.DrawArc(box, a, 70, false, ring);
        c.DrawArc(box, a + 180, 70, false, ring);
        Bolt(c, p, 1.0f, Gold);
        Label(c, "PSU", p.X, p.Y + 250, 60, Gold, SKTextAlign.Center, bold: true);
        Label(c, "OUTPUT", p.X, p.Y + 315, 46, Dim, SKTextAlign.Center);
    }

    /// <summary>Where the streams leave the system-draw card on the GPU panel: a small bolt badge.</summary>
    private static void Hub(SKCanvas c, SKPoint p)
    {
        using var fill = new SKPaint { Color = CardFill, IsAntialias = true };
        c.DrawCircle(p, 54, fill);
        using var ring = new SKPaint { Color = Gold, IsStroke = true, StrokeWidth = 8, IsAntialias = true };
        c.DrawCircle(p, 54, ring);
        Bolt(c, p, 0.42f, Gold);
    }

    private static readonly SKPoint[] BoltShape =
        [new(18, -92), new(-50, 12), new(-4, 12), new(-20, 92), new(50, -14), new(4, -14)];

    private static void Bolt(SKCanvas c, SKPoint p, float scale, SKColor color)
    {
        var b = new SKPathBuilder();
        for (int i = 0; i < BoltShape.Length; i++)
        {
            var q = new SKPoint(p.X + BoltShape[i].X * scale, p.Y + BoltShape[i].Y * scale);
            if (i == 0) b.MoveTo(q); else b.LineTo(q);
        }
        b.Close();
        using var path = b.Detach();
        using var paint = new SKPaint { Color = color, IsAntialias = true };
        c.DrawPath(path, paint);
    }

    /// <summary>
    /// Two ribbons leave <paramref name="from"/> as one trunk and split toward the CPU and the GPU. Ribbon width
    /// and particle speed and density follow the watts on one shared scale, so the widths compare honestly.
    /// </summary>
    private static void Flow(SKCanvas c, FlowState f, SKPoint from, SKPoint toCpu, SKPoint toGpu, Reading r, float scale)
    {
        f.Clock.Tick();
        float wc = (8 + 110 * r.CpuF) * scale, wg = (8 + 110 * r.GpuF) * scale;
        f.CpuPhase = (f.CpuPhase + f.Clock.Dt * (0.12f + 0.75f * r.CpuF)) % 1f;
        f.GpuPhase = (f.GpuPhase + f.Clock.Dt * (0.12f + 0.75f * r.GpuF)) % 1f;

        var cs = new SKPoint(from.X, from.Y - wg / 2);
        var gs = new SKPoint(from.X, from.Y + wc / 2);
        Stream(c, cs, toCpu, wc, Cool, f.CpuPhase, r.CpuF, scale);
        Stream(c, gs, toGpu, wg, Gold, f.GpuPhase, r.GpuF, scale);

        Port(c, toCpu, Cool, scale);
        Port(c, toGpu, Gold, scale);
    }

    private static void Stream(SKCanvas c, SKPoint a, SKPoint b, float width, SKColor color, float phase, float frac, float scale)
    {
        float dx = (b.X - a.X) * 0.55f;
        SKPoint p1 = new(a.X + dx, a.Y), p2 = new(b.X - dx, b.Y);
        var pb = new SKPathBuilder();
        pb.MoveTo(a);
        pb.CubicTo(p1, p2, b);
        using var path = pb.Detach();

        using var ribbon = new SKPaint
        {
            IsStroke = true, StrokeWidth = width, IsAntialias = true, StrokeCap = SKStrokeCap.Butt,
            Shader = SKShader.CreateLinearGradient(a, b, [GoldDim.WithAlpha(110), color.WithAlpha(70)], SKShaderTileMode.Clamp),
        };
        c.DrawPath(path, ribbon);
        using var core = new SKPaint { Color = color.WithAlpha(150), IsStroke = true, StrokeWidth = 4 * scale, IsAntialias = true };
        c.DrawPath(path, core);

        // Particles: denser and larger with more watts; each fades in at its own threshold.
        float density = 0.12f + 0.88f * Math.Clamp(frac * 1.6f, 0, 1);
        var hot = Lerp(color, SKColors.White, 0.45f);
        using var dot = new SKPaint { IsAntialias = true };
        foreach (var d in Dots)
        {
            float vis = Math.Clamp((density - d.Gate) * 8, 0, 1);
            if (vis <= 0) continue;
            float u = (d.Offset + phase) % 1f;
            var (pt, n) = Bezier(a, p1, p2, b, u);
            float lane = (d.Lane - 0.5f) * width * 0.75f;
            var q = new SKPoint(pt.X + n.X * lane, pt.Y + n.Y * lane);
            // Fade in at the source and out at the port.
            float edge = Math.Clamp(Math.Min(u, 1 - u) * 10, 0, 1) * vis;
            float rad = (6 + 5 * d.Size + 4 * frac) * scale;
            dot.Color = color.WithAlpha((byte)(70 * edge));
            c.DrawCircle(q, rad * 2.1f, dot);
            dot.Color = hot.WithAlpha((byte)(255 * edge));
            c.DrawCircle(q, rad, dot);
        }
    }

    /// <summary>Point and unit normal of a cubic Bezier at <paramref name="t"/>.</summary>
    private static (SKPoint, SKPoint) Bezier(SKPoint a, SKPoint b, SKPoint c, SKPoint d, float t)
    {
        float u = 1 - t;
        float x = u * u * u * a.X + 3 * u * u * t * b.X + 3 * u * t * t * c.X + t * t * t * d.X;
        float y = u * u * u * a.Y + 3 * u * u * t * b.Y + 3 * u * t * t * c.Y + t * t * t * d.Y;
        float tx = 3 * u * u * (b.X - a.X) + 6 * u * t * (c.X - b.X) + 3 * t * t * (d.X - c.X);
        float ty = 3 * u * u * (b.Y - a.Y) + 6 * u * t * (c.Y - b.Y) + 3 * t * t * (d.Y - c.Y);
        float len = MathF.Max(MathF.Sqrt(tx * tx + ty * ty), 1e-3f);
        return (new SKPoint(x, y), new SKPoint(-ty / len, tx / len));
    }

    private static void Port(SKCanvas c, SKPoint p, SKColor color, float scale)
    {
        using var fill = new SKPaint { Color = Bg, IsAntialias = true };
        using var ring = new SKPaint { Color = color, IsStroke = true, StrokeWidth = 8 * scale, IsAntialias = true };
        c.DrawCircle(p, 26 * scale, fill);
        c.DrawCircle(p, 26 * scale, ring);
        fill.Color = color;
        c.DrawCircle(p, 10 * scale, fill);
    }

    private static void History(SKCanvas c, DashboardState st, SKRect card, SKRect graph, float y1, float y2, float y3, float size)
    {
        Card(c, card);
        var data = st.GpuPower.ToArray();
        float peak = float.NaN, sum = 0;
        int n = 0;
        foreach (var v in data)
        {
            if (float.IsNaN(v)) continue;
            peak = float.IsNaN(peak) ? v : Math.Max(peak, v);
            sum += v;
            n++;
        }
        Label(c, "GPU POWER", card.Left + 42, y1, size + 4, Gold, bold: true);
        Label(c, "LAST 2 MIN", card.Left + 42, y2, size, Dim);
        Label(c, $"PEAK {F0(peak)} W", card.Left + 42, y3, size, Text);

        // Gridlines at 200 W steps.
        using var grid = new SKPaint { Color = Track, StrokeWidth = 4, IsAntialias = true };
        for (int w = 200; w < GpuMax; w += 200)
        {
            float y = graph.Bottom - w / GpuMax * graph.Height;
            c.DrawLine(graph.Left, y, graph.Right, y, grid);
        }
        c.DrawLine(graph.Left, graph.Bottom, graph.Right, graph.Bottom, grid);
        Spark(c, graph, data, GpuMax, Gold);
    }

    /// <summary>One bar split into the CPU (blue) and GPU (gold) shares of the total.</summary>
    private static void Split(SKCanvas c, SKRect r, Reading rd)
    {
        float rad = r.Height / 2;
        using var p = new SKPaint { Color = Track, IsAntialias = true };
        c.DrawRoundRect(r, rad, rad, p);
        float sum = rd.CpuF + rd.GpuF;
        if (sum <= 0.001f) return;
        float mid = r.Left + r.Width * rd.CpuF / sum;
        c.Save();
        using (var clip = new SKRoundRect(r, rad, rad)) c.ClipRoundRect(clip, antialias: true);
        p.Color = Cool;
        c.DrawRect(new SKRect(r.Left, r.Top, mid - 4, r.Bottom), p);
        p.Color = Gold;
        c.DrawRect(new SKRect(mid + 4, r.Top, r.Right, r.Bottom), p);
        c.Restore();
    }

    private static (string, string) Energy(double wh)
    {
        if (wh < 10) return (wh.ToString("0.00"), "Wh");
        if (wh < 100) return (wh.ToString("0.0"), "Wh");
        if (wh < 1000) return (wh.ToString("0"), "Wh");
        return ((wh / 1000).ToString(wh < 10000 ? "0.00" : "0.0"), "kWh");
    }

    private static string Duration(double sec)
    {
        if (sec < 60) return $"{sec:0} S";
        if (sec < 3600) return $"{(int)(sec / 60)} MIN";
        return $"{(int)(sec / 3600)} H {(int)(sec % 3600 / 60):00} MIN";
    }
}
