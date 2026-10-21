using SkiaSharp;
using static Rog20Monitor.Gfx;

namespace Rog20Monitor;

/// <summary>
/// "Fans go brrr": the Ryujin's pump and radiator fans as little cartoon machines on the top screen, spinning at
/// their real relative speeds (scaled down), shaking, hopping and throwing motion lines as they work harder.
/// The bottom screen is the gauge: a "BRRR" caption that grows from a sleepy "br." at idle to a
/// "BRRRRRRRRRRRR" streaking across the screen at full tilt, with the CPU temperature as the reason why.
/// </summary>
public sealed class MemeBrrrScene : IScene
{
    private const int W = Panels.W, H = Panels.H;

    /// <summary>Displayed rotation: one turn per second for every 1200 RPM (1/20 of real speed).</summary>
    private const float RpmPerTurn = 1200;

    private const float RadFanMax = 2000, PumpMax = 3400;
    private const int MaxFans = 6, Slots = 1 + MaxFans;

    public string Id => "meme-brrr";
    public string Name => "Fans Go Brrr";
    public string Description => "The pump and radiator fans as cartoon machines spinning at their real relative speeds, with a BRRR caption that grows, shakes and finally flies across the screen as the RPM climbs. The CPU temperature explains why.";
    public SceneTargets Targets => SceneTargets.Aio;
    public int Order => 99;

    /// <summary>Animation state. AIO only, so a single thread draws it.</summary>
    private sealed class Motion
    {
        public readonly AnimClock Clock = new();
        public readonly float[] Angle = new float[Slots];
        public float Brrr = float.NaN;   // smoothed caption intensity, 0..1
        public float Scroll;             // caption flight distance, px
        public float Flow;               // hose dash phase
    }

    private readonly Motion _m = new();

    private static readonly SKTypeface BoldFace = Face("BarlowSemiCondensed-Bold.ttf");
    private static readonly SKTypeface SemiFace = Face("BarlowSemiCondensed-SemiBold.ttf");
    private static readonly SKPath Blades = BuildBlades(5);
    private static readonly SKPath Vanes = BuildVanes(6);
    private static readonly SKColor Orange = new(0xFF, 0x8A, 0x2A);
    private static readonly SKColor Ink = new(0x02, 0x02, 0x04);

    /// <summary>Pseudo-random but fixed streak lanes for the bottom screen: (y, length, speed factor, phase).</summary>
    private static readonly (float Y, float Len, float Speed, float Phase)[] Streaks = MakeStreaks();

    // ================================================================ AIO pair
    public void DrawAio(SKCanvas c, DashboardState st)
    {
        var s = st.Now;        var m = _m;
        m.Clock.Tick();
        float t = m.Clock.Time, dt = m.Clock.Dt;

        int n = Math.Min(s.RadiatorFans.Length, MaxFans);
        float pumpFrac = Frac(s.PumpDuty, 100, s.PumpRpm, PumpMax);
        var fanFrac = new float[n];
        for (int i = 0; i < n; i++) fanFrac[i] = Frac(At(s.RadiatorFanDuty, i), 100, s.RadiatorFans[i], RadFanMax);

        // Spin every rotor at its real RPM (scaled), hose dashes at the pump's pace.
        Spin(m, 0, s.PumpRpm, dt);
        for (int i = 0; i < n; i++) Spin(m, 1 + i, s.RadiatorFans[i], dt);
        if (!float.IsNaN(s.PumpRpm)) m.Flow = (m.Flow + dt * s.PumpRpm * 0.06f) % 1000;

        // Caption intensity: mostly the radiator fans (the pump just hums along at a fixed duty).
        float effort = n > 0 ? fanFrac.Average() : pumpFrac;
        float raw = Math.Clamp((effort - 0.18f) / 0.72f, 0, 1);
        m.Brrr = float.IsNaN(m.Brrr) ? raw : m.Brrr + (raw - m.Brrr) * Math.Min(1, dt * 3);
        float e = m.Brrr;

        Background(c, W, H * 2);

        // ---------------------------------------------------------------- top screen: the machines
        Label(c, "COOLING DEPARTMENT", 60, 105, 64, Gold, bold: true);
        Label(c, "spin shown at 1/20 speed, for your safety", W - 60, 105, 46, Dim, SKTextAlign.Right);

        int count = n + 1;
        float slot = (W - 120f) / count, size = Math.Min(400, slot - 90), cy = 500;
        float xs0 = 60 + slot / 2, xsN = 60 + slot * (count - 0.5f);
        Hose(c, xs0, xsN, cy + size * 0.18f, m.Flow, !float.IsNaN(s.PumpRpm) && s.PumpRpm > 0);

        Machine(c, m, t, 0, xs0, cy, size, pumpFrac * 0.6f, s.PumpRpm, s.PumpDuty, "PUMP", pump: true, slot);
        for (int i = 0; i < n; i++)
            Machine(c, m, t, 1 + i, 60 + slot * (i + 1.5f), cy, size, fanFrac[i], s.RadiatorFans[i],
                At(s.RadiatorFanDuty, i), n == 1 ? "FAN" : $"FAN {i + 1}", pump: false, slot);
        if (n == 0) Label(c, "no fan headers found (the pump is on its own)", W / 2f, 1000, 46, Dim, SKTextAlign.Center);

        // ---------------------------------------------------------------- bottom screen: the gauge is the text
        c.Save();
        c.Translate(0, H);
        Streak(c, t, e);
        Caption(c, m, t, dt, e);
        Why(c, s.CpuTemp, 820);
        Label(c, Quip(e, s.CpuTemp), W / 2f, 925, 60, Text, SKTextAlign.Center);

        float total = (float.IsNaN(s.PumpRpm) ? 0 : s.PumpRpm) + s.RadiatorFans.Take(n).Where(v => !float.IsNaN(v)).Sum();
        Label(c, total > 0 ? $"combined: {total:#,0} RPM of pure determination" : "combined: -- RPM (they might be on strike)",
            W / 2f, 1015, 48, Dim, SKTextAlign.Center);
        c.Restore();
    }

