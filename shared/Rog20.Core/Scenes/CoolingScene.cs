using SkiaSharp;
using static Rog20Monitor.Gfx;

namespace Rog20Monitor;

/// <summary>
/// The cooling system, alive: the AIO pump impeller and the three radiator fans drawn as rotors that turn at a
/// fixed fraction of their real RPM (so a fan at twice the RPM visibly spins twice as fast), coolant flowing
/// round a stylised loop at a pace set by the pump, the GPU fans (still when in 0 dB mode), and a verdict on
/// whether the fans are keeping up with the CPU's heat.
/// </summary>
public sealed class CoolingScene : IScene
{
    private const int W = Panels.W, H = Panels.H;

    /// <summary>Displayed rotation: one turn per second for every 2400 RPM (about 1/144 of real speed).</summary>
    private const float RpmPerTurn = 2400;

    /// <summary>Coolant dash travel, px/s per pump RPM.</summary>
    private const float FlowPerRpm = 0.075f;

    private const float RadFanMax = 2200, PumpMax = 3400, GpuFanMax = 3200, TjMax = 95;

    // Rotor slots in Motion.Angle: pump, three radiator fans, then up to four GPU fans.
    private const int Pump = 0, Rad0 = 1, Gpu0 = 4, Slots = 8;

    public string Id => "cooling";
    public string Name => "Cooling";
    public string Description => "The pump and radiator fans spin at a scaled-down share of their real RPM while coolant flows round the loop, with GPU fans, CPU heat and fan effort side by side.";
    public SceneTargets Targets => SceneTargets.Both;
    public int Order => 44;

    /// <summary>Animation state; the GPU panel and the AIO pair are drawn on different threads, so one each.</summary>
    private sealed class Motion
    {
        public readonly AnimClock Clock = new();
        public readonly float[] Angle = new float[Slots];
        public readonly float[] Rate = new float[Slots];
        public float Flow;
    }

    private readonly Motion _gpu = new(), _aio = new();

    private static readonly SKTypeface BoldFace = Face("BarlowSemiCondensed-Bold.ttf");
    private static readonly SKTypeface SemiFace = Face("BarlowSemiCondensed-SemiBold.ttf");

    // Rotor geometry at unit radius, built once and drawn under a canvas transform.
    private static readonly SKPath FanBlades = BuildFan(7);
    private static readonly SKPath PumpVanes = BuildPump(7);

    private static readonly SKColor BladeEdge = new(0xF2, 0xCC, 0x6A);
    private static readonly SKColor Still = new(0x3A, 0x38, 0x44);

    // ================================================================ AIO pair: loop on top, verdict below
    public void DrawAio(SKCanvas c, DashboardState st)
    {
        var s = st.Now;
        var m = _aio;
        Advance(m, s);
        Background(c, W, H * 2);
        var v = Assess(s);

        // ---- Top screen: the loop
        Label(c, "COOLING", 60, 105, 68, Gold, bold: true);
        Label(c, "ROG RYUJIN 360  ·  EDITION 20", W - 60, 105, 46, Dim, SKTextAlign.Right);

        var loop = new SKRect(330, 195, 2130, 840);
        var radiator = new SKRect(690, 268, 2200, 768);
        const float tank = 140, fanY = 518, fanR = 172;
        Radiator(c, radiator, tank);
        Loop(c, loop, 110, 32, m.Flow, v.HotColor);

        var block = new SKRect(90, 278, 570, 758);
        Block(c, block);
        Rotor(c, new SKPoint(330, fanY), 158, m, Pump, Frac(s.PumpRpm, PumpMax), Cool, pump: true, "PUMP", 46);
        Rpm(c, 330, 1012, 112, s.PumpRpm, gpuFan: false);

        float coreL = radiator.Left, coreR = radiator.Right - tank, slot = (coreR - coreL) / 3;
        for (int i = 0; i < 3; i++)
        {
            float x = coreL + slot * (i + 0.5f), rpm = At(s.RadiatorFans, i);
            Rotor(c, new SKPoint(x, fanY), fanR, m, Rad0 + i, Frac(rpm, RadFanMax), Gold, pump: false, $"FAN {i + 1}", 46);
            Rpm(c, x, 1012, 112, rpm, gpuFan: false);
        }

        // ---- Bottom screen: is the cooling keeping up?
        c.Save();
        c.Translate(0, H);

        var cpu = new SKRect(48, 40, 760, 1040);
        Card(c, cpu, "CPU");
        Gauge(c, new SKPoint(404, 545), 235, 42, st.Ease("coolA.t", s.CpuTemp / TjMax), Heat(s.CpuTemp, 35, 70, 90));
        Value(c, F0(s.CpuTemp), "°C", 404, 612, 190, Text, SKTextAlign.Center);
        Pair(c, 110, 960, "CCD1", s.Ccd1);
        Pair(c, 430, 960, "CCD2", s.Ccd2);

        var bal = new SKRect(792, 40, 1448, 1040);
        Card(c, bal, "BALANCE");
        Label(c, v.Verdict, bal.MidX, 270, 84, v.Color, SKTextAlign.Center, bold: true);
        Label(c, v.Detail, bal.MidX, 345, 48, Dim, SKTextAlign.Center);
        Meter(c, bal.Left + 60, bal.Right - 60, 510, "CPU HEAT", F0(s.CpuTemp) + "°C",
            st.Ease("coolA.h", v.Heat), Heat(s.CpuTemp, 35, 70, 90));
        Meter(c, bal.Left + 60, bal.Right - 60, 720, "FAN EFFORT", Pct(v.Effort),
            st.Ease("coolA.e", v.Effort), Cool);
        Label(c, "POWER", bal.Left + 60, 960, 50, Dim);
        Value(c, F0(s.CpuPower), "W", bal.Right - 60, 960, 116, Text, SKTextAlign.Right);

        var gpu = new SKRect(1480, 40, 2192, 1040);
        Card(c, gpu, "GPU FANS");
        GpuFans(c, gpu, s, m, 470, 132, 790, 96);
        Label(c, "GPU", gpu.Left + 60, 960, 50, Dim);
        Label(c, F0(s.GpuTemp) + "°C", gpu.Right - 60, 960, 76, Heat(s.GpuTemp, 35, 65, 85), SKTextAlign.Right, bold: true);

        c.Restore();
    }

