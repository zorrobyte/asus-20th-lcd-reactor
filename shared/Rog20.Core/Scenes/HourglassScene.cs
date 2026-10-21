using SkiaSharp;
using static Rog20Monitor.Gfx;

namespace Rog20Monitor;

/// <summary>
/// A bottleneck instrument built from the AIO's two stacked screens: an hourglass whose upper bulb is the CPU,
/// whose lower bulb is the GPU, and whose neck is the physical gap between the screens. Each bulb's sand level is
/// that side's pressure (CPU: overall load or the busiest thread, whichever says more; GPU: load, power-limit use
/// or, in a game, GPU-busy time), its colour that side's temperature. Grains slide down the upper cone, drop through
/// the neck and land on the lower mound at a rate set by how much work is flowing (in a game, by the frame rate).
/// A verdict (GPU-BOUND, CPU-BOUND, BALANCED, MAXED OUT, IDLE) heads the top screen; the bottom screen ends with a
/// strip of the last two minutes of verdicts.
/// </summary>
public sealed class HourglassScene : IScene
{
    private const int W = Panels.W, H = Panels.H;

    public string Id => "hourglass";
    public string Name => "Hourglass";
    public string Description => "Where's the bottleneck? The CPU and GPU are the two bulbs of an hourglass across the AIO screens, with sand levels for pressure, grains falling at the rate work flows, and a GPU-bound / CPU-bound verdict.";
    public SceneTargets Targets => SceneTargets.Aio;
    public int Order => 78;

    // ---------------------------------------------------------------- geometry (AIO canvas, 2240x2160)

    private const float Cx = W / 2f, Neck = H;               // the neck sits exactly in the gap between the screens
    private const float TopCap = 262, BotCap = 2 * H - 262;   // glass ends (cap plates sit just outside)
    private const float BulbH = Neck - TopCap;                // 818
    private const float NeckHalf = 34, MaxHalf = 430;
    private const float TopSlope = 0.42f, BotSlope = 0.36f;   // sand surface: crater in the top, mound in the bottom
    private const int Samples = 64;

    private static readonly SKPath TopBulb = BuildBulb(top: true), BotBulb = BuildBulb(top: false);
    private static readonly SKPath Outline = BuildOutline();

    /// <summary>Glass half-width at <paramref name="u"/>: 0 at the neck, 1 at the cap.</summary>
    private static float HalfW(float u)
    {
        u = Math.Clamp(u, 0, 1);
        if (u < 0.58f)
        {
            float s = MathF.Sin(u / 0.58f * MathF.PI / 2);
            return NeckHalf + (MaxHalf - NeckHalf) * MathF.Pow(s, 1.7f);
        }
        float k = (u - 0.58f) / 0.42f;
        return MaxHalf * (1 - 0.16f * k * k * k);
    }

    private static float HalfAt(float y) => HalfW(MathF.Abs(y - Neck) / BulbH);

    private static SKPath BuildBulb(bool top)
    {
        var b = new SKPathBuilder();
        float dir = top ? -1 : 1;
        for (int i = 0; i <= Samples; i++)
        {
            float u = i / (float)Samples;
            var p = new SKPoint(Cx - HalfW(u), Neck + dir * u * BulbH);
            if (i == 0) b.MoveTo(p); else b.LineTo(p);
        }
        for (int i = Samples; i >= 0; i--)
        {
            float u = i / (float)Samples;
            b.LineTo(Cx + HalfW(u), Neck + dir * u * BulbH);
        }
        b.Close();
        return b.Detach();
    }

    private static SKPath BuildOutline()
    {
        var b = new SKPathBuilder();
        foreach (float side in new[] { -1f, 1f })
        {
            for (int i = -Samples; i <= Samples; i++)
            {
                float u = i / (float)Samples;
                var p = new SKPoint(Cx + side * HalfW(MathF.Abs(u)), Neck + u * BulbH);
                if (i == -Samples) b.MoveTo(p); else b.LineTo(p);
            }
        }
        return b.Detach();
    }

    // ---------------------------------------------------------------- verdict

    private enum Verdict : byte { None, Idle, Balanced, GpuBound, CpuBound, Maxed }

    private static string VerdictText(Verdict v) => v switch
    {
        Verdict.Idle => "IDLE",
        Verdict.GpuBound => "GPU-BOUND",
        Verdict.CpuBound => "CPU-BOUND",
        Verdict.Maxed => "MAXED OUT",
        Verdict.Balanced => "BALANCED",
        _ => "--",
    };

