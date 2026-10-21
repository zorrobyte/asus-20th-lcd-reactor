using SkiaSharp;
using static Rog20Monitor.Gfx;

namespace Rog20Monitor;

/// <summary>
/// The Ryujin 360's own cooling, alive across both AIO screens: the pump impeller and the radiator fans (one
/// rotor per fan header, however many there are) turning at a fixed fraction of their real RPM, coolant flowing
/// round the loop at a pace set by the pump, and each header's duty. Below, a verdict on whether the cooler is
/// keeping up with the CPU, with two minutes of CPU heat against fan effort.
/// </summary>
public sealed class CoolingScene : IScene
{
    private const int W = Panels.W, H = Panels.H;

    /// <summary>Displayed rotation: one turn per second for every 2400 RPM (about 1/144 of real speed).</summary>
    private const float RpmPerTurn = 2400;

    /// <summary>Coolant dash travel, px/s per pump RPM.</summary>
    private const float FlowPerRpm = 0.075f;

    private const float RadFanMax = 2200, PumpMax = 3400, TjMax = 95, TFloor = 30;

    // Rotor slots in Motion.Angle: the pump, then up to six radiator fan headers.
    private const int Pump = 0, Rad0 = 1, MaxRad = 6, Slots = Rad0 + MaxRad;

    /// <summary>History length (one sample a second) of the heat-against-effort graph.</summary>
    private const int Hist = 120;

    public string Id => "cooling";
    public string Name => "Cooling";
    public string Description => "The Ryujin's pump and radiator fans spin at a scaled-down share of their real RPM while coolant flows round the loop, with a verdict on whether the cooler is keeping up with the CPU.";
    public SceneTargets Targets => SceneTargets.Aio;
    public int Order => 44;

    /// <summary>Animation and history state. AIO only, so a single thread draws it.</summary>
    private sealed class Motion
    {
        public readonly AnimClock Clock = new();
        public readonly float[] Angle = new float[Slots];
        public readonly float[] Rate = new float[Slots];
        public float Flow;
        public readonly float[] Heat = new float[Hist], Effort = new float[Hist];          // rings, 0..1
        public readonly float[] HeatOut = new float[Hist], EffortOut = new float[Hist];    // oldest first, for drawing
        public int Head, Count;
        public float NextSample;
        public bool Seeded;
    }

    private readonly Motion _m = new();

    private static readonly SKTypeface BoldFace = Face("BarlowSemiCondensed-Bold.ttf");
    private static readonly SKTypeface SemiFace = Face("BarlowSemiCondensed-SemiBold.ttf");

    // Rotor geometry at unit radius, built once and drawn under a canvas transform.
    private static readonly SKPath FanBlades = BuildFan(7);
    private static readonly SKPath PumpVanes = BuildPump(7);

    private static readonly SKColor BladeEdge = new(0xF2, 0xCC, 0x6A);
    private static readonly SKColor Still = new(0x3A, 0x38, 0x44);
    private static readonly SKColor PumpTint = new(0x2E, 0x8F, 0xBF);