    // ================================================================ RTX 5090 panel: everything on one screen
    public void DrawGpu(SKCanvas c, DashboardState st)
    {
        var s = st.Now;
        var m = _gpu;
        Advance(m, s);
        Background(c, W, H);
        var v = Assess(s);

        Label(c, "COOLING", 60, 100, 68, Gold, bold: true);
        Label(c, v.Verdict, W - 60, 100, 60, v.Color, SKTextAlign.Right, bold: true);

        var loop = new SKRect(250, 205, 1390, 725);
        var radiator = new SKRect(520, 270, 1460, 660);
        const float tank = 120, fanY = 465, fanR = 100;
        Radiator(c, radiator, tank);
        Loop(c, loop, 90, 28, m.Flow, v.HotColor);

        Block(c, new SKRect(80, 295, 420, 635));
        Rotor(c, new SKPoint(250, fanY), 112, m, Pump, Frac(s.PumpRpm, PumpMax), Cool, pump: true, "PUMP", 44);
        Rpm(c, 250, 845, 84, s.PumpRpm, gpuFan: false);

        float coreL = radiator.Left, coreR = radiator.Right - tank, slot = (coreR - coreL) / 3;
        for (int i = 0; i < 3; i++)
        {
            float x = coreL + slot * (i + 0.5f), rpm = At(s.RadiatorFans, i);
            Rotor(c, new SKPoint(x, fanY), fanR, m, Rad0 + i, Frac(rpm, RadFanMax), Gold, pump: false, $"FAN {i + 1}", 44);
            Rpm(c, x, 845, 84, rpm, gpuFan: false);
        }

        var gpu = new SKRect(1510, 150, 2192, 900);
        Card(c, gpu, "GPU FANS");
        GpuFans(c, gpu, s, m, 440, 104, 690, 84);
        Label(c, "GPU", gpu.Left + 56, 850, 50, Dim);
        Label(c, F0(s.GpuTemp) + "°C", gpu.Right - 56, 850, 72, Heat(s.GpuTemp, 35, 65, 85), SKTextAlign.Right, bold: true);

        // Heat against effort, the two things the verdict weighs.
        var strip = new SKRect(48, 930, 2192, 1050);
        Card(c, strip);
        float w = Label(c, "CPU HEAT", 96, 1010, 50, Dim);
        Label(c, F0(s.CpuTemp) + "°C", 96 + w + 24, 1012, 72, Text, bold: true);
        Bar(c, new SKRect(470, 972, 1040, 1008), st.Ease("coolG.h", v.Heat), Heat(s.CpuTemp, 35, 70, 90));
        w = Label(c, "FAN EFFORT", 1140, 1010, 50, Dim);
        Label(c, Pct(v.Effort), 1140 + w + 24, 1012, 72, Text, bold: true);
        Bar(c, new SKRect(1570, 972, 2140, 1008), st.Ease("coolG.e", v.Effort), Cool);
    }

    // ================================================================ assessment
    private readonly record struct Assessment(string Verdict, string Detail, SKColor Color, SKColor HotColor, float Heat, float Effort);

