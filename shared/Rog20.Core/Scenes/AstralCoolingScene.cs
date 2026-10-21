using SkiaSharp;
using static Rog20Monitor.Gfx;

namespace Rog20Monitor;

/// <summary>
/// The ROG Astral RTX 5090's own cooling on its panel: the card's faceted shroud with its three axial fans
/// turning at a fixed fraction of their real RPM (the middle one counter-rotating, as on the card), each fan's
/// RPM and duty, an edge light that runs with the fans, and two minutes of core temperature, memory junction
/// temperature and board power. When the fans park in 0 dB mode the rotors rest and the light breathes blue:
/// silence is a feature, not a fault. A verdict weighs heat against fan duty and the power limit.
/// </summary>
public sealed class AstralCoolingScene : IScene
{
    private const int W = Panels.W, H = Panels.H;

    /// <summary>Displayed rotation: one turn per second for every 2400 RPM (as on the AIO cooling scene).</summary>
    private const float RpmPerTurn = 2400;

    private const float FanMax = 3200, Slowdown = 90, MemLimit = 105, PowerMax = 600;
    private const int MaxFans = 4, Hist = 120;

    public string Id => "astral-cooling";
    public string Name => "Astral Cooling";
    public string Description => "The Astral RTX 5090's three fans spin at a scaled-down share of their real RPM (resting calmly in 0 dB mode), with core and memory temperatures, board power and a verdict on whether the card is keeping up.";
    public SceneTargets Targets => SceneTargets.Gpu;
    public int Order => 70;

    /// <summary>Animation and history state. GPU panel only, so a single thread draws it.</summary>
    private sealed class Motion
    {
        public readonly AnimClock Clock = new();
        public readonly float[] Angle = new float[MaxFans];
        public readonly float[] Rate = new float[MaxFans];
        public float Light;   // edge-light travel, 0..1
        public readonly float[] Core = new float[Hist], Mem = new float[Hist], Power = new float[Hist];
        public readonly float[] Out = new float[Hist];
        public int Head, Count;
        public float NextSample;
        public bool Seeded;
    }

    private readonly Motion _m = new();

    private static readonly SKTypeface BoldFace = Face("BarlowSemiCondensed-Bold.ttf");
    private static readonly SKTypeface SemiFace = Face("BarlowSemiCondensed-SemiBold.ttf");

    /// <summary>Axial-tech style rotor: eleven slim swept blades, joined at the tips by a barrier ring.</summary>
    private static readonly SKPath FanBlades = BuildFan(11);

    private static readonly SKColor BladeEdge = new(0xF2, 0xCC, 0x6A);
    private static readonly SKColor Still = new(0x34, 0x3A, 0x46);
    private static readonly SKColor Housing = new(0x0A, 0x0A, 0x0E);
    private static readonly SKColor ShroudTop = new(0x15, 0x14, 0x1C), ShroudBottom = new(0x0B, 0x0B, 0x10);
    private static readonly SKColor Fin = new(0x17, 0x16, 0x1E);

    // Shroud geometry: angular, with the top-left and bottom-right corners cut like the Astral's.
    private static readonly SKRect Shroud = new(48, 136, 1530, 668);
    private const float Cut = 84;
    private static readonly SKPath ShroudPath = BuildShroud();