    private static SKColor VerdictColor(Verdict v) => v switch
    {
        Verdict.Idle => Cool,
        Verdict.GpuBound => Gold,
        Verdict.CpuBound => Hot,
        Verdict.Maxed => Hot,
        Verdict.Balanced => Text,
        _ => Dim,
    };

    /// <summary>What each side is under, 0..100, and the raw inputs behind it.</summary>
    private readonly record struct Reading(float Cpu, float Gpu, float Busiest, int BusiestIdx, float GpuBusy, bool InGame);

    private static Reading Read(Snapshot s, GameFrames? g)
    {
        float busiest = float.NaN;
        int idx = -1;
        for (int i = 0; i < s.CoreLoads.Length; i++)
            if (!float.IsNaN(s.CoreLoads[i]) && (float.IsNaN(busiest) || s.CoreLoads[i] > busiest)) { busiest = s.CoreLoads[i]; idx = i; }

        // One pinned thread starves a game as surely as a full package does, so the busiest thread counts too.
        float cpu = Max(s.CpuLoad, busiest * 0.92f);
        bool game = g != null && !float.IsNaN(g.Fps);
        float busy = g?.GpuBusyPct ?? float.NaN;
        // In a game, GPU-busy (share of each frame the GPU was working) is the direct measure; otherwise load or
        // power-limit use, whichever is higher (a GPU at its power limit is maxed even below 100% load).
        float gpu = game && !float.IsNaN(busy) ? Max(busy, s.GpuLoad * 0.9f) : Max(s.GpuLoad, s.GpuPowerLimitPct);
        return new Reading(Clamp100(cpu), Clamp100(gpu), busiest, idx, busy, game);
    }

    private static Verdict Judge(Reading r)
    {
        float cpu = Nz(r.Cpu), gpu = Nz(r.Gpu);
        if (float.IsNaN(r.Cpu) && float.IsNaN(r.Gpu)) return Verdict.None;
        if (!r.InGame && cpu < 25 && gpu < 25) return Verdict.Idle;
        if (cpu >= 88 && gpu >= 88) return Verdict.Maxed;
        if (gpu >= 85 && gpu - cpu >= 8) return Verdict.GpuBound;
        if (cpu >= 85 && cpu - gpu >= 8) return Verdict.CpuBound;
        // In a game a GPU idling part of every frame is waiting on the CPU side (main thread, draw calls, sync).
        if (r.InGame && !float.IsNaN(r.GpuBusy) && r.GpuBusy < 75) return Verdict.CpuBound;
        return Verdict.Balanced;
    }

    private static string Detail(Verdict v, Reading r) => v switch
    {
        Verdict.GpuBound when r.InGame && !float.IsNaN(r.GpuBusy) => $"GPU busy {F0(r.GpuBusy)}% of every frame",
        Verdict.GpuBound => "GPU is the limit  ·  CPU has headroom",
        Verdict.CpuBound when r.BusiestIdx >= 0 && r.Busiest >= 80 => $"Thread {r.BusiestIdx} at {F0(r.Busiest)}%  ·  GPU waiting",
        Verdict.CpuBound => "GPU is waiting on the CPU",
        Verdict.Maxed => "Both sides at their limit",
        Verdict.Idle => "Little work flowing",
        Verdict.Balanced when Nz(r.Gpu) - Nz(r.Cpu) >= 25 => "No limit hit  ·  GPU leads",
        Verdict.Balanced when Nz(r.Cpu) - Nz(r.Gpu) >= 25 => "No limit hit  ·  CPU leads",
        Verdict.Balanced => "No single bottleneck",
        _ => "No sensor data",
    };

    // ---------------------------------------------------------------- animation state (AIO only, one thread)

    private const int MaxGrains = 420, HistoryLen = 120;

    private struct Grain
    {
        public float X, Y, Vx, Vy;
        public byte Phase; // 0 free, 1 sliding down the upper crater, 2 falling through the neck
    }

    private sealed class Sim
    {
        public readonly AnimClock Clock = new();
        public readonly Grain[] Grains = new Grain[MaxGrains];
        public readonly Random Rng = new(20);
        public float Spawn, CpuLevel = float.NaN, GpuLevel = float.NaN, Splash;
        public bool Warm;
        public Verdict Shown = Verdict.None, Pending = Verdict.None;
        public float PendingSince, NextSample;
        public readonly Verdict[] History = new Verdict[HistoryLen];
        public int Head = -1, Count;