    // ================================================================ AIO pair: loop on top, verdict below
    public void DrawAio(SKCanvas c, DashboardState st)
    {
        var s = st.Now;
        var m = _m;
        Advance(m, s);
        var v = Assess(s);
        Record(m, v);
        Background(c, W, H * 2);

        // ---- Top screen: the loop
        Label(c, "COOLING", 60, 105, 68, Gold, bold: true);
        Label(c, "ROG RYUJIN 360  ·  EDITION 20", W - 60, 105, 46, Dim, SKTextAlign.Right);

        var loop = new SKRect(330, 195, 2130, 840);
        var radiator = new SKRect(690, 268, 2200, 768);
        const float tank = 140, fanY = 518, rpmY = 968, dutyY = 1036;
        Radiator(c, radiator, tank);
        Loop(c, loop, 110, 32, m.Flow, v.HotColor);

        Block(c, new SKRect(90, 278, 570, 758));
        Rotor(c, new SKPoint(330, fanY), 158, m, Pump, v.Pump, Cool, pump: true, "PUMP", 46);
        Rpm(c, 330, rpmY, 112, s.PumpRpm);
        Duty(c, 330, dutyY, s.PumpDuty);

        int n = Math.Min(s.RadiatorFans.Length, MaxRad);
        float coreL = radiator.Left, coreR = radiator.Right - tank;
        if (n == 0) Label(c, "NO FAN DATA", (coreL + coreR) / 2, fanY + 22, 64, Dim, SKTextAlign.Center, bold: true);
        float slot = n == 0 ? 0 : (coreR - coreL) / n, fanR = Math.Min(196, slot / 2 - 54);
        for (int i = 0; i < n; i++)
        {
            float x = coreL + slot * (i + 0.5f), rpm = s.RadiatorFans[i];
            float frac = Frac(At(s.RadiatorFanDuty, i), 100);
            if (float.IsNaN(frac)) frac = Frac(rpm, RadFanMax);
            Rotor(c, new SKPoint(x, fanY), fanR, m, Rad0 + i, frac, Gold, pump: false, $"FAN {i + 1}", 46);
            Rpm(c, x, rpmY, n > 3 ? 80 : 112, rpm);
            Duty(c, x, dutyY, At(s.RadiatorFanDuty, i));
        }

        // ---- Bottom screen: is the Ryujin keeping up with the CPU?
        c.Save();
        c.Translate(0, H);

        var cpu = new SKRect(48, 40, 760, 1040);
        Card(c, cpu, "CPU");
        Gauge(c, new SKPoint(404, 500), 225, 42, st.Ease("coolA.t", s.CpuTemp / TjMax), Heat(s.CpuTemp, 35, 70, 90));
        Value(c, F0(s.CpuTemp), "°C", 404, 565, 190, Text, SKTextAlign.Center);
        Label(c, "PACKAGE", 404, 690, 46, Dim, SKTextAlign.Center, bold: true);
        Pair(c, 110, 850, "CCD1", s.Ccd1);
        Pair(c, 430, 850, "CCD2", s.Ccd2);
        Label(c, "POWER", 110, 975, 50, Dim);
        Value(c, F0(s.CpuPower), "W", 700, 980, 100, Text, SKTextAlign.Right);

        // The verdict on the left; the three things it weighs on the right.
        var ver = new SKRect(792, 40, 2192, 520);
        Card(c, ver, "KEEPING UP?");
        Label(c, v.Verdict, 856, 300, 120, v.Color, bold: true);
        Label(c, v.Headline, 856, 385, 54, Text);
        Label(c, v.Detail, 856, 455, 46, Dim);
        const float mL = 1620, mR = 2130;
        Meter(c, mL, mR, 150, "CPU HEAT", F0(s.CpuTemp) + "°", st.Ease("coolA.h", v.Heat), v.HotColor);
        Meter(c, mL, mR, 285, "FAN EFFORT", Pct(v.Effort), st.Ease("coolA.e", v.Effort), Cool);
        Meter(c, mL, mR, 420, "PUMP", Pct(v.Pump), st.Ease("coolA.p", v.Pump), PumpTint);

        // Two minutes of heat against effort: heat climbing while effort stays flat is the cooler falling behind.
        var hist = new SKRect(792, 552, 2192, 1040);
        Card(c, hist, "LAST 2 MINUTES");
        float lx = hist.Right - 60;
        lx -= Label(c, "FAN EFFORT", lx, hist.Top + 88, 46, Dim, SKTextAlign.Right);
        Swatch(c, lx - 30, hist.Top + 72, Cool);
        lx -= 90;
        lx -= Label(c, "CPU HEAT", lx, hist.Top + 88, 46, Dim, SKTextAlign.Right);
        Swatch(c, lx - 30, hist.Top + 72, v.HotColor);
        History(c, new SKRect(hist.Left + 60, hist.Top + 130, hist.Right - 60, hist.Bottom - 100), m, v.HotColor);

        c.Restore();
    }

    // ================================================================ assessment
    private readonly record struct Assessment(string Verdict, string Headline, string Detail, SKColor Color,
        SKColor HotColor, float Heat, float Effort, float Pump);