    public void DrawGpu(SKCanvas c, DashboardState st)
    {
        var s = st.Now;
        var m = _m;
        int n =s.GpuFans.Length == 0 ? 3 : Math.Min(s.GpuFans.Length, MaxFans);
        bool zeroDb = s.GpuFans.Length > 0 && AllStopped(s.GpuFans);
        Advance(m, s, n, zeroDb);
        Record(m, s);
        var v = Assess(s, zeroDb);
        Background(c, W, H);

        // ---- Header
        float w = Label(c, "ASTRAL", 60, 100, 68, Gold, bold: true);
        Label(c, "COOLING", 60 + w + 22, 100, 68, Text, bold: true);
        Label(c, "ROG  ·  GEFORCE RTX 5090", W - 60, 100, 46, Dim, SKTextAlign.Right);

        // ---- The card: shroud, fins, fans
        DrawShroud(c, m, zeroDb);
        float slot = Shroud.Width / n, r = Math.Min(166, slot / 2 - 72);
        const float fanY = 362, readY = 640;
        for (int i = 0; i < n; i++)
        {
            float x = Shroud.Left + slot * (i + 0.5f);
            float rpm = At(s.GpuFans, i), duty = At(s.GpuFanDuty, i);
            float frac = float.IsNaN(duty) ? Frac(rpm, FanMax) : Math.Clamp(duty / 100, 0, 1);
            bool reverse = n == 3 && i == 1;   // the Astral's centre fan spins the other way
            Fan(c, new SKPoint(x, fanY), r, m, i, frac, reverse, zeroDb);
            Readout(c, x, readY, rpm, duty, zeroDb);
        }

        // ---- Verdict
        var ver = new SKRect(1562, 136, 2192, 668);
        Card(c, ver, "KEEPING UP?");
        Label(c, v.Verdict, ver.Left + 60, 316, 80, v.Color, bold: true);
        Label(c, v.Detail, ver.Left + 60, 380, 46, Dim);
        Meter(c, ver.Left + 60, ver.Right - 60, 474, "FAN DUTY", zeroDb ? "0 dB" : Pct(v.Duty),
            st.Ease("astral.d", v.Duty), zeroDb ? Cool : Gold);
        Meter(c, ver.Left + 60, ver.Right - 60, 590, "POWER LIMIT", Pct(v.Limit),
            st.Ease("astral.l", v.Limit), Heat(v.Limit * 100, 40, 80, 100));

        // ---- Two minutes of what the cooler is fighting
        float tw = (W - 96 - 2 * 32) / 3f;
        var core = new SKRect(48, 700, 48 + tw, 1048);
        var mem = new SKRect(core.Right + 32, 700, core.Right + 32 + tw, 1048);
        var pow = new SKRect(mem.Right + 32, 700, 2192, 1048);
        Tile(c, core, "GPU CORE", F0(s.GpuTemp), "°C", Heat(s.GpuTemp, 35, 70, 85), m, m.Core, 25, Slowdown, "SLOWDOWN 90°");
        Tile(c, mem, "MEMORY", F0(s.GpuMemJunction), "°C", Heat(s.GpuMemJunction, 40, 80, 100), m, m.Mem, 25, MemLimit, "LIMIT 105°");
        Tile(c, pow, "BOARD POWER", F0(s.GpuPower), "W", Gold, m, m.Power, 0, PowerMax, "600 W");
    }

    // ================================================================ assessment
    private readonly record struct Assessment(string Verdict, string Detail, SKColor Color, float Duty, float Limit);

    /// <summary>Weighs core and memory temperature against fan duty, noting when the power limit is the cap.</summary>
    private static Assessment Assess(Snapshot s, bool zeroDb)
    {
        float t = s.GpuTemp, mj = s.GpuMemJunction;
        float duty = Avg(s.GpuFanDuty) / 100;
        if (float.IsNaN(duty)) duty = Avg(s.GpuFans) / FanMax;
        duty = float.IsNaN(duty) ? float.NaN : Math.Clamp(duty, 0, 1);
        float limit = float.IsNaN(s.GpuPowerLimitPct) ? float.NaN : Math.Clamp(s.GpuPowerLimitPct / 100, 0, 1.2f);
        float d = float.IsNaN(duty) ? 0 : duty;
        bool memHot = !float.IsNaN(mj) && mj >= 100, memWarm = !float.IsNaN(mj) && mj >= 92;
        string spare = float.IsNaN(t) ? "" : $"{MathF.Max(0, Slowdown - t):0}°";
        string detail = s.GpuPowerLimitPct >= 97 ? $"POWER-CAPPED  ·  {spare} SPARE" : $"{spare} BEFORE SLOWDOWN";

        if (float.IsNaN(t)) return new("NO GPU DATA", "TEMPERATURE UNAVAILABLE", Dim, duty, limit);
        if (t >= 87 || memHot)
            return new(d >= 0.85f ? "AT THE LIMIT" : "RUNNING HOT", memHot ? $"MEMORY AT {mj:0}°C" : detail, Hot, duty, limit);
        if (t >= 78 || memWarm)
            return new(d >= 0.85f ? "FLAT OUT" : "WORKING HARD", memWarm && t < 78 ? $"MEMORY AT {mj:0}°C" : detail,
                Lerp(Gold, Hot, 0.35f), duty, limit);
        if (zeroDb) return new("0 dB MODE", "FANS PARKED  ·  SILENT", Cool, 0, limit);
        if (t < 60 && d < 0.5f) return new("COOL & QUIET", detail, Cool, duty, limit);
        return new("KEEPING UP", detail, Cool, duty, limit);
    }