        public void Record(Verdict v)
        {
            Head = (Head + 1) % HistoryLen;
            History[Head] = v;
            Count = Math.Min(Count + 1, HistoryLen);
        }
    }

    private readonly Sim _sim = new();

    /// <summary>Static sparkle points (normalised), drawn where they fall inside a sand pile.</summary>
    private static readonly (float X, float Y, float Phase, float Speed)[] Sparkle = MakeSparkle();

    private static (float, float, float, float)[] MakeSparkle()
    {
        var r = new Random(7);
        return Enumerable.Range(0, 300).Select(_ => ((float)r.NextDouble() * 2 - 1, (float)r.NextDouble(),
            (float)(r.NextDouble() * Math.Tau), 0.6f + 1.6f * (float)r.NextDouble())).ToArray();
    }

    // ---------------------------------------------------------------- surfaces

    /// <summary>Upper sand: flat rim at level <paramref name="lvl"/> (y), cone dipping toward the neck.</summary>
    private static float TopSurface(float x, float lvl)
    {
        float half = HalfAt(lvl);
        float y = lvl + TopSlope * Math.Max(0, half - MathF.Abs(x - Cx));
        return Math.Min(y, Neck - 6);
    }

    /// <summary>Lower sand: rim at level <paramref name="lvl"/> (y), mound peaking under the neck.</summary>
    private static float BotSurface(float x, float lvl)
    {
        float half = HalfAt(lvl);
        float y = lvl - BotSlope * Math.Max(0, half - MathF.Abs(x - Cx)) * 0.55f;
        return Math.Max(y, Neck + 40);
    }

    /// <summary>Rim height of the upper sand for pressure 0..1 (grows up from the neck).</summary>
    private static float TopLevel(float p) => Neck - 70 - p * (BulbH - 150);

    /// <summary>Rim height of the lower sand for pressure 0..1 (grows up from the cap).</summary>
    private static float BotLevel(float p) => BotCap - 30 - p * (BulbH - 170);

    // ---------------------------------------------------------------- draw