    // ================================================================ machines
    private static void Spin(Motion m, int slot, float rpm, float dt)
    {
        if (float.IsNaN(rpm) || rpm <= 0) return;
        m.Angle[slot] = (m.Angle[slot] + dt * rpm / RpmPerTurn * 360) % 360;
    }

    /// <summary>One cartoon machine (fan or pump) with its readings underneath.</summary>
    private static void Machine(SKCanvas c, Motion m, float t, int slot, float cx, float cy, float size, float f,
        float rpm, float duty, string name, bool pump, float slotW)
    {
        bool still = float.IsNaN(rpm) || rpm <= 0;
        if (float.IsNaN(f)) f = 0;
        float h = size / 2;

        // Effort makes it shake, then hop.
        float amp = f * f * 16, seed = slot * 1.7f;
        float dx = amp * MathF.Sin(t * 53 + seed) + amp * 0.5f * MathF.Sin(t * 31 + seed * 3);
        float dy = amp * 0.6f * MathF.Sin(t * 61 + seed * 2) - MathF.Abs(MathF.Sin(t * 7 + seed)) * MathF.Max(0, f - 0.55f) * 50;

        Label(c, name, cx, cy - h - 40, 52, f > 0.75f ? Gold : Dim, SKTextAlign.Center, bold: true);
        if (!still) MotionLines(c, t, cx, cy, h, f, seed);

        c.Save();
        c.Translate(cx + dx, cy + dy);
        using var p = new SKPaint { IsAntialias = true };
        SKColor edge = Lerp(GoldDim, Gold, Math.Clamp(f * 1.3f, 0, 1));

        // Little rubber feet.
        p.Color = Track;
        float footW = size * 0.16f;
        c.DrawRoundRect(new SKRect(-h * 0.62f - footW / 2, h - 6, -h * 0.62f + footW / 2, h + 26), 10, 10, p);
        c.DrawRoundRect(new SKRect(h * 0.62f - footW / 2, h - 6, h * 0.62f + footW / 2, h + 26), 10, 10, p);

        if (pump) PumpBody(c, p, m.Angle[slot], h, f, edge, still);
        else FanBody(c, p, m.Angle[slot], h, f, edge, still);
        c.Restore();

        if (still || f < 0.1f) Snore(c, t, cx + h * 0.9f, cy - h - 10, seed);
        if (f > 0.7f) Sweat(c, t, cx, cy, h, f, seed);

        // Readings: the real RPM and duty.
        float big = Math.Min(130, slotW * 0.34f);
        Value(c, F0(rpm), "RPM", cx, 875, big, still ? Dim : Text, SKTextAlign.Center);
        Label(c, "DUTY " + (float.IsNaN(duty) ? "--" : F0(duty) + "%"), cx, 955, 50, Dim, SKTextAlign.Center, bold: true);
        float bw = Math.Min(size, slotW - 60) * 0.8f;
        Bar(c, new SKRect(cx - bw / 2, 985, cx + bw / 2, 1003), float.IsNaN(duty) ? f : duty / 100, pump ? Cool : Gold);
    }

