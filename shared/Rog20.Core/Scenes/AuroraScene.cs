using SkiaSharp;
using static Rog20Monitor.Gfx;

namespace Rog20Monitor;

/// <summary>
/// Ambient generative art: curtains of light hanging over a still, dark lake. Each curtain follows the CPU or
/// the GPU: load sets how fast it drifts, how tall its rays reach and how brightly it burns; temperature sets
/// its colour, from cyan when cool through Edition 20 gold to red under heat. Curtains are vertex strips with
/// per-vertex colour (one draw call each, no per-pixel work), and everything moves, so no bright pixel stays put.
/// </summary>
public sealed class AuroraScene : IScene
{
    private const int W = Panels.W, H = Panels.H;
    private const int Cols = 200, Rows = 6;

    public string Id => "aurora";
    public string Name => "Aurora";
    public string Description => "Curtains of light that drift slowly at idle and surge under load, gold when the machine runs warm, cyan when cool and red under heat, over a quiet lake with the time and temperatures.";
    public SceneTargets Targets => SceneTargets.Both;
    public int Order => 48;

    /// <summary>One curtain: where its lower edge hangs, how tall its rays are, and which chip drives it.</summary>
    private readonly record struct Ribbon(bool Gpu, float Base, float Height, float Amp, float Seed, float Bright, float Speed, float Wave);

    private static readonly Ribbon[] GpuRibbons =
    [
        new(false, 470, 360, 46, 1.7f, 0.55f, 0.55f, 0.0019f),
        new(true, 640, 520, 82, 4.1f, 1.00f, 1.00f, 0.0024f),
        new(false, 560, 400, 64, 7.3f, 0.75f, 0.80f, 0.0031f),
        new(true, 735, 300, 50, 2.9f, 0.55f, 1.35f, 0.0037f),
    ];

    private static readonly Ribbon[] AioRibbons =
    [
        new(false, 720, 560, 70, 1.3f, 0.60f, 0.55f, 0.0017f),
        new(true, 1060, 700, 110, 5.2f, 0.80f, 0.85f, 0.0022f),
        new(false, 1290, 900, 140, 3.4f, 1.00f, 1.00f, 0.0027f),
        new(true, 1440, 460, 80, 8.8f, 0.55f, 1.35f, 0.0035f),
    ];

    /// <summary>Animation state for one canvas (the GPU panel and the AIO pair draw on different threads).</summary>
    private sealed class Sky
    {
        public readonly AnimClock Clock = new();
        public readonly float[] Phase = new float[4];
        public float CpuL, CpuT, GpuL, GpuT;
        public bool Primed;
        public readonly SKPoint[] Pos = new SKPoint[Cols * Rows];
        public readonly SKColor[] Col = new SKColor[Cols * Rows];
        public readonly (float X, float Y, float R, float Tw, float Depth)[] Stars;

        public Sky(int seed, float horizon)
        {
            var rng = new Random(seed);
            Stars = Enumerable.Range(0, 90).Select(_ => (
                rng.NextSingle() * W, MathF.Pow(rng.NextSingle(), 1.4f) * horizon * 0.9f,
                2f + rng.NextSingle() * 1.6f, rng.NextSingle() * MathF.Tau, 0.4f + rng.NextSingle())).ToArray();
        }

        /// <summary>Eases readings toward the live ones with a time constant of about two seconds.</summary>
        public void Follow(Snapshot s)
        {
            float cl = Frac(s.CpuLoad), gl = Frac(s.GpuLoad);
            float ct = float.IsNaN(s.CpuTemp) ? 55 : s.CpuTemp, gt = float.IsNaN(s.GpuTemp) ? 55 : s.GpuTemp;
            if (!Primed) { CpuL = cl; GpuL = gl; CpuT = ct; GpuT = gt; Primed = true; return; }
            float k = 1 - MathF.Exp(-Clock.Dt / 2f);
            CpuL += (cl - CpuL) * k; GpuL += (gl - GpuL) * k;
            CpuT += (ct - CpuT) * k; GpuT += (gt - GpuT) * k;
        }

        private static float Frac(float pct) => float.IsNaN(pct) ? 0.2f : Math.Clamp(pct / 100f, 0, 1);
    }

    private static readonly ushort[] Indices = BuildIndices();
    private readonly Sky _gpu = new(48, 880), _aio = new(84, 1690);

    public void DrawGpu(SKCanvas c, DashboardState st)
    {
        Draw(c, st, _gpu, GpuRibbons, H, 880);
        Readout(c, st.Now, 1022, 76, 92);
    }

    /// <summary>One sky across both AIO screens: curtains cross the seam, the lake and readout sit on the bottom screen.</summary>
    public void DrawAio(SKCanvas c, DashboardState st)
    {
        Draw(c, st, _aio, AioRibbons, H * 2, 1690);
        Readout(c, st.Now, H * 2 - 130, 110, 150);
    }