    // ================================================================ animation and history
    private static void Advance(Motion m, Snapshot s, int n, bool zeroDb)
    {
        m.Clock.Tick();
        float dt = m.Clock.Dt, sum = 0;
        for (int i = 0; i < MaxFans; i++)
        {
            float rpm = i < n ? At(s.GpuFans, i) : float.NaN;
            m.Rate[i] = float.IsNaN(rpm) || rpm <= 0 ? 0 : rpm / RpmPerTurn * MathF.Tau;
            m.Angle[i] = (m.Angle[i] + m.Rate[i] * dt) % MathF.Tau;
            sum += m.Rate[i];
        }
        // The edge light runs with the fans; in 0 dB it stays put and breathes instead.
        if (!zeroDb) m.Light = (m.Light + (0.08f + sum / n * 0.025f) * dt) % 1f;
    }

    private static void Record(Motion m, Snapshot s)
    {
        if (!m.Seeded)
        {
            m.Seeded = true;
            // Under ROG20_DEMO the synthetic sensors have a past, so the preview shows full graphs.
            if (Environment.GetEnvironmentVariable("ROG20_DEMO") is { Length: > 0 })
                for (int k = Hist - 1; k >= 1; k--) Push(m, DemoData.Snapshot(-k));
        }
        if (m.Clock.Time < m.NextSample) return;
        m.NextSample = m.Clock.Time + 1;
        Push(m, s);
    }

    private static void Push(Motion m, Snapshot s)
    {
        m.Core[m.Head] = s.GpuTemp;
        m.Mem[m.Head] = s.GpuMemJunction;
        m.Power[m.Head] = s.GpuPower;
        m.Head = (m.Head + 1) % Hist;
        m.Count = Math.Min(m.Count + 1, Hist);
    }