    private static void FanBody(SKCanvas c, SKPaint p, float angle, float h, float f, SKColor edge, bool still)
    {
        var frame = new SKRect(-h, -h, h, h);
        p.Style = SKPaintStyle.Fill;
        p.Color = CardFill;
        c.DrawRoundRect(frame, h * 0.18f, h * 0.18f, p);
        p.Style = SKPaintStyle.Stroke;
        p.StrokeWidth = 8;
        p.Color = edge;
        c.DrawRoundRect(frame, h * 0.18f, h * 0.18f, p);

        // Corner screws.
        float sc = h * 0.8f;
        foreach (var (x, y) in new[] { (-sc, -sc), (sc, -sc), (-sc, sc), (sc, sc) })
        {
            p.Style = SKPaintStyle.Fill; p.Color = Track;
            c.DrawCircle(x, y, h * 0.07f, p);
            p.Style = SKPaintStyle.Stroke; p.StrokeWidth = 4; p.Color = GoldDim;
            c.DrawLine(x - h * 0.04f, y, x + h * 0.04f, y, p);
        }

        float r = h * 0.86f;
        p.Style = SKPaintStyle.Fill; p.Color = Bg;
        c.DrawCircle(0, 0, r, p);
        // A blur disc fills in as the blades get too fast to see.
        if (f > 0.05f && !still) { p.Color = Gold.WithAlpha((byte)(18 + 60 * f)); c.DrawCircle(0, 0, r * 0.96f, p); }
        Rotor(c, p, Blades, angle, r * 0.95f, Gold, f, still);

        p.Style = SKPaintStyle.Fill; p.Color = CardFill;
        c.DrawCircle(0, 0, h * 0.2f, p);
        p.Style = SKPaintStyle.Stroke; p.StrokeWidth = 6; p.Color = edge;
        c.DrawCircle(0, 0, h * 0.2f, p);
        c.DrawCircle(0, 0, r, p);
    }

    private static void PumpBody(SKCanvas c, SKPaint p, float angle, float h, float f, SKColor edge, bool still)
    {
        float bw = h * 0.78f;
        var body = new SKRect(-bw, -h * 0.88f, bw, h);
        p.Style = SKPaintStyle.Fill; p.Color = CardFill;
        c.DrawRoundRect(body, bw * 0.35f, bw * 0.35f, p);
        p.Style = SKPaintStyle.Stroke; p.StrokeWidth = 8; p.Color = edge;
        c.DrawRoundRect(body, bw * 0.35f, bw * 0.35f, p);

        // Cap with two hose fittings.
        p.Style = SKPaintStyle.Fill; p.Color = Track;
        c.DrawRoundRect(new SKRect(-bw * 0.7f, -h * 1.0f, bw * 0.7f, -h * 0.82f), 12, 12, p);
        p.Color = GoldDim;
        c.DrawRoundRect(new SKRect(-bw * 0.5f, -h * 1.12f, -bw * 0.2f, -h * 0.98f), 8, 8, p);
        c.DrawRoundRect(new SKRect(bw * 0.2f, -h * 1.12f, bw * 0.5f, -h * 0.98f), 8, 8, p);

        // Window onto the impeller.
        float r = bw * 0.78f, wy = h * 0.06f;
        c.Save();
        c.Translate(0, wy);
        p.Color = new SKColor(0x04, 0x10, 0x18);
        c.DrawCircle(0, 0, r, p);
        if (f > 0.05f && !still) { p.Color = Cool.WithAlpha((byte)(20 + 50 * f)); c.DrawCircle(0, 0, r * 0.95f, p); }
        Rotor(c, p, Vanes, angle, r * 0.92f, Cool, f, still, stroke: true);
        p.Style = SKPaintStyle.Stroke; p.StrokeWidth = 6; p.Color = edge;
        c.DrawCircle(0, 0, r, p);
        p.Style = SKPaintStyle.Fill; p.Color = Cool;
        c.DrawCircle(0, 0, r * 0.14f, p);
        c.Restore();

        // Tiny status LED that blinks faster with the pump.
        p.Color = still ? Track : Cool;
        c.DrawCircle(bw * 0.62f, h * 0.84f, 9, p);
    }