    /// <summary>Weighs CPU temperature against how hard the radiator fans (and the pump) are working.</summary>
    private static Assessment Assess(Snapshot s)
    {
        float t = s.CpuTemp;
        float effort = Avg(s.RadiatorFanDuty) / 100;
        if (float.IsNaN(effort)) effort = Avg(s.RadiatorFans) / RadFanMax;
        effort = float.IsNaN(effort) ? float.NaN : Math.Clamp(effort, 0, 1);
        float pump = float.IsNaN(s.PumpDuty) ? Frac(s.PumpRpm, PumpMax) : Math.Clamp(s.PumpDuty / 100, 0, 1);
        float heat = float.IsNaN(t) ? 0 : Math.Clamp((t - TFloor) / (TjMax - TFloor), 0, 1);
        // Coolant leaving the block: gold when warm, towards red as the CPU nears its limit.
        var hot = float.IsNaN(t) ? Gold : Lerp(Gold, Hot, Math.Clamp((t - 65) / 25, 0, 1));
        float e = float.IsNaN(effort) ? 0 : effort;
        string room = float.IsNaN(t) ? "" : $"{MathF.Max(0, TjMax - t):0}° BELOW THE CPU'S LIMIT";
        string fans = float.IsNaN(effort) ? "FAN DUTY UNAVAILABLE" : $"FANS AT {e * 100:0}%  ·  {Spare(e)}";

        int stopped = -1;
        for (int i = 0; i < s.RadiatorFans.Length; i++)
            if (s.RadiatorFans[i] < 1) { stopped = i; break; }   // NaN compares false: unknown is not stopped

        if (s.PumpRpm < 1) return new("PUMP STOPPED", "NO COOLANT FLOW", "CHECK THE AIO", Hot, hot, heat, effort, pump);
        if (float.IsNaN(t)) return new("NO CPU DATA", "TEMPERATURE UNAVAILABLE", fans, Dim, hot, heat, effort, pump);
        if (stopped >= 0 && t >= 60)
            return new("FAN STOPPED", $"FAN {stopped + 1} IS NOT SPINNING", room, Hot, hot, heat, effort, pump);
        if (t >= 88) return new(e >= 0.8f ? "AT THE LIMIT" : "RUNNING HOT", room, fans, Hot, hot, heat, effort, pump);
        if (t >= 76) return new(e >= 0.8f ? "FLAT OUT" : "WORKING HARD", room, fans, Lerp(Gold, Hot, 0.35f), hot, heat, effort, pump);
        if (t < 60 && e < 0.6f) return new("COOL & QUIET", room, fans, Cool, hot, heat, effort, pump);
        return new("KEEPING UP", room, fans, Cool, hot, heat, effort, pump);
    }

    private static string Spare(float effort) =>
        effort < 0.5f ? "PLENTY IN RESERVE" : effort < 0.8f ? "SOME IN RESERVE" : "LITTLE IN RESERVE";

    /// <summary>One heat/effort sample a second into the history rings.</summary>
    private static void Record(Motion m, Assessment v)
    {
        if (!m.Seeded)
        {
            m.Seeded = true;
            // Under ROG20_DEMO the synthetic sensors have a past, so the preview shows a full graph.
            if (Environment.GetEnvironmentVariable("ROG20_DEMO") is { Length: > 0 })
                for (int k = Hist - 1; k >= 1; k--) Push(m, Assess(DemoData.Snapshot(-k)));
        }
        if (m.Clock.Time < m.NextSample) return;
        m.NextSample = m.Clock.Time + 1;
        Push(m, v);
    }

    private static void Push(Motion m, Assessment v)
    {
        m.Heat[m.Head] = v.Heat;
        m.Effort[m.Head] = v.Effort;
        m.Head = (m.Head + 1) % Hist;
        m.Count = Math.Min(m.Count + 1, Hist);
    }

    // ================================================================ animation
    private static void Advance(Motion m, Snapshot s)
    {
        m.Clock.Tick();
        float dt = m.Clock.Dt;
        m.Rate[Pump] = Turns(s.PumpRpm);
        for (int i = 0; i < MaxRad; i++) m.Rate[Rad0 + i] = Turns(At(s.RadiatorFans, i));
        for (int i = 0; i < Slots; i++) m.Angle[i] = (m.Angle[i] + m.Rate[i] * dt) % MathF.Tau;
        float pump = float.IsNaN(s.PumpRpm) ? 0 : Math.Max(0, s.PumpRpm);
        m.Flow = (m.Flow + pump * FlowPerRpm * dt) % 10000f;
    }

    /// <summary>Radians per second shown for <paramref name="rpm"/>.</summary>
    private static float Turns(float rpm) => float.IsNaN(rpm) || rpm <= 0 ? 0 : rpm / RpmPerTurn * MathF.Tau;