    // ================================================================ drawing pieces
    private static void DrawShroud(SKCanvas c, Motion m, bool zeroDb)
    {
        using var p = new SKPaint { IsAntialias = true };
        using (var grad = SKShader.CreateLinearGradient(new SKPoint(0, Shroud.Top), new SKPoint(0, Shroud.Bottom),
                   [ShroudTop, ShroudBottom], SKShaderTileMode.Clamp))
        {
            p.Shader = grad;
            c.DrawPath(ShroudPath, p);
            p.Shader = null;
        }

        // Heatsink fins showing through, clipped to the shroud.
        c.Save();
        c.ClipPath(ShroudPath, antialias: true);
        p.Color = Fin; p.StrokeWidth = 5;
        for (float x = Shroud.Left + 30; x < Shroud.Right - 20; x += 26)
            c.DrawLine(x, Shroud.Top + 26, x, Shroud.Bottom - 26, p);
        c.Restore();

        p.IsStroke = true; p.StrokeWidth = 4; p.Color = CardEdge;
        c.DrawPath(ShroudPath, p);

        // The two cut corners in gold: the Astral's signature facets.
        p.StrokeWidth = 8; p.StrokeCap = SKStrokeCap.Round; p.Color = GoldDim;
        c.DrawLine(Shroud.Left, Shroud.Top + Cut, Shroud.Left + Cut, Shroud.Top, p);
        c.DrawLine(Shroud.Right - Cut, Shroud.Bottom, Shroud.Right, Shroud.Bottom - Cut, p);

        // Edge light along the top: a gold glint that runs with the fans, or a slow blue breath in 0 dB.
        float x0 = Shroud.Left + Cut, x1 = Shroud.Right, y = Shroud.Top;
        if (zeroDb)
        {
            float breath = 0.5f + 0.5f * MathF.Sin(m.Clock.Time * 1.3f);
            p.Color = Cool.WithAlpha((byte)(50 + 110 * breath));
            p.StrokeWidth = 6;
            c.DrawLine(x0 + 40, y, x1 - 40, y, p);
            c.DrawLine(Shroud.Left + 40, Shroud.Bottom, Shroud.Right - Cut - 40, Shroud.Bottom, p);
            return;
        }
        p.Color = GoldDim.WithAlpha(150); p.StrokeWidth = 6;
        c.DrawLine(x0 + 40, y, x1 - 40, y, p);
        c.DrawLine(Shroud.Left + 40, Shroud.Bottom, Shroud.Right - Cut - 40, Shroud.Bottom, p);
        const float glint = 320;
        float span = x1 - x0 + glint, gx = x0 - glint / 2 + span * m.Light;
        using var shine = SKShader.CreateLinearGradient(new SKPoint(gx - glint / 2, 0), new SKPoint(gx + glint / 2, 0),
            [Gold.WithAlpha(0), BladeEdge, Gold.WithAlpha(0)], SKShaderTileMode.Clamp);
        p.Shader = shine; p.StrokeWidth = 8;
        c.DrawLine(Math.Max(x0 + 40, gx - glint / 2), y, Math.Min(x1 - 40, gx + glint / 2), y, p);
        // The same glint on the bottom edge, running the other way.
        float bx = Shroud.Right - Cut - (gx - x0);
        using var shine2 = SKShader.CreateLinearGradient(new SKPoint(bx - glint / 2, 0), new SKPoint(bx + glint / 2, 0),
            [Gold.WithAlpha(0), BladeEdge, Gold.WithAlpha(0)], SKShaderTileMode.Clamp);
        p.Shader = shine2;
        c.DrawLine(Math.Max(Shroud.Left + 40, bx - glint / 2), Shroud.Bottom,
            Math.Min(Shroud.Right - Cut - 40, bx + glint / 2), Shroud.Bottom, p);
        p.Shader = null;
    }

    /// <summary>
    /// One fan: a duty arc, the housing, a motion trail whose spread grows with speed, the blades and their
    /// barrier ring, and the hub. Resting in 0 dB mode, the rotor is dim and its arc breathes blue.
    /// </summary>
    private static void Fan(SKCanvas c, SKPoint at, float r, Motion m, int i, float frac, bool reverse, bool zeroDb)
    {
        float angle = m.Angle[i], rate = m.Rate[i];
        bool still = rate <= 0;
        float ring = r + 26;
        var arcRect = new SKRect(at.X - ring, at.Y - ring, at.X + ring, at.Y + ring);

        using var p = new SKPaint { IsAntialias = true, IsStroke = true, StrokeCap = SKStrokeCap.Round, StrokeWidth = 10 };
        if (zeroDb)
        {
            float breath = 0.5f + 0.5f * MathF.Sin(m.Clock.Time * 1.3f - i * 0.6f);
            p.Color = Lerp(Track, Cool, 0.15f + 0.3f * breath);
            c.DrawCircle(at, ring, p);
        }
        else
        {
            p.Color = Track;
            c.DrawArc(arcRect, 135, 270, false, p);
            if (!float.IsNaN(frac) && frac > 0.005f)
            {
                p.Color = Gold;
                c.DrawArc(arcRect, 135, 270 * Math.Clamp(frac, 0, 1), false, p);
            }
        }

        p.IsStroke = false; p.Color = Housing;
        c.DrawCircle(at, r + 8, p);
        p.IsStroke = true; p.StrokeWidth = 4; p.Color = CardEdge;
        c.DrawCircle(at, r + 8, p);

        c.Save();
        c.Translate(at.X, at.Y);
        // Mirrored blades for the counter-rotating fan; the same positive angle then turns it the other way.
        c.Scale(reverse ? -r : r, r);
        float px = 1f / r;
        var color = still ? Still : Gold;
        if (!still)
        {
            float spread = Math.Min(rate * 0.03f, 0.22f);
            for (int g = 3; g >= 1; g--)
            {
                c.Save();
                c.RotateRadians(angle - spread * g);
                Blades(c, color.WithAlpha((byte)(46 - g * 12)), px, outline: false);
                c.Restore();
            }
        }
        c.Save();
        c.RotateRadians(angle);
        Blades(c, color, px, outline: !still);
        c.Restore();

        // Barrier ring joining the blade tips, then the hub.
        using var q = new SKPaint { IsAntialias = true, IsStroke = true, StrokeWidth = 6 * px, Color = still ? Still : BladeEdge.WithAlpha(200) };
        c.DrawCircle(0, 0, 0.95f, q);
        q.IsStroke = false; q.Color = CardFill;
        c.DrawCircle(0, 0, 0.25f, q);
        q.IsStroke = true; q.StrokeWidth = 5 * px; q.Color = still ? (zeroDb ? Cool.WithAlpha(150) : GoldDim) : Gold;
        c.DrawCircle(0, 0, 0.25f, q);
        q.IsStroke = false;
        c.DrawCircle(0, 0, 0.07f, q);
        c.Restore();
    }