    /// <summary>A rotor shape at <paramref name="angle"/>, with fainter ghost copies trailing it at speed.</summary>
    private static void Rotor(SKCanvas c, SKPaint p, SKPath shape, float angle, float r, SKColor color, float f,
        bool still, bool stroke = false)
    {
        int ghosts = still ? 0 : (int)(f * 4);
        p.Style = stroke ? SKPaintStyle.Stroke : SKPaintStyle.Fill;
        for (int g = ghosts; g >= 0; g--)
        {
            c.Save();
            c.RotateDegrees(angle - g * 9);
            c.Scale(r);
            p.StrokeWidth = stroke ? 10 / r : 0;
            byte a = g == 0 ? (byte)(255 * (1 - 0.45f * f)) : (byte)(70 / (g + 0.5f));
            p.Color = (still ? new SKColor(0x3A, 0x38, 0x44) : color).WithAlpha(a);
            c.DrawPath(shape, p);
            c.Restore();
        }
        p.StrokeWidth = 4;
    }

    /// <summary>Comic action lines either side of a machine: more, longer and brighter with effort.</summary>
    private static void MotionLines(SKCanvas c, float t, float cx, float cy, float h, float f, float seed)
    {
        if (f < 0.12f) return;
        int lines = 1 + (int)(f * 3.2f);
        using var p = new SKPaint { IsAntialias = true, IsStroke = true, StrokeWidth = 7, StrokeCap = SKStrokeCap.Round };
        for (int k = 0; k < lines; k++)
        {
            float rr = h * 1.18f + k * 30;
            var rect = new SKRect(cx - rr, cy - rr, cx + rr, cy + rr);
            float flick = 0.55f + 0.45f * MathF.Sin(t * (14 + 10 * f) + k * 2.1f + seed);
            p.Color = Gold.WithAlpha((byte)(40 + 150 * f * flick));
            float span = 14 + 22 * f;
            c.DrawArc(rect, 180 - span / 2 + 6 * MathF.Sin(t * 9 + k), span, false, p);
            c.DrawArc(rect, -span / 2 - 6 * MathF.Sin(t * 9 + k), span, false, p);
        }
    }

    /// <summary>"z z z" drifting up from a sleeping machine.</summary>
    private static void Snore(SKCanvas c, float t, float x, float y, float seed)
    {
        for (int k = 0; k < 3; k++)
        {
            float ph = (t * 0.35f + k / 3f + seed * 0.1f) % 1;
            byte a = (byte)(200 * MathF.Sin(ph * MathF.PI));
            Label(c, "z", x + ph * 90 + k * 8, y - ph * 150, 48 + ph * 30, Dim.WithAlpha(a), bold: true);
        }
    }

    /// <summary>Drops of sweat flying off a machine that is working very hard.</summary>
    private static void Sweat(SKCanvas c, float t, float cx, float cy, float h, float f, float seed)
    {
        using var p = new SKPaint { IsAntialias = true };
        for (int k = 0; k < 4; k++)
        {
            float ph = (t * 1.3f + k / 4f + seed * 0.3f) % 1;
            float side = k % 2 == 0 ? -1 : 1;
            float x = cx + side * (h * 0.95f + ph * 150);
            float y = cy - h * 0.9f - ph * 120 + ph * ph * 260;
            p.Color = Cool.WithAlpha((byte)(230 * (1 - ph) * Math.Clamp((f - 0.7f) * 4, 0, 1)));
            using var pb = new SKPathBuilder();
            pb.MoveTo(x, y - 26);
            pb.QuadTo(x + 16, y + 2, x, y + 14);
            pb.QuadTo(x - 16, y + 2, x, y - 26);
            pb.Close();
            using var drop = pb.Detach();
            c.DrawPath(drop, p);
        }
    }

    /// <summary>The coolant hose behind the machines, its dashes flowing with the pump.</summary>
    private static void Hose(SKCanvas c, float x0, float x1, float y, float flow, bool running)
    {
        if (x1 <= x0) return;
        using var p = new SKPaint { IsAntialias = true, IsStroke = true, StrokeCap = SKStrokeCap.Round, StrokeWidth = 34, Color = Track };
        c.DrawLine(x0, y, x1, y, p);
        if (!running) return;
        p.StrokeWidth = 10;
        p.Color = Cool.WithAlpha(150);
        using var dash = SKPathEffect.CreateDash([30, 40], -flow % 70);
        p.PathEffect = dash;
        c.DrawLine(x0, y, x1, y, p);
        p.PathEffect = null;
    }