    // ================================================================ drawing pieces
    /// <summary>
    /// One rotor: a duty arc (270°, open at the bottom where its name sits), the housing, faint trailing copies
    /// of the blades whose spread grows with speed, the blades and a gold hub.
    /// </summary>
    private static void Rotor(SKCanvas c, SKPoint at, float r, Motion m, int slot, float frac, SKColor accent,
        bool pump, string name, float labelSize)
    {
        float angle = m.Angle[slot], rate = m.Rate[slot];
        bool still = rate <= 0;
        float ring = r + (r > 140 ? 30 : 24);
        var arcRect = new SKRect(at.X - ring, at.Y - ring, at.X + ring, at.Y + ring);

        using var p = new SKPaint { IsAntialias = true, IsStroke = true, StrokeCap = SKStrokeCap.Round, StrokeWidth = 10 };
        p.Color = Track;
        c.DrawArc(arcRect, 135, 270, false, p);
        if (!float.IsNaN(frac) && frac > 0.005f)
        {
            p.Color = accent;
            c.DrawArc(arcRect, 135, 270 * Math.Clamp(frac, 0, 1), false, p);
        }

        // Housing
        p.IsStroke = false;
        p.Color = new SKColor(0x0B, 0x0B, 0x10);
        c.DrawCircle(at, r + 6, p);
        p.IsStroke = true; p.StrokeWidth = 4; p.Color = CardEdge;
        c.DrawCircle(at, r + 6, p);

        c.Save();
        c.Translate(at.X, at.Y);
        c.Scale(r);
        var shape = pump ? PumpVanes : FanBlades;
        float px = 1f / r; // one screen pixel in rotor units
        var bladeColor = still ? Still : pump ? Cool : Gold;

        // Motion trail: the blades a few milliseconds ago, fainter the older they are.
        if (!still)
        {
            float spread = Math.Min(rate * 0.035f, 0.32f);
            for (int g = 3; g >= 1; g--)
            {
                c.Save();
                c.RotateRadians(angle - spread * g);
                Blades(c, shape, pump, bladeColor.WithAlpha((byte)(52 - g * 14)), px, outline: false);
                c.Restore();
            }
        }
        c.Save();
        c.RotateRadians(angle);
        Blades(c, shape, pump, bladeColor, px, outline: !still);
        c.Restore();

        // Hub
        using var hub = new SKPaint { IsAntialias = true, Color = CardFill };
        c.DrawCircle(0, 0, 0.27f, hub);
        hub.IsStroke = true; hub.StrokeWidth = 5 * px; hub.Color = still ? GoldDim : Gold;
        c.DrawCircle(0, 0, 0.27f, hub);
        hub.IsStroke = false;
        c.DrawCircle(0, 0, 0.08f, hub);
        c.Restore();

        Label(c, name, at.X, at.Y + ring + 14, labelSize, still ? Dim : Lerp(Dim, Text, 0.5f), SKTextAlign.Center, bold: true);
    }

    private static void Blades(SKCanvas c, SKPath shape, bool pump, SKColor color, float px, bool outline)
    {
        using var p = new SKPaint { IsAntialias = true, Color = color };
        if (pump)
        {
            p.IsStroke = true; p.StrokeCap = SKStrokeCap.Round; p.StrokeWidth = 0.11f;
            c.DrawPath(shape, p);
            return;
        }
        if (outline)
        {
            // Dark at the hub, bright at the tips: the eye reads the spin from the tips.
            p.Shader = SKShader.CreateRadialGradient(SKPoint.Empty, 1, [color.WithAlpha(35), color.WithAlpha(120)], SKShaderTileMode.Clamp);
            c.DrawPath(shape, p);
            p.Shader.Dispose();
            p.Shader = null;
            p.IsStroke = true; p.StrokeWidth = 4 * px; p.StrokeJoin = SKStrokeJoin.Round; p.Color = BladeEdge.WithAlpha(210);
            c.DrawPath(shape, p);
        }
        else c.DrawPath(shape, p);
    }