    private static void Draw(SKCanvas c, DashboardState st, Sky sky, Ribbon[] ribbons, int height, float horizon)
    {
        sky.Clock.Tick();
        sky.Follow(st.Now);
        float t = sky.Clock.Time, dt = sky.Clock.Dt;
        for (int i = 0; i < ribbons.Length; i++)
        {
            var rb = ribbons[i];
            float load = rb.Gpu ? sky.GpuL : sky.CpuL;
            sky.Phase[i] += dt * rb.Speed * (0.12f + 1.1f * load);
        }

        float loadAll = Math.Max(sky.CpuL, sky.GpuL);
        var warm = Lerp(Edge(sky.CpuT), Edge(sky.GpuT), 0.5f);

        // Sky: a faint night gradient and a low glow on the horizon in the curtains' colour.
        c.Clear(Bg);
        using (var p = new SKPaint
        {
            Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(0, horizon),
                [new SKColor(0x04, 0x05, 0x0C), new SKColor(0x06, 0x06, 0x0C)], SKShaderTileMode.Clamp),
        })
            c.DrawRect(0, 0, W, horizon, p);
        using (var p = new SKPaint
        {
            Shader = SKShader.CreateRadialGradient(new SKPoint(W / 2f, horizon), W * 0.45f,
                [warm.WithAlpha((byte)(10 + 22 * loadAll)), SKColors.Transparent], SKShaderTileMode.Clamp),
        })
            c.DrawRect(0, 0, W, height, p);
        using (var p = new SKPaint { Color = Bg.WithAlpha(200) })
            c.DrawRect(0, horizon, W, height - horizon, p);

        // Stars, drifting with the sky and twinkling.
        using (var p = new SKPaint { IsAntialias = true })
        {
            foreach (var s in sky.Stars)
            {
                float x = ((s.X + t * 3.5f * s.Depth) % W + W) % W;
                float tw = 0.5f + 0.5f * MathF.Sin(t * (0.6f + s.Depth) + s.Tw);
                p.Color = new SKColor(0xF4, 0xEC, 0xDA, (byte)(14 + 46 * tw * s.Depth));
                c.DrawCircle(x, s.Y, s.R, p);
            }
        }

        // The curtains, added together so overlaps glow.
        using var add = new SKPaint { BlendMode = SKBlendMode.Plus, IsAntialias = true };
        c.Save();
        c.ClipRect(new SKRect(0, 0, W, horizon));
        for (int i = 0; i < ribbons.Length; i++) Curtain(c, sky, ribbons[i], i, t, 1f, add);
        c.Restore();

        // The lake: the same curtains mirrored, squashed and dimmed, broken by drifting ripples.
        c.Save();
        c.ClipRect(new SKRect(0, horizon, W, height));
        c.Translate(0, horizon);
        c.Scale(1, -0.55f);
        c.Translate(0, -horizon);
        for (int i = 0; i < ribbons.Length; i++) Curtain(c, sky, ribbons[i], i, t, 0.32f, add);
        c.Restore();

        using (var ripple = new SKPaint { Color = Bg.WithAlpha(210), IsAntialias = true, StrokeCap = SKStrokeCap.Round })
        {
            float depth = height - horizon;
            for (int k = 0; k < 9; k++)
            {
                float f = ((k + t * 0.12f) % 9) / 9f;           // 0 at the horizon, 1 at the bottom
                float y = horizon + depth * f * f;
                ripple.StrokeWidth = 4 + 7 * f;
                float sway = 140 * MathF.Sin(t * 0.3f + k * 1.7f);
                c.DrawLine(-50 + sway, y, W + 50 + sway, y, ripple);
            }
        }