    // ================================================================ the caption (it is the gauge)
    private static void Caption(SKCanvas c, Motion m, float t, float dt, float e)
    {
        string text = e < 0.08f ? "br."
            : e < 0.3f ? "b" + new string('r', 2 + (int)(e * 6))
            : "B" + new string('R', Math.Clamp(1 + (int)MathF.Round(e * 11), 4, 12));
        float size = 130 + 300 * e;
        SKColor color = e < 0.3f ? Lerp(Dim, Gold, e / 0.3f) : e < 0.7f ? Gold : Lerp(Gold, Orange, (e - 0.7f) / 0.3f);
        float baseline = 430 + size * 0.33f;
        Label(c, "FANS GO", W / 2f, baseline - size * 0.72f - 70, 84, Dim, SKTextAlign.Center, bold: true);

        using var font = new SKFont(BoldFace, size);
        var widths = text.Select(ch => font.MeasureText(ch.ToString())).ToArray();
        float tw = widths.Sum();

        // Past ~80% it takes off and streaks across the screen, right to left.
        float fly = SmoothStep(0.76f, 0.86f, e);
        m.Scroll += dt * fly * (900 + 900 * e);        float period = tw + 360;
        if (fly <= 0) m.Scroll = 0;
        m.Scroll %= period;
        float centered = (W - tw) / 2, start = -m.Scroll;

        float shake = e * e * 26;
        using var fill = new SKPaint { IsAntialias = true };
        using var outline = new SKPaint { IsAntialias = true, IsStroke = true, StrokeWidth = 10 + size * 0.04f, StrokeJoin = SKStrokeJoin.Round, Color = Ink };
        using var shadow = new SKPaint { IsAntialias = true, Color = GoldDim.WithAlpha(150) };

        // Flying, the caption tiles end to end so the screen is never empty; ghost copies trail each one.
        int tiles = fly > 0 ? 1 + (int)MathF.Ceiling(W / period) : 1;
        for (int copy = 0; copy < tiles; copy++)
        {
            float baseX = centered + (start + copy * period - centered) * fly;
            if (baseX > W) break;
            for (int g = fly > 0 ? 3 : 0; g >= 0; g--)
            {
                float x = baseX + g * size * 0.22f * fly;
                for (int i = 0; i < text.Length; i++)
                {
                    float jx = shake * MathF.Sin(t * 47 + i * 1.9f), jy = shake * MathF.Sin(t * 59 + i * 2.7f);
                    float rot = e > 0.45f ? (e - 0.45f) * 12 * MathF.Sin(t * 23 + i) : 0;
                    float lx = x + jx, ly = baseline + jy;
                    if (lx < W + 40 && lx + widths[i] > -40)
                    {
                        c.Save();
                        c.RotateDegrees(rot, lx + widths[i] / 2, ly - size * 0.35f);
                        string ch = text[i].ToString();
                        if (g == 0)
                        {
                            c.DrawText(ch, lx + size * 0.035f, ly + size * 0.035f, SKTextAlign.Left, font, shadow);
                            c.DrawText(ch, lx, ly, SKTextAlign.Left, font, outline);
                            fill.Color = color;
                        }
                        else fill.Color = color.WithAlpha((byte)(70 / g));
                        c.DrawText(ch, lx, ly, SKTextAlign.Left, font, fill);
                        c.Restore();
                    }
                    x += widths[i];
                }
            }
        }
    }

    /// <summary>Horizontal speed streaks behind the caption, faster and denser with effort.</summary>
    private static void Streak(SKCanvas c, float t, float e)
    {
        if (e < 0.2f) return;
        int lanes = (int)(Streaks.Length * Math.Clamp((e - 0.2f) / 0.6f, 0, 1));
        float size = 130 + 300 * e, label = 430 + size * 0.33f - size * 0.72f - 100; // keep clear of "FANS GO"
        using var p = new SKPaint { IsAntialias = true, StrokeWidth = 5, StrokeCap = SKStrokeCap.Round };
        for (int i = 0; i < lanes; i++)
        {
            var (y, len, speed, phase) = Streaks[i];
            if (MathF.Abs(y - label) < 60) continue;
            float l = len * (0.5f + e), span = W + l;
            float x = W - ((t * speed * (500 + 1800 * e) + phase * span) % span);
            p.Color = Gold.WithAlpha((byte)(30 + 70 * e));
            c.DrawLine(x, y, x + l, y, p);
        }
    }