    private static void Blades(SKCanvas c, SKColor color, float px, bool outline)
    {
        using var p = new SKPaint { IsAntialias = true, Color = color };
        if (!outline)
        {
            c.DrawPath(FanBlades, p);
            return;
        }
        p.Shader = SKShader.CreateRadialGradient(SKPoint.Empty, 1, [color.WithAlpha(22), color.WithAlpha(100)], SKShaderTileMode.Clamp);
        c.DrawPath(FanBlades, p);
        p.Shader.Dispose();
        p.Shader = null;
        p.IsStroke = true; p.StrokeWidth = 4 * px; p.StrokeJoin = SKStrokeJoin.Round; p.Color = BladeEdge.WithAlpha(200);
        c.DrawPath(FanBlades, p);
    }

    /// <summary>A fan's reading centred under it: RPM and duty, or a calm "0 dB" when it is parked.</summary>
    private static void Readout(SKCanvas c, float x, float y, float rpm, float duty, bool zeroDb)
    {
        if (zeroDb || (!float.IsNaN(rpm) && rpm < 1))
        {
            Label(c, "0 dB", x, y, 66, zeroDb ? Cool : Dim, SKTextAlign.Center, bold: true);
            return;
        }
        using var big = new SKFont(BoldFace, 66);
        using var small = new SKFont(SemiFace, 44);
        string num = F0(rpm), d = float.IsNaN(duty) ? "" : $"{duty:0}%";
        float wNum = big.MeasureText(num), wUnit = small.MeasureText("RPM"), wDuty = d.Length == 0 ? 0 : big.MeasureText(d) * 0.8f;
        float total = wNum + 10 + wUnit + (wDuty > 0 ? 30 + wDuty : 0), left = x - total / 2;
        using var p = new SKPaint { IsAntialias = true, Color = Text };
        c.DrawText(num, left, y, SKTextAlign.Left, big, p);
        p.Color = Dim;
        c.DrawText("RPM", left + wNum + 10, y, SKTextAlign.Left, small, p);
        if (wDuty <= 0) return;
        using var mid = new SKFont(BoldFace, 66 * 0.8f);
        p.Color = Gold;
        c.DrawText(d, left + wNum + 10 + wUnit + 30, y, SKTextAlign.Left, mid, p);
    }

    /// <summary>A stat tile: title, the reading on the right, and its last two minutes underneath.</summary>
    private static void Tile(SKCanvas c, SKRect r, string title, string number, string unit, SKColor color,
        Motion m, float[] ring, float lo, float hi, string ceiling)
    {
        Card(c, r, title);
        Value(c, number, unit, r.Right - 48, r.Top + 104, 104, color, SKTextAlign.Right);
        int missing = Hist - m.Count;
        for (int i = 0; i < Hist; i++)
        {
            float v = i >= missing ? ring[(m.Head + i) % Hist] : float.NaN;
            m.Out[i] = float.IsNaN(v) ? float.NaN : Math.Clamp((v - lo) / (hi - lo), 0, 1);
        }
        var g = new SKRect(r.Left + 40, r.Top + 140, r.Right - 40, r.Bottom - 30);
        using var line = new SKPaint { Color = Track, StrokeWidth = 4, IsAntialias = true };
        c.DrawLine(g.Left, g.Bottom, g.Right, g.Bottom, line);
        // The graph's ceiling is the part's limit: a dashed line with its name.
        using (var dash = SKPathEffect.CreateDash([14, 14], 0))
        {
            line.PathEffect = dash;
            c.DrawLine(g.Left, g.Top, g.Right, g.Top, line);
            line.PathEffect = null;
        }
        Label(c, ceiling, g.Left, g.Top + 52, 44, Dim);
        Spark(c, g, m.Out, 1, color);
    }