    /// <summary>The coolant loop: a dark tube with dashes travelling clockwise, hot along the top, cool along the bottom.</summary>
    private static void Loop(SKCanvas c, SKRect rect, float radius, float tube, float flow, SKColor hot)
    {
        using var pb = new SKPathBuilder();
        pb.AddRoundRect(rect, radius, radius, SKPathDirection.Clockwise);
        using var path = pb.Detach();

        using var p = new SKPaint { IsAntialias = true, IsStroke = true, StrokeWidth = tube, Color = new SKColor(0x16, 0x15, 0x1C) };
        c.DrawPath(path, p);
        p.StrokeWidth = 4; p.Color = CardEdge;
        // Tube walls: two thin outlines either side of the bore.
        using (var pbw = new SKPathBuilder())
        {
            var outer = rect; outer.Inflate(tube / 2, tube / 2);
            var inner = rect; inner.Inflate(-tube / 2, -tube / 2);
            pbw.AddRoundRect(outer, radius + tube / 2, radius + tube / 2, SKPathDirection.Clockwise);
            pbw.AddRoundRect(inner, radius - tube / 2, radius - tube / 2, SKPathDirection.Clockwise);
            using var walls = pbw.Detach();
            c.DrawPath(walls, p);
        }

        using var grad = SKShader.CreateLinearGradient(new SKPoint(0, rect.Top), new SKPoint(0, rect.Bottom), [hot, Cool], SKShaderTileMode.Clamp);
        p.Shader = grad;
        p.StrokeWidth = tube * 0.42f;
        p.Color = SKColors.White.WithAlpha(70);
        c.DrawPath(path, p);

        const float on = 34, off = 46;
        using var dash = SKPathEffect.CreateDash([on, off], (on + off) - flow % (on + off));
        p.PathEffect = dash;
        p.StrokeCap = SKStrokeCap.Round;
        p.Color = SKColors.White;
        c.DrawPath(path, p);
        p.PathEffect = null;
        p.Shader = null;
    }

    /// <summary>Radiator body with its coolant channels and the end tank on the right.</summary>
    private static void Radiator(SKCanvas c, SKRect r, float tank)
    {
        using var p = new SKPaint { IsAntialias = true, Color = CardFill.WithAlpha(235) };
        c.DrawRoundRect(r, 24, 24, p);
        p.IsStroke = true; p.StrokeWidth = 6; p.Color = Track;
        for (float y = r.Top + 30; y < r.Bottom - 20; y += 30) c.DrawLine(r.Left + 24, y, r.Right - tank - 12, y, p);
        p.IsStroke = false; p.Color = new SKColor(0x19, 0x18, 0x21);
        c.DrawRoundRect(new SKRect(r.Right - tank, r.Top, r.Right, r.Bottom), 24, 24, p);
        p.IsStroke = true; p.StrokeWidth = 4; p.Color = CardEdge;
        c.DrawRoundRect(r, 24, 24, p);
        c.DrawLine(r.Right - tank, r.Top, r.Right - tank, r.Bottom, p);
    }

    /// <summary>The CPU block (the pump sits in it on the Ryujin).</summary>
    private static void Block(SKCanvas c, SKRect r)
    {
        using var p = new SKPaint { IsAntialias = true, Color = CardFill };
        c.DrawRoundRect(r, 44, 44, p);
        p.IsStroke = true; p.StrokeWidth = 4; p.Color = GoldDim;
        c.DrawRoundRect(r, 44, 44, p);
    }

    /// <summary>Heat and effort over the last two minutes, with faint quarter lines and a "now" marker.</summary>
    private static void History(SKCanvas c, SKRect r, Motion m, SKColor hot)
    {
        using var grid = new SKPaint { IsAntialias = true, Color = Track, StrokeWidth = 4 };
        for (int q = 0; q <= 4; q++)
        {
            float y = r.Bottom - r.Height * q / 4f;
            c.DrawLine(r.Left, y, r.Right, y, grid);
        }
        // Oldest first; slots not filled yet stay NaN so the graph grows in from the right.
        int missing = Hist - m.Count;
        for (int i = 0; i < Hist; i++)
        {
            int src = (m.Head + i) % Hist;
            bool have = i >= missing;
            m.HeatOut[i] = have ? m.Heat[src] : float.NaN;
            m.EffortOut[i] = have ? m.Effort[src] : float.NaN;
        }
        Spark(c, r, m.EffortOut, 1, Cool);
        Spark(c, r, m.HeatOut, 1, hot);
        Label(c, "2 MIN AGO", r.Left, r.Bottom + 62, 44, Dim);
        Label(c, "NOW", r.Right, r.Bottom + 62, 44, Dim, SKTextAlign.Right);
    }

    private static void Swatch(SKCanvas c, float x, float y, SKColor color)
    {
        using var p = new SKPaint { IsAntialias = true, Color = color };
        c.DrawRoundRect(new SKRect(x - 22, y - 7, x + 22, y + 7), 7, 7, p);
    }