    /// <summary>"why: CPU at 72 °C", the reason in the CPU's heat colour.</summary>
    private static void Why(SKCanvas c, float cpu, float y)
    {
        using var small = new SKFont(SemiFace, 76);
        using var big = new SKFont(BoldFace, 110);
        const string lead = "why:  ";
        string reason = float.IsNaN(cpu) ? "nobody knows (CPU temp --)" : $"CPU at {F0(cpu)} °C";
        float w1 = small.MeasureText(lead), w2 = big.MeasureText(reason), x = (W - w1 - w2) / 2;
        using var p = new SKPaint { IsAntialias = true, Color = Dim };
        c.DrawText(lead, x, y, SKTextAlign.Left, small, p);
        p.Color = Heat(cpu, 40, 65, 88);
        c.DrawText(reason, x + w1, y, SKTextAlign.Left, big, p);
    }

    private static string Quip(float e, float cpu)
    {
        if (!float.IsNaN(cpu) && e > 0.6f && cpu < 50) return "honestly? no idea why. it's quite cool in here.";
        if (!float.IsNaN(cpu) && e < 0.25f && cpu > 82) return "the fans have decided this is fine.";
        return e switch
        {
            < 0.08f => "the fans are asleep. shhh.",
            < 0.3f => "a light breeze. very civilised.",
            < 0.5f => "the fans have noticed something.",
            < 0.7f => "the fans are giving it their all.",
            < 0.86f => "the neighbours are asking questions.",
            _ => "cleared for takeoff.",
        };
    }

    // ================================================================ helpers
    /// <summary>Effort 0..1: the duty if known, else RPM against a nominal maximum; NaN only if neither is known.</summary>
    private static float Frac(float duty, float dutyMax, float rpm, float rpmMax)
    {
        if (!float.IsNaN(duty)) return Math.Clamp(duty / dutyMax, 0, 1);
        if (!float.IsNaN(rpm)) return Math.Clamp(rpm / rpmMax, 0, 1);
        return 0;
    }

    private static float At(float[] a, int i) => i < a.Length ? a[i] : float.NaN;

    private static float SmoothStep(float a, float b, float x)
    {
        float k = Math.Clamp((x - a) / (b - a), 0, 1);
        return k * k * (3 - 2 * k);
    }

    private static (float, float, float, float)[] MakeStreaks()
    {
        var rng = new Random(99);
        return Enumerable.Range(0, 26).Select(_ => (
            40f + (float)rng.NextDouble() * 680,
            120f + (float)rng.NextDouble() * 320,
            0.6f + (float)rng.NextDouble() * 0.8f,
            (float)rng.NextDouble())).ToArray();
    }

    private static SKTypeface Face(string file)
    {
        using var stream = typeof(Gfx).Assembly.GetManifestResourceStream("Fonts." + file)
                           ?? throw new InvalidOperationException($"font resource {file} missing");
        return SKTypeface.FromStream(stream) ?? SKTypeface.Default;
    }

    /// <summary><paramref name="n"/> fat, rounded cartoon fan blades at unit radius.</summary>
    private static SKPath BuildBlades(int n)
    {
        using var pb = new SKPathBuilder();
        for (int b = 0; b < n; b++)
        {
            float a0 = b * MathF.Tau / n;
            SKPoint P(float rr, float a) => new(rr * MathF.Cos(a0 + a), rr * MathF.Sin(a0 + a));
            pb.MoveTo(P(0.2f, -0.35f));
            pb.CubicTo(P(0.55f, -0.45f), P(1.02f, -0.25f), P(0.98f, 0.12f));
            pb.CubicTo(P(0.9f, 0.5f), P(0.5f, 0.55f), P(0.2f, 0.4f));
            pb.Close();
        }
        return pb.Detach();
    }

    /// <summary>Pump impeller: <paramref name="n"/> curved vanes (stroked).</summary>
    private static SKPath BuildVanes(int n)
    {
        using var pb = new SKPathBuilder();
        for (int b = 0; b < n; b++)
        {
            float a0 = b * MathF.Tau / n;
            SKPoint P(float rr, float a) => new(rr * MathF.Cos(a0 + a), rr * MathF.Sin(a0 + a));
            pb.MoveTo(P(0.2f, 0));
            pb.QuadTo(P(0.65f, 0.2f), P(0.92f, 0.9f));
        }
        return pb.Detach();
    }
}