    /// <summary>Weighs CPU temperature against how hard the radiator fans are working.</summary>
    private static Assessment Assess(Snapshot s)
    {
        float t = s.CpuTemp;
        float fans = Avg(s.RadiatorFans);
        float effort = float.IsNaN(fans) ? float.NaN : Math.Clamp(fans / RadFanMax, 0, 1);
        float heat = float.IsNaN(t) ? 0 : Math.Clamp((t - 30) / (TjMax - 30), 0, 1);
        // Coolant leaving the block: gold when warm, towards red as the CPU nears its limit.
        var hot = float.IsNaN(t) ? Gold : Lerp(Gold, Hot, Math.Clamp((t - 65) / 25, 0, 1));
        string room = float.IsNaN(t) ? "" : $"{MathF.Max(0, TjMax - t):0}° BELOW LIMIT";
        float e = float.IsNaN(effort) ? 0 : effort;

        if (float.IsNaN(t)) return new("NO CPU DATA", "TEMPERATURE UNAVAILABLE", Dim, hot, heat, effort);
        if (t >= 88) return new(e >= 0.8f ? "AT THE LIMIT" : "RUNNING HOT", room, Hot, hot, heat, effort);
        if (t >= 76) return new("WORKING HARD", room, Lerp(Gold, Hot, 0.35f), hot, heat, effort);
        if (t < 60 && e < 0.6f) return new("COOL & QUIET", room, Cool, hot, heat, effort);
        return new("KEEPING UP", room, Cool, hot, heat, effort);
    }

    // ================================================================ animation
    private static void Advance(Motion m, Snapshot s)
    {
        m.Clock.Tick();
        float dt = m.Clock.Dt;
        m.Rate[Pump] = Turns(s.PumpRpm);
        for (int i = 0; i < 3; i++) m.Rate[Rad0 + i] = Turns(At(s.RadiatorFans, i));
        for (int i = 0; i < 4; i++) m.Rate[Gpu0 + i] = Turns(At(s.GpuFans, i));
        for (int i = 0; i < Slots; i++) m.Angle[i] = (m.Angle[i] + m.Rate[i] * dt) % MathF.Tau;
        float pump = float.IsNaN(s.PumpRpm) ? 0 : Math.Max(0, s.PumpRpm);
        m.Flow = (m.Flow + pump * FlowPerRpm * dt) % 10000f;
    }

    /// <summary>Radians per second shown for <paramref name="rpm"/>.</summary>
    private static float Turns(float rpm) => float.IsNaN(rpm) || rpm <= 0 ? 0 : rpm / RpmPerTurn * MathF.Tau;

    // ================================================================ drawing pieces
    /// <summary>
    /// One rotor: an RPM arc (270°, open at the bottom where its name sits), the housing, faint trailing copies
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

    /// <summary>GPU fan rotors spread across a card, each with its RPM (or 0 dB) and share of maximum below.</summary>
    private static void GpuFans(SKCanvas c, SKRect card, Snapshot s, Motion m, float y, float maxR, float valueY, float valueSize)
    {
        int n = Math.Min(s.GpuFans.Length, 4);
        if (n == 0)
        {
            Label(c, "NO FAN DATA", card.MidX, y + 20, 56, Dim, SKTextAlign.Center, bold: true);
            return;
        }
        float slot = (card.Width - 40) / n;
        float r = Math.Min(maxR, slot / 2 - 36);
        for (int i = 0; i < n; i++)
        {
            float x = card.Left + 20 + slot * (i + 0.5f), rpm = s.GpuFans[i];
            Rotor(c, new SKPoint(x, y), r, m, Gpu0 + i, Frac(rpm, GpuFanMax), Gold, pump: false, $"FAN {i + 1}", 44);
            Rpm(c, x, valueY, valueSize, rpm, gpuFan: true);
        }
    }

    // ================================================================ text
    /// <summary>
    /// An RPM reading centred on <paramref name="x"/>: the number, then "RPM" at the 44 px floor. A stopped GPU fan
    /// is its 0 dB mode; a stopped pump or radiator fan is a fault, so it is called out in red.
    /// </summary>
    private static void Rpm(SKCanvas c, float x, float y, float size, float rpm, bool gpuFan)
    {
        if (!float.IsNaN(rpm) && rpm < 1)
        {
            if (gpuFan) Label(c, "0 dB", x, y, size, Cool, SKTextAlign.Center, bold: true);
            else Label(c, "STOPPED", x, y, size * 0.75f, Hot, SKTextAlign.Center, bold: true);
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

    private static void Pair(SKCanvas c, float x, float y, string name, float temp)
    {
        float w = Label(c, name, x, y, 50, Dim);
        Label(c, F0(temp) + "°", x + w + 20, y, 76, Heat(temp, 35, 70, 90), bold: true);
    }

    /// <summary>A labelled meter: name on the left, reading on the right, a thick bar below.</summary>
    private static void Meter(SKCanvas c, float left, float right, float y, string name, string reading, float frac, SKColor color)
    {
        Label(c, name, left, y, 50, Dim);
        Label(c, reading, right, y, 72, Text, SKTextAlign.Right, bold: true);
        Bar(c, new SKRect(left, y + 36, right, y + 84), frac, color);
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