    public void DrawAio(SKCanvas c, DashboardState st)
    {
        var s = st.Now;
        var g = st.Game;
        var m = _sim;
        m.Clock.Tick();
        float t = m.Clock.Time, dt = m.Clock.Dt;

        var r = Read(s, g);
        UpdateVerdict(m, r, t);

        float k = 1 - MathF.Exp(-dt * 3.5f);
        float cpuTarget = Nz(r.Cpu) / 100f, gpuTarget = Nz(r.Gpu) / 100f;
        m.CpuLevel = float.IsNaN(m.CpuLevel) ? cpuTarget : m.CpuLevel + (cpuTarget - m.CpuLevel) * k;
        m.GpuLevel = float.IsNaN(m.GpuLevel) ? gpuTarget : m.GpuLevel + (gpuTarget - m.GpuLevel) * k;
        float topLvl = TopLevel(m.CpuLevel), botLvl = BotLevel(m.GpuLevel);

        // Grains per second: the frame rate in a game (one grain per two frames), else the busier side's load.
        float rate = r.InGame ? Math.Clamp(g!.Fps / 2, 4, 160) : 3 + 90 * Math.Max(Nz(r.Cpu), Nz(r.Gpu)) / 100f;
        if (!m.Warm)
        {
            // Pre-run the stream so it is already flowing on the first frame.
            m.Warm = true;
            for (int i = 0; i < 45; i++) Step(m, 1 / 30f, rate, topLvl, botLvl);
        }
        // Sub-step so a slow frame (or a long gap) never teleports grains.
        for (float left = dt; left > 0; left -= 1 / 30f) Step(m, Math.Min(left, 1 / 30f), rate, topLvl, botLvl);

        SKColor cpuSand = SandColor(s.CpuTemp, 40, 70, 92), gpuSand = SandColor(s.GpuTemp, 38, 66, 86);
        Background(c, W, H * 2);
        NeckGlow(c, rate);

        // Glass interior
        using (var inner = new SKPaint { Color = CardFill.WithAlpha(170), IsAntialias = true })
        {
            c.DrawPath(TopBulb, inner);
            c.DrawPath(BotBulb, inner);
        }

        float pulse = 0.5f + 0.5f * MathF.Sin(t * 4.2f);
        bool cpuHot = m.Shown is Verdict.CpuBound or Verdict.Maxed, gpuHot = m.Shown is Verdict.GpuBound or Verdict.Maxed;
        Pile(c, TopBulb, true, topLvl, cpuSand, cpuHot ? pulse : 0, t);
        Pile(c, BotBulb, false, botLvl, gpuSand, gpuHot ? pulse : 0, t);
        Grains(c, m, Lerp(cpuSand, Text, 0.35f));
        Glass(c);
        Frame(c);

        // ---- Top screen: verdict and the CPU
        var shown = m.Shown;
        Label(c, VerdictText(shown), Cx, 132, 104, VerdictColor(shown), SKTextAlign.Center, bold: true);
        Label(c, Detail(shown, r), Cx, 204, 48, Dim, SKTextAlign.Center);

        Side(c, 70, "CPU", r.Cpu, cpuSand, st.Ease("hg.cpu", Nz(r.Cpu) / 100f), 0);
        Foot(c, 70, 0, "POWER", F0(s.CpuPower), "W");
        Rows(c, 2170, 0,
            ("LOAD", F0(s.CpuLoad), "%", Text),
            ("BUSIEST THREAD", F0(r.Busiest), "%", r.Busiest >= 90 ? Hot : Text),
            ("PACKAGE", F0(s.CpuTemp), "°C", cpuSand));

        // ---- Bottom screen: the GPU and the recent verdicts
        Side(c, 70, "GPU", r.Gpu, gpuSand, st.Ease("hg.gpu", Nz(r.Gpu) / 100f), H);
        Foot(c, 70, H, "POWER", F0(s.GpuPower), "W");
        if (r.InGame)
            Rows(c, 2170, H,
                ("FPS", F0(g!.Fps), "", Text),
                ("GPU BUSY", F0(r.GpuBusy), "%", Text),
                ("GPU TEMP", F0(s.GpuTemp), "°C", gpuSand));
        else
            Rows(c, 2170, H,
                ("LOAD", F0(s.GpuLoad), "%", Text),
                ("POWER LIMIT", F0(s.GpuPowerLimitPct), "%", s.GpuPowerLimitPct >= 95 ? Hot : Text),
                ("TEMP", F0(s.GpuTemp), "°C", gpuSand));

        Timeline(c, m);
    }

    // ---------------------------------------------------------------- simulation

    private static void UpdateVerdict(Sim m, Reading r, float t)
    {
        var v = Judge(r);
        if (m.Head < 0) { m.Shown = v; m.Pending = v; Backfill(m); m.Record(v); m.NextSample = t + 1; }
        // Hysteresis: a new verdict must hold for 1.5 s before it replaces the shown one.
        if (v != m.Pending) { m.Pending = v; m.PendingSince = t; }
        else if (v != m.Shown && t - m.PendingSince >= 1.5f) m.Shown = v;
        while (t >= m.NextSample)
        {
            m.Record(m.Shown);
            m.NextSample += 1;
            if (t - m.NextSample > 5) m.NextSample = t + 1; // resumed after a pause
        }
    }

    /// <summary>Under ROG20_DEMO the synthetic sensors have a past, so the preview shows a full timeline.</summary>
    private static void Backfill(Sim m)
    {
        var demo = Environment.GetEnvironmentVariable("ROG20_DEMO");
        if (string.IsNullOrEmpty(demo)) return;
        for (int k = HistoryLen - 1; k >= 1; k--)
        {
            double at = -k;
            m.Record(Judge(Read(DemoData.Snapshot(at), demo == "game" ? DemoData.Game(at) : null)));
        }
    }