    // ================================================================ text
    /// <summary>An RPM reading centred on <paramref name="x"/>: the number, then "RPM" at the 44 px floor. A stopped pump or fan is called out in red.</summary>
    private static void Rpm(SKCanvas c, float x, float y, float size, float rpm)
    {
        if (!float.IsNaN(rpm) && rpm < 1)
        {
            Label(c, "STOPPED", x, y, size * 0.75f, Hot, SKTextAlign.Center, bold: true);
            return;
        }
        using var big = new SKFont(BoldFace, size);
        using var small = new SKFont(SemiFace, 44);
        string num = F0(rpm);
        float wNum = big.MeasureText(num), gap = 12, wUnit = small.MeasureText("RPM");
        float left = x - (wNum + gap + wUnit) / 2;
        using var p = new SKPaint { IsAntialias = true, Color = Text };
        c.DrawText(num, left, y, SKTextAlign.Left, big, p);
        p.Color = Dim;
        c.DrawText("RPM", left + wNum + gap, y, SKTextAlign.Left, small, p);
    }

    /// <summary>A header's duty under its RPM, e.g. "45% DUTY" (nothing when the board doesn't report it).</summary>
    private static void Duty(SKCanvas c, float x, float y, float duty)
    {
        if (float.IsNaN(duty)) return;
        using var big = new SKFont(BoldFace, 52);
        using var small = new SKFont(SemiFace, 44);
        string num = $"{duty:0}%";
        float wNum = big.MeasureText(num), gap = 12, wUnit = small.MeasureText("DUTY");
        float left = x - (wNum + gap + wUnit) / 2;
        using var p = new SKPaint { IsAntialias = true, Color = Gold };
        c.DrawText(num, left, y, SKTextAlign.Left, big, p);
        p.Color = Dim;
        c.DrawText("DUTY", left + wNum + gap, y, SKTextAlign.Left, small, p);
    }

    private static void Pair(SKCanvas c, float x, float y, string name, float temp)
    {
        float w = Label(c, name, x, y, 50, Dim);
        Label(c, F0(temp) + "°", x + w + 20, y, 76, Heat(temp, 35, 70, 90), bold: true);
    }

    /// <summary>A labelled meter: name on the left, reading on the right, a thick bar below.</summary>
    private static void Meter(SKCanvas c, float left, float right, float y, string name, string reading, float frac, SKColor color)
    {
        Label(c, name, left, y, 48, Dim);
        Label(c, reading, right, y, 64, Text, SKTextAlign.Right, bold: true);
        Bar(c, new SKRect(left, y + 26, right, y + 66), frac, color);
    }

    // ================================================================ helpers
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

    /// <summary><paramref name="n"/> swept fan blades at unit radius.</summary>
    private static SKPath BuildFan(int n)
    {
        const float hub = 0.24f, tip = 0.97f, sweep = 0.62f, wHub = 0.42f, wTip = 0.62f;
        const int steps = 12;
        using var pb = new SKPathBuilder();
        for (int b = 0; b < n; b++)
        {
            float a0 = b * MathF.Tau / n;
            for (int k = 0; k <= steps; k++)
            {
                float t = k / (float)steps, rr = hub + (tip - hub) * t, a = a0 + sweep * MathF.Pow(t, 1.3f);
                var pt = new SKPoint(rr * MathF.Cos(a), rr * MathF.Sin(a));
                if (k == 0) pb.MoveTo(pt); else pb.LineTo(pt);
            }
            for (int k = steps; k >= 0; k--)
            {
                float t = k / (float)steps, rr = hub + (tip - hub) * t;
                float a = a0 + sweep * MathF.Pow(t, 1.3f) - (wHub + (wTip - wHub) * t);
                pb.LineTo(rr * MathF.Cos(a), rr * MathF.Sin(a));
            }
            pb.Close();
        }
        return pb.Detach();
    }

    /// <summary>Pump impeller: <paramref name="n"/> curved vanes (stroked) and a rim.</summary>
    private static SKPath BuildPump(int n)
    {
        using var pb = new SKPathBuilder();
        for (int b = 0; b < n; b++)
        {
            float a0 = b * MathF.Tau / n;
            SKPoint P(float rr, float a) => new(rr * MathF.Cos(a0 + a), rr * MathF.Sin(a0 + a));
            pb.MoveTo(P(0.34f, 0));
            pb.QuadTo(P(0.72f, 0.18f), P(0.9f, 0.85f));
        }
        pb.AddCircle(0, 0, 0.97f, SKPathDirection.Clockwise);
        return pb.Detach();
    }
}