        // Horizon: a fine gold line, brightest in the middle.
        using (var line = new SKPaint
        {
            StrokeWidth = 4, IsAntialias = true,
            Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(W, 0),
                [SKColors.Transparent, Lerp(Gold, warm, 0.4f).WithAlpha((byte)(70 + 60 * loadAll)), SKColors.Transparent],
                SKShaderTileMode.Clamp),
        })
            c.DrawLine(0, horizon, W, horizon, line);
    }

    /// <summary>Builds one curtain as a strip of <see cref="Rows"/> x <see cref="Cols"/> coloured vertices and draws it.</summary>
    private static void Curtain(SKCanvas c, Sky sky, Ribbon rb, int index, float t, float alpha, SKPaint paint)
    {
        float load = rb.Gpu ? sky.GpuL : sky.CpuL, temp = rb.Gpu ? sky.GpuT : sky.CpuT;
        float ph = sky.Phase[index], sd = rb.Seed;
        var edge = Edge(temp);
        var crest = Lerp(edge, SKColors.White, 0.12f);
        var top = Top(temp);
        float amp = rb.Amp * (0.75f + 0.6f * load);
        float reach = rb.Height * (0.5f + 0.5f * load);
        float glow = rb.Bright * (0.6f + 0.5f * load) * (0.9f + 0.1f * MathF.Sin(t * 0.7f + sd)) * alpha;
        float x0 = -160, dx = (W + 320f) / (Cols - 1);

        for (int i = 0; i < Cols; i++)
        {
            float x = x0 + i * dx;
            float y = rb.Base + amp * (0.62f * MathF.Sin(x * rb.Wave + ph + sd)
                                       + 0.28f * MathF.Sin(x * rb.Wave * 2.3f - ph * 1.6f + sd * 2)
                                       + 0.10f * MathF.Sin(x * rb.Wave * 5.1f + ph * 2.7f));
            // Envelope: the curtain breaks into drifting segments with dark sky between them.
            float e = 0.5f + 0.5f * MathF.Sin(x * rb.Wave * 1.4f - ph * 0.45f + sd * 3);
            e = e * e * (3 - 2 * e);
            e *= e;
            // Rays: fine bright striations, and a broader swell that sets how high they reach.
            float ray = 0.5f + 0.5f * MathF.Sin(x * 0.09f + ph * 2.2f + 3 * MathF.Sin(x * 0.006f + sd));
            ray = ray * ray * ray;
            float swell = 0.5f + 0.5f * MathF.Sin(x * 0.021f - ph * 1.3f + sd * 5);
            float b = Math.Clamp(glow * e * (0.28f + 0.72f * ray) * (0.6f + 0.4f * swell), 0, 1);
            float h = reach * (0.35f + 0.5f * swell * swell + 0.15f * ray) * (0.55f + 0.45f * e);

            int k = i * Rows;
            sky.Pos[k] = new SKPoint(x, y + 14 + 10 * e);
            sky.Pos[k + 1] = new SKPoint(x, y);
            sky.Pos[k + 2] = new SKPoint(x, y - 10 - h * 0.03f);
            // The rays lean and sway a little, as if in a high wind.
            float lean = h * 0.16f * MathF.Sin(x * 0.0021f + ph * 0.7f + sd);
            sky.Pos[k + 3] = new SKPoint(x + lean * 0.24f, y - h * 0.24f);
            sky.Pos[k + 4] = new SKPoint(x + lean * 0.6f, y - h * 0.6f);
            sky.Pos[k + 5] = new SKPoint(x + lean, y - h);
            sky.Col[k] = crest.WithAlpha(0);
            sky.Col[k + 1] = crest.WithAlpha((byte)(245 * b));
            sky.Col[k + 2] = Lerp(crest, edge, 0.5f).WithAlpha((byte)(215 * b));
            sky.Col[k + 3] = Lerp(edge, top, 0.35f).WithAlpha((byte)(110 * b));
            sky.Col[k + 4] = top.WithAlpha((byte)(42 * b));
            sky.Col[k + 5] = top.WithAlpha(0);
        }

        using var v = SKVertices.CreateCopy(SKVertexMode.Triangles, sky.Pos, null, sky.Col, Indices);
        c.DrawVertices(v, SKBlendMode.Dst, paint); // Dst: the vertex colours as they are
    }

    private static readonly SKColor Champagne = new(0xF2, 0xE2, 0xB4), Amber = new(0xD0, 0x6A, 0x14), Indigo = new(0x3A, 0x4C, 0xE0);

    /// <summary>The bright lower edge: cyan when cool, through pale champagne to gold when warm, red when hot.</summary>
    private static SKColor Edge(float temp)
    {
        if (float.IsNaN(temp)) return Dim;
        if (temp <= 50) return Lerp(Cool, Champagne, Math.Clamp((temp - 38) / 12, 0, 1));
        if (temp <= 62) return Lerp(Champagne, Gold, (temp - 50) / 12);
        return Lerp(Gold, Hot, Math.Clamp((temp - 62) / 24, 0, 0.88f));
    }

    /// <summary>The fading tops of the rays: indigo when cool, amber when warm, red when hot.</summary>
    private static SKColor Top(float temp)
    {
        if (temp < 55) return Lerp(Amber, Indigo, Math.Clamp((55 - temp) / 15, 0, 1));
        return Lerp(Amber, Hot, Math.Clamp((temp - 62) / 20, 0, 1));
    }

    private static ushort[] BuildIndices()
    {
        var idx = new List<ushort>();
        for (int i = 0; i < Cols - 1; i++)
            for (int r = 0; r < Rows - 1; r++)
            {
                ushort a = (ushort)(i * Rows + r), b = (ushort)(a + 1), cc = (ushort)(a + Rows), d = (ushort)(cc + 1);
                idx.AddRange([a, cc, b, b, cc, d]);
            }
        return [.. idx];
    }

    /// <summary>The time between CPU and GPU temperatures, set low on the lake.</summary>
    private static void Readout(SKCanvas c, Snapshot s, float y, float tempSize, float timeSize)
    {
        Label(c, SceneClock.Now.ToString("HH:mm"), W / 2f, y, timeSize, Text.WithAlpha(225), SKTextAlign.Center, bold: true);
        float lx = 110, rx = W - 110;
        float lw = Label(c, "CPU", lx, y, tempSize * 0.6f, Gold, bold: true);
        Value(c, F0(s.CpuTemp), "°C", lx + lw + 26, y, tempSize, Edge(s.CpuTemp));
        float rw = Value(c, F0(s.GpuTemp), "°C", rx, y, tempSize, Edge(s.GpuTemp), SKTextAlign.Right);
        Label(c, "GPU", rx - rw - 26, y, tempSize * 0.6f, Gold, SKTextAlign.Right, bold: true);
    }
}