    private static void Step(Sim m, float dt, float rate, float topLvl, float botLvl)
    {
        var rng = m.Rng;
        m.Spawn += rate * dt;
        var gs = m.Grains;
        for (int i = 0; i < gs.Length && m.Spawn >= 1; i++)
        {
            if (gs[i].Phase != 0) continue;
            m.Spawn -= 1;
            // Born on the crater wall of the upper sand, then slides to the centre.
            float half = Math.Max(HalfAt(topLvl) - 20, 30);
            float dx = (float)(rng.NextDouble() * 2 - 1) * half;
            gs[i] = new Grain { X = Cx + dx, Y = TopSurface(Cx + dx, topLvl) - 4, Phase = 1 };
            float speed = 40 + 60 * (float)rng.NextDouble();
            gs[i].Vx = -MathF.Sign(dx) * speed;
            gs[i].Vy = speed * TopSlope;
        }
        if (m.Spawn > 4) m.Spawn = 4; // pool exhausted: drop the backlog

        for (int i = 0; i < gs.Length; i++)
        {
            ref var p = ref gs[i];
            if (p.Phase == 1)
            {
                float dx = p.X - Cx;
                float accel = 520 * dt;
                float sx = -MathF.Sign(dx);
                p.Vx += sx * accel;
                p.X += p.Vx * dt;
                if (MathF.Sign(p.X - Cx) != MathF.Sign(dx) || MathF.Abs(p.X - Cx) < 6)
                {
                    // Reached the bottom of the crater: re-emerge falling out of the neck.
                    p.Phase = 2;
                    p.X = Cx + (float)(rng.NextDouble() * 2 - 1) * 10;
                    p.Y = Neck - 24;
                    p.Vx = (float)(rng.NextDouble() * 2 - 1) * 14;
                    p.Vy = 160 + 80 * (float)rng.NextDouble();
                    continue;
                }
                p.Y = TopSurface(p.X, topLvl) - 4;
            }
            else if (p.Phase == 2)
            {
                p.Vy += 2400 * dt;
                p.X += p.Vx * dt;
                p.Y += p.Vy * dt;
                float floor = BotSurface(p.X, botLvl);
                if (p.Y >= floor)
                {
                    p.Phase = 0;
                    m.Splash = Math.Min(m.Splash + 0.08f, 1);
                }
            }
        }
        m.Splash *= MathF.Exp(-dt * 6);
    }

    // ---------------------------------------------------------------- drawing pieces

    private static readonly SKColor Amber = new(0xB0, 0x86, 0x3A);

    /// <summary>Sand colour by temperature: soft amber when cool, gold when warm, red when hot (no blue: it's sand).</summary>
    private static SKColor SandColor(float temp, float lo, float mid, float hi)
    {
        if (float.IsNaN(temp)) return GoldDim;
        if (temp <= mid) return Lerp(Amber, Gold, Math.Clamp((temp - lo) / (mid - lo), 0, 1));
        return Lerp(Gold, Hot, Math.Clamp((temp - mid) / (hi - mid), 0, 1));
    }

    private static void NeckGlow(SKCanvas c, float rate)
    {
        float a = Math.Clamp(10 + rate * 0.35f, 10, 60);
        using var p = new SKPaint
        {
            Shader = SKShader.CreateRadialGradient(new SKPoint(Cx, Neck), 520,
                [Gold.WithAlpha((byte)a), SKColors.Transparent], SKShaderTileMode.Clamp),
        };
        c.DrawCircle(Cx, Neck, 520, p);
    }