    /// <summary>A labelled meter: name on the left, reading on the right, a thick bar below.</summary>
    private static void Meter(SKCanvas c, float left, float right, float y, string name, string reading, float frac, SKColor color)
    {
        Label(c, name, left, y, 46, Dim);
        Label(c, reading, right, y, 62, Text, SKTextAlign.Right, bold: true);
        Bar(c, new SKRect(left, y + 24, right, y + 62), frac, color);
    }

    // ================================================================ helpers
    private static bool AllStopped(float[] fans)
    {
        foreach (var f in fans) if (float.IsNaN(f) || f >= 1) return false;
        return true;
    }

    private static float At(float[] a, int i) => i < a.Length ? a[i] : float.NaN;

    private static float Avg(float[] a)
    {
        float sum = 0; int n = 0;
        foreach (var v in a) if (!float.IsNaN(v)) { sum += v; n++; }
        return n == 0 ? float.NaN : sum / n;
    }

    private static float Frac(float v, float max) => float.IsNaN(v) ? float.NaN : Math.Clamp(v / max, 0, 1);

    private static string Pct(float f) => float.IsNaN(f) ? "--" : $"{f * 100:0}%";

    private static SKTypeface Face(string file)
    {
        using var stream = typeof(Gfx).Assembly.GetManifestResourceStream("Fonts." + file)
                           ?? throw new InvalidOperationException($"font resource {file} missing");
        return SKTypeface.FromStream(stream) ?? SKTypeface.Default;
    }

    private static SKPath BuildShroud()
    {
        var r = Shroud;
        using var pb = new SKPathBuilder();
        pb.MoveTo(r.Left + Cut, r.Top);
        pb.LineTo(r.Right - 18, r.Top);
        pb.QuadTo(r.Right, r.Top, r.Right, r.Top + 18);
        pb.LineTo(r.Right, r.Bottom - Cut);
        pb.LineTo(r.Right - Cut, r.Bottom);
        pb.LineTo(r.Left + 18, r.Bottom);
        pb.QuadTo(r.Left, r.Bottom, r.Left, r.Bottom - 18);
        pb.LineTo(r.Left, r.Top + Cut);
        pb.Close();
        return pb.Detach();
    }

    /// <summary><paramref name="n"/> slim swept blades at unit radius, reaching the barrier ring.</summary>
    private static SKPath BuildFan(int n)
    {
        const float hub = 0.23f, tip = 0.95f, sweep = 0.78f, wHub = 0.24f, wTip = 0.36f;
        const int steps = 12;
        using var pb = new SKPathBuilder();
        for (int b = 0; b < n; b++)
        {
            float a0 = b * MathF.Tau / n;
            for (int k = 0; k <= steps; k++)
            {
                float t = k / (float)steps, rr = hub + (tip - hub) * t, a = a0 + sweep * MathF.Pow(t, 1.4f);
                var pt = new SKPoint(rr * MathF.Cos(a), rr * MathF.Sin(a));
                if (k == 0) pb.MoveTo(pt); else pb.LineTo(pt);
            }
            for (int k = steps; k >= 0; k--)
            {
                float t = k / (float)steps, rr = hub + (tip - hub) * t;
                float a = a0 + sweep * MathF.Pow(t, 1.4f) - (wHub + (wTip - wHub) * t);
                pb.LineTo(rr * MathF.Cos(a), rr * MathF.Sin(a));
            }
            pb.Close();
        }
        return pb.Detach();
    }
}