    private static void Pile(SKCanvas c, SKPath bulb, bool top, float lvl, SKColor color, float pulse, float t)
    {
        c.Save();
        c.ClipPath(bulb, antialias: true);

        var b = new SKPathBuilder();
        float x0 = Cx - MaxHalf - 10, x1 = Cx + MaxHalf + 10, step = (x1 - x0) / Samples;
        float baseY = top ? Neck + 4 : BotCap + 4;
        b.MoveTo(x0, baseY);
        float crest = float.MaxValue;
        for (int i = 0; i <= Samples; i++)
        {
            float x = x0 + i * step, y = top ? TopSurface(x, lvl) : BotSurface(x, lvl);
            b.LineTo(x, y);
            crest = Math.Min(crest, y);
        }
        b.LineTo(x1, baseY);
        b.Close();
        using var shape = b.Detach();

        // Body: brightest just under the surface, fading toward the glass end so no big flat bright block.
        float far = top ? Neck : BotCap;
        using (var fill = new SKPaint
        {
            IsAntialias = true,
            Shader = SKShader.CreateLinearGradient(new SKPoint(0, crest), new SKPoint(0, far),
                [color.WithAlpha(150), color.WithAlpha(70), color.WithAlpha(28)], [0, 0.35f, 1], SKShaderTileMode.Clamp),
        })
            c.DrawPath(shape, fill);

        // Sparkle: grains in the pile catching the light.
        using (var dot = new SKPaint { IsAntialias = true })
        {
            var bright = Lerp(color, Text, 0.5f);
            foreach (var (nx, ny, ph, sp) in Sparkle)
            {
                float y = top ? Neck - ny * BulbH : Neck + ny * BulbH;
                float x = Cx + nx * HalfAt(y);
                float surf = top ? TopSurface(x, lvl) : BotSurface(x, lvl);
                if (y < surf + 10) continue;
                float tw = 0.5f + 0.5f * MathF.Sin(t * sp + ph);
                dot.Color = bright.WithAlpha((byte)(30 + 120 * tw * tw));
                c.DrawCircle(x, y, 4.5f, dot);
            }
        }

        // Surface line; pulses when this side is the bottleneck.
        b.MoveTo(x0, top ? TopSurface(x0, lvl) : BotSurface(x0, lvl));
        for (int i = 1; i <= Samples; i++)
        {
            float x = x0 + i * step;
            b.LineTo(x, top ? TopSurface(x, lvl) : BotSurface(x, lvl));
        }
        using var line = b.Detach();
        var edge = Lerp(color, Text, 0.25f + 0.35f * pulse);
        if (pulse > 0)
        {
            using var glow = new SKPaint
            {
                Color = color.WithAlpha((byte)(70 + 90 * pulse)), IsStroke = true, StrokeWidth = 22, IsAntialias = true,
                StrokeJoin = SKStrokeJoin.Round, MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 10),
            };
            c.DrawPath(line, glow);
        }
        using (var stroke = new SKPaint { Color = edge, IsStroke = true, StrokeWidth = 7, IsAntialias = true, StrokeJoin = SKStrokeJoin.Round })
            c.DrawPath(line, stroke);
        c.Restore();
    }

    private static void Grains(SKCanvas c, Sim m, SKColor color)
    {
        using var dot = new SKPaint { Color = color, IsAntialias = true };
        using var streak = new SKPaint { Color = color, IsAntialias = true, StrokeWidth = 8, StrokeCap = SKStrokeCap.Round };
        foreach (ref readonly var p in m.Grains.AsSpan())
        {
            if (p.Phase == 1) c.DrawCircle(p.X, p.Y, 5.5f, dot);
            else if (p.Phase == 2)
            {
                float len = Math.Min(p.Vy * 0.032f, 60);
                c.DrawLine(p.X, p.Y - len, p.X, p.Y, streak);
            }
        }
    }

    private static void Glass(SKCanvas c)
    {
        using var glass = new SKPaint { Color = Lerp(GoldDim, Gold, 0.35f), IsStroke = true, StrokeWidth = 8, IsAntialias = true, StrokeJoin = SKStrokeJoin.Round };
        c.DrawPath(Outline, glass);
        // A reflection down the left side of each bulb.
        using var shine = new SKPaint { Color = Text.WithAlpha(34), IsStroke = true, StrokeWidth = 10, StrokeCap = SKStrokeCap.Round, IsAntialias = true };
        foreach (float dir in new[] { -1f, 1f })
        {
            var b = new SKPathBuilder();
            for (int i = 0; i <= 20; i++)
            {
                float u = 0.42f + 0.45f * i / 20f;
                var pt = new SKPoint(Cx - HalfW(u) + 34, Neck + dir * u * BulbH);
                if (i == 0) b.MoveTo(pt); else b.LineTo(pt);
            }
            using var path = b.Detach();
            c.DrawPath(path, shine);
        }
    }

    private static void Frame(SKCanvas c)
    {
        const float capHalf = 520, pillarX = 470;
        using var pillar = new SKPaint { Color = GoldDim, IsAntialias = true };
        foreach (float sx in new[] { -1f, 1f })
            c.DrawRoundRect(new SKRect(Cx + sx * pillarX - 8, TopCap - 10, Cx + sx * pillarX + 8, BotCap + 10), 8, 8, pillar);

        foreach (var (y0, y1) in new[] { (TopCap - 44, TopCap), (BotCap, BotCap + 44) })
        {
            var r = new SKRect(Cx - capHalf, y0, Cx + capHalf, y1);
            using var cap = new SKPaint
            {
                IsAntialias = true,
                Shader = SKShader.CreateLinearGradient(new SKPoint(r.Left, 0), new SKPoint(r.Right, 0),
                    [GoldDim, Gold, GoldDim], [0, 0.5f, 1], SKShaderTileMode.Clamp),
            };
            c.DrawRoundRect(r, 14, 14, cap);
        }
    }

    /// <summary>Left column: name, pressure as a big number, and a bar.</summary>
    private static void Side(SKCanvas c, float x, string name, float pressure, SKColor color, float eased, float oy)
    {
        using var accent = new SKPaint { Color = Gold, IsAntialias = true };
        c.DrawRoundRect(new SKRect(x, oy + 330, x + 12, oy + 400), 5, 5, accent);
        Label(c, name, x + 34, oy + 398, 84, Gold, bold: true);
        Value(c, F0(pressure), "%", x, oy + 640, 250, Text);
        Label(c, "PRESSURE", x, oy + 720, 52, Dim);
        Bar(c, new SKRect(x, oy + 760, x + 480, oy + 796), eased, color);
    }

    /// <summary>Left column footer: a small label with a value at the bar's right edge.</summary>
    private static void Foot(SKCanvas c, float x, float oy, string label, string value, string unit)
    {
        Label(c, label, x, oy + 930, 46, Dim);
        Value(c, value, unit, x + 480, oy + 930, 96, Text, SKTextAlign.Right);
    }

    /// <summary>Right column: three label/value rows, right aligned.</summary>
    private static void Rows(SKCanvas c, float right, float oy, params (string Label, string Value, string Unit, SKColor Color)[] rows)
    {
        float y = oy + 330;
        foreach (var (label, value, unit, color) in rows)
        {
            Label(c, label, right, y + 40, 46, Dim, SKTextAlign.Right);
            if (unit.Length > 0) Value(c, value, unit, right, y + 160, 120, color, SKTextAlign.Right);
            else Label(c, value, right, y + 160, 120, color, SKTextAlign.Right, bold: true);
            y += 220;
        }
    }

    /// <summary>Bottom of the lower screen: the last two minutes of verdicts as a coloured strip.</summary>
    private void Timeline(SKCanvas c, Sim m)
    {
        const float left = Cx - 520, right = Cx + 520, top = 2 * H - 150, h = 26;
        using var track = new SKPaint { Color = Track, IsAntialias = true };
        c.DrawRoundRect(new SKRect(left, top, right, top + h), h / 2, h / 2, track);
        float cell = (right - left) / HistoryLen;
        Span<int> counts = stackalloc int[6];
        using var seg = new SKPaint { IsAntialias = true };
        // Contiguous runs of the same verdict, newest at the right.
        int runStart = 0;
        for (int age = 0; age <= m.Count; age++)
        {
            var v = age < m.Count ? m.History[((m.Head - age) % HistoryLen + HistoryLen) % HistoryLen] : Verdict.None;
            if (age < m.Count) counts[(int)v]++;
            var prev = age > 0 ? m.History[((m.Head - age + 1) % HistoryLen + HistoryLen) % HistoryLen] : v;
            if (age == 0 || v == prev) continue;
            seg.Color = VerdictColor(prev).WithAlpha(prev is Verdict.Balanced or Verdict.Idle ? (byte)120 : (byte)230);
            c.DrawRect(new SKRect(right - age * cell + 1, top + 3, right - runStart * cell - 1, top + h - 3), seg);
            runStart = age;
        }
        Label(c, "LAST 2 MIN", left, top + 98, 46, Dim);
        // The share of the time the busiest non-idle verdict held.
        var lead = Verdict.None;
        foreach (var v in new[] { Verdict.GpuBound, Verdict.CpuBound, Verdict.Maxed, Verdict.Balanced, Verdict.Idle })
            if (lead == Verdict.None || counts[(int)v] > counts[(int)lead]) lead = v;
        if (m.Count > 0 && counts[(int)lead] > 0)
        {
            int pct = (int)MathF.Round(100f * counts[(int)lead] / m.Count);
            Label(c, $"{VerdictText(lead)}  {pct}%", right, top + 98, 46, VerdictColor(lead), SKTextAlign.Right, bold: true);
        }
    }

    // ---------------------------------------------------------------- helpers

    private static float Nz(float v) => float.IsNaN(v) ? 0 : v;

    private static float Clamp100(float v) => float.IsNaN(v) ? v : Math.Clamp(v, 0, 100);

    private static float Max(float a, float b) => float.IsNaN(a) ? b : float.IsNaN(b) ? a : Math.Max(a, b);
}
