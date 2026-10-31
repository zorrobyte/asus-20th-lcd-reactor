using System.Diagnostics;
using SkiaSharp;
using static Rog20Monitor.Gfx;

namespace Rog20Monitor;

/// <summary>
/// A grand-touring instrument cluster in black and gold: big analog dials with eased needles, a redline,
/// sub-gauges tucked into each dial's open bottom, and a centre trip computer with shift lights. Whenever the
/// scene comes on (or after a pause) the needles do the classic ignition sweep to full scale and back.
/// </summary>
public sealed class ClusterScene : IScene
{
    private const int W = Panels.W, H = Panels.H;

    public string Id => "cluster";
    public string Name => "Cluster";
    public string Description => "A black-and-gold sports-car instrument cluster: a GPU and CPU clock tachometer with a redline, power gauges, temperature dials, shift lights and a trip computer.";
    public SceneTargets Targets => SceneTargets.Both;
    public int Order => 45;

    // ---------------------------------------------------------------- dial specifications
    /// <summary>One analog dial: scale <c>0..Max</c>, numerals every <c>Major</c> (shown divided by <c>Div</c>).</summary>
    private sealed class Dial(string key, string title, string unit, float max, float major, int minorPerMajor, float div, float red)
    {
        public readonly string Key = key, Title = title, Unit = unit;
        public readonly float Max = max, Major = major, Red = red;
        public readonly int MinorPerMajor = minorPerMajor;
        public readonly string[] Numerals = Enumerable.Range(0, (int)MathF.Round(max / major) + 1)
            .Select(i => (i * major / div).ToString("0")).ToArray();
        /// <summary>Scale caption under the hub, e.g. "×100 MHz"; null when the numerals are already in the unit.</summary>
        public string? Caption { get; init; }
    }

    /// <summary>A short curved bar gauge in the open bottom of a big dial.</summary>
    private readonly record struct Sub(string Label, float Value, float Lo, float Hi, string Unit, SKColor Color);

    private static readonly Dial GpuClock = new("gclk", "GPU CORE", "MHz", 3500, 500, 5, 100, 3000) { Caption = "×100 MHz" };
    private static readonly Dial GpuPower = new("gpw", "GPU POWER", "W", 600, 100, 5, 1, 525);
    private static readonly Dial CpuClock = new("cclk", "CPU CLOCK", "MHz", 6000, 1000, 5, 1000, 5600) { Caption = "×1000 MHz" };
    private static readonly Dial CpuPower = new("cpw", "CPU POWER", "W", 250, 50, 5, 1, 210);
    private static readonly Dial GpuTemp = new("gtmp", "GPU TEMP", "°C", 100, 20, 4, 1, 87);
    private static readonly Dial Pump = new("pump", "PUMP", "RPM", 4000, 1000, 5, 1000, 3600) { Caption = "×1000 RPM" };
    private static readonly Dial Fans = new("fans", "RAD FANS", "RPM", 2500, 500, 5, 100, 2200) { Caption = "×100 RPM" };

    // ---------------------------------------------------------------- per-target animation state
    /// <summary>The GPU panel and the AIO are drawn on different threads, so each keeps its own clock.</summary>
    private sealed class Ignition
    {
        private readonly Stopwatch _sw = Stopwatch.StartNew();
        private double _last = -10, _start = -10;

        public float Time { get; private set; }

        /// <summary>0..1..0 over the sweep after the scene (re)appears; 0 otherwise.</summary>
        public float Sweep { get; private set; }

        public void Tick()
        {
            double now = _sw.Elapsed.TotalSeconds;
            if (now - _last > 3) _start = now; // first frame, or the scene was off screen for a while
            _last = now;
            Time = (float)now;
            float u = (float)((now - _start) / SweepSeconds);
            Sweep = u is > 0 and < 1 ? MathF.Sin(MathF.PI * u) : 0;
        }
    }

    private const float SweepSeconds = 1.8f;
    private static readonly Ignition GpuIgn = new(), AioIgn = new();

    // Dial geometry: a 240° scale open at the bottom (Skia angles: 0° = +x, clockwise).
    private const float StartDeg = 150, SweepDeg = 240;

    // ---------------------------------------------------------------- GPU panel
    public void DrawGpu(SKCanvas c, DashboardState st)
    {
        var s = st.Now;
        GpuIgn.Tick();
        Backdrop(c, 0, H);

        const float cy = 545, r = 432;
        float fan = s.GpuFans.Length > 0 ? s.GpuFans.Max() : float.NaN;
        BigDial(c, st, GpuIgn, "g", GpuClock, new SKPoint(480, cy), r, s.GpuCoreClock, F0(s.GpuCoreClock),
            new Sub("TEMP", s.GpuTemp, 30, 100, "°C", Warm(s.GpuTemp, 35, 65, 85)));
        BigDial(c, st, GpuIgn, "g", GpuPower, new SKPoint(W - 480, cy), r, s.GpuPower, F0(s.GpuPower),
            new Sub("MEMORY", s.GpuMemJunction, 30, 110, "°C", Warm(s.GpuMemJunction, 40, 80, 100)));

        var game = st.Game;
        TripComputer(c, st, GpuIgn, "g", new SKRect(W / 2f - 170, 95, W / 2f + 170, 995), s.GpuLoad,
        [
            ("LOAD", F0(s.GpuLoad), "%"),
            ("VRAM", F1(s.VramUsedMb / 1024f), "GB"),
            game != null && !float.IsNaN(game.Fps) ? ("FPS", F0(game.Fps), "") :
            fan is 0 ? ("FANS", "OFF", "") : ("FAN RPM", F0(fan), ""),
        ]);
    }

    // ---------------------------------------------------------------- AIO pair
    public void DrawAio(SKCanvas c, DashboardState st)
    {
        var s = st.Now;
        AioIgn.Tick();
        Backdrop(c, 0, H);
        Backdrop(c, H, H);

        // Top screen: the CPU cluster.
        const float cy = 545, r = 432;
        BigDial(c, st, AioIgn, "a", CpuClock, new SKPoint(480, cy), r, s.CpuClock,
            float.IsNaN(s.CpuClock) ? "--" : F0(s.CpuClock),
            new Sub("TEMP", s.CpuTemp, 30, 100, "°C", Warm(s.CpuTemp, 35, 70, 90)));
        BigDial(c, st, AioIgn, "a", CpuPower, new SKPoint(W - 480, cy), r, s.CpuPower, F0(s.CpuPower),
            new Sub("LOAD", s.CpuLoad, 0, 100, "%", Gold));
        TripComputer(c, st, AioIgn, "a", new SKRect(W / 2f - 170, 95, W / 2f + 170, 995), s.CpuLoad,
        [
            ("CCD1", F0(s.Ccd1), "°C"),
            ("CCD2", F0(s.Ccd2), "°C"),
            ("RAM", F1(s.RamUsedGb), "GB"),
        ]);

        // Bottom screen: three secondary dials and an odometer-style strip. Nothing crosses y = H.
        float fanAvg = s.RadiatorFans.Length > 0 ? s.RadiatorFans.Average() : float.NaN;
        const float my = H + 455, mr = 335;
        MidDial(c, st, AioIgn, GpuTemp, new SKPoint(405, my), mr, s.GpuTemp, F0(s.GpuTemp));
        MidDial(c, st, AioIgn, Pump, new SKPoint(W / 2f, my), mr, s.PumpRpm, F0(s.PumpRpm));
        MidDial(c, st, AioIgn, Fans, new SKPoint(W - 405, my), mr, fanAvg, F0(fanAvg));
        Odometer(c, s, new SKRect(70, H + 870, W - 70, H + 1030));
    }

    // ---------------------------------------------------------------- building blocks
    /// <summary>Near-black with a faint warm vignette at the bottom, like a lit binnacle.</summary>
    private static void Backdrop(SKCanvas c, float top, float h)
    {
        using var p = new SKPaint
        {
            Shader = SKShader.CreateRadialGradient(new SKPoint(W / 2f, top + h * 1.15f), W * 0.6f,
                [Gold.WithAlpha(20), SKColors.Transparent], SKShaderTileMode.Clamp),
        };
        c.DrawRect(0, top, W, h, p);
    }

    /// <summary>
    /// Instrument colouring for temperatures: gold in the normal range, warming to red above <paramref name="mid"/>.
    /// (Gfx.Heat's cool blue end muddies to olive on a gold dial.)
    /// </summary>
    private static SKColor Warm(float v, float lo, float mid, float hi)
    {
        if (float.IsNaN(v)) return Dim;
        return v <= mid ? Gold : Lerp(Gold, Hot, Math.Clamp((v - mid) / (hi - mid), 0, 1));
    }

    private static SKPoint Polar(SKPoint c, float radius, float deg)
    {
        float a = deg * MathF.PI / 180;
        return new SKPoint(c.X + radius * MathF.Cos(a), c.Y + radius * MathF.Sin(a));
    }

    private static SKRect Ring(SKPoint c, float radius) => new(c.X - radius, c.Y - radius, c.X + radius, c.Y + radius);

    /// <summary>Eased needle position 0..1 (with the ignition sweep folded in).</summary>
    private static float Needle(DashboardState st, Ignition ign, string key, float value, float max)
    {
        float f = st.Ease(key, float.IsNaN(value) ? 0 : Math.Clamp(value / max, 0, 1.02f));
        return Math.Max(f, ign.Sweep);
    }

    /// <summary>Face, bezel, scale band, ticks, numerals and needle shared by the big and middle dials.</summary>
    private static void DialFace(SKCanvas c, Dial d, SKPoint ctr, float r, float frac, float numeralSize, float needleIn)
    {
        using var p = new SKPaint { IsAntialias = true };

        // Face: a dark disc, slightly lifted towards the centre, inside a thin gold bezel.
        p.Shader = SKShader.CreateRadialGradient(ctr, r, [new SKColor(0x14, 0x13, 0x18), Bg], SKShaderTileMode.Clamp);
        c.DrawCircle(ctr, r + 6, p);
        p.Shader.Dispose();
        p.Shader = null;
        p.IsStroke = true;
        p.StrokeWidth = 5;
        p.Color = GoldDim;
        c.DrawCircle(ctr, r + 14, p);

        // Scale band: track, redline zone, and the lit sweep up to the needle.
        float band = r - 16, redFrac = d.Red / d.Max;
        var bandRect = Ring(ctr, band);
        p.StrokeWidth = 14;
        p.Color = Track;
        c.DrawArc(bandRect, StartDeg, SweepDeg, false, p);
        p.Color = Hot.WithAlpha(110);
        c.DrawArc(bandRect, StartDeg + SweepDeg * redFrac, SweepDeg * (1 - redFrac), false, p);
        float lit = Math.Clamp(frac, 0, 1);
        if (lit > 0.002f)
        {
            float goldPart = Math.Min(lit, redFrac);
            p.Color = Gold.WithAlpha(210);
            c.DrawArc(bandRect, StartDeg, SweepDeg * goldPart, false, p);
            if (lit > redFrac)
            {
                p.Color = Hot;
                c.DrawArc(bandRect, StartDeg + SweepDeg * redFrac, SweepDeg * (lit - redFrac), false, p);
            }
        }

        // Ticks and numerals.
        int majors = d.Numerals.Length - 1, minors = majors * d.MinorPerMajor;
        p.StrokeCap = SKStrokeCap.Round;
        for (int i = 0; i <= minors; i++)
        {
            float f = (float)i / minors, deg = StartDeg + SweepDeg * f;
            bool major = i % d.MinorPerMajor == 0, red = f >= redFrac - 0.0001f;
            float outer = r - 40, inner = major ? r - 92 : r - 66;
            p.StrokeWidth = major ? 9 : 5;
            p.Color = red ? Hot : major ? Text : Dim;
            c.DrawLine(Polar(ctr, inner, deg), Polar(ctr, outer, deg), p);
        }
        for (int i = 0; i <= majors; i++)
        {
            // Keep each numeral clear of its tick: inset by the text's half-extent along the radius.
            float f = (float)i / majors, deg = StartDeg + SweepDeg * f, rad = deg * MathF.PI / 180;
            float halfW = numeralSize * 0.26f * d.Numerals[i].Length, halfH = numeralSize * 0.36f;
            float extent = halfW * MathF.Abs(MathF.Cos(rad)) + halfH * MathF.Abs(MathF.Sin(rad));
            var at = Polar(ctr, r - 92 - 22 - extent, deg);
            Label(c, d.Numerals[i], at.X, at.Y + numeralSize * 0.36f, numeralSize, f >= redFrac ? Hot : Text, SKTextAlign.Center, bold: true);
        }

        // Needle: a tapered blade from needleIn to just inside the band, gold-white with a soft glow.
        float deg2 = StartDeg + SweepDeg * Math.Clamp(frac, 0, 1.02f);
        float a = deg2 * MathF.PI / 180;
        var u = new SKPoint(MathF.Cos(a), MathF.Sin(a));
        var n = new SKPoint(-u.Y, u.X);
        float tipR = r - 28;
        var b0 = new SKPoint(ctr.X + u.X * needleIn, ctr.Y + u.Y * needleIn);
        var t0 = new SKPoint(ctr.X + u.X * tipR, ctr.Y + u.Y * tipR);
        var blade = new SKPathBuilder();
        blade.MoveTo(b0.X + n.X * 11, b0.Y + n.Y * 11);
        blade.LineTo(t0.X + n.X * 4, t0.Y + n.Y * 4);
        blade.LineTo(t0.X - n.X * 4, t0.Y - n.Y * 4);
        blade.LineTo(b0.X - n.X * 11, b0.Y - n.Y * 11);
        blade.Close();
        using var path = blade.Detach();
        var needleColor = frac > redFrac ? Hot : new SKColor(0xFF, 0x9A, 0x2E);
        p.IsStroke = false;
        p.Color = needleColor.WithAlpha(110);
        p.MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 12);
        c.DrawPath(path, p);
        p.MaskFilter.Dispose();
        p.MaskFilter = null;
        p.Color = needleColor;
        c.DrawPath(path, p);

        // Inner ring that frames the digital readout.
        p.IsStroke = true;
        p.StrokeWidth = 4;
        p.Color = GoldDim.WithAlpha(150);
        c.DrawCircle(ctr, needleIn - 18, p);
    }

    private static void BigDial(SKCanvas c, DashboardState st, Ignition ign, string tgt, Dial d, SKPoint ctr, float r,
        float value, string digits, Sub sub)
    {
        float frac = Needle(st, ign, tgt + d.Key, value, d.Max);
        DialFace(c, d, ctr, r, frac, 64, 210);

        // Hub readout.
        Label(c, d.Title, ctr.X, ctr.Y - 92, 50, Gold, SKTextAlign.Center, bold: true);
        Label(c, digits, ctr.X, ctr.Y + 62, 150, float.IsNaN(value) ? Dim : Text, SKTextAlign.Center, bold: true);
        Label(c, d.Unit, ctr.X, ctr.Y + 128, 48, Dim, SKTextAlign.Center, bold: true);

        // Sub-gauge in the open bottom of the dial: a short concentric arc, filled from the left.
        const float subFrom = 62, subSweep = 56;
        float subR = r - 120;
        var rect = Ring(ctr, subR);
        float sf = st.Ease(tgt + d.Key + "sub", float.IsNaN(sub.Value) ? 0 : Math.Clamp((sub.Value - sub.Lo) / (sub.Hi - sub.Lo), 0, 1));
        sf = Math.Max(sf, ign.Sweep);
        using var p = new SKPaint { IsAntialias = true, IsStroke = true, StrokeWidth = 16, StrokeCap = SKStrokeCap.Round };
        p.Color = Track;
        // Drawn right-to-left on screen is clockwise from 62° to 118°; fill from the left end (118°) instead.
        c.DrawArc(rect, subFrom, subSweep, false, p);
        if (sf > 0.01f)
        {
            p.Color = sub.Color;
            c.DrawArc(rect, subFrom + subSweep, -subSweep * sf, false, p);
        }
        // End marks: a short tick at each end, like C/H on a coolant gauge.
        p.StrokeWidth = 5;
        p.Color = Dim;
        foreach (float deg in (ReadOnlySpan<float>)[subFrom + subSweep, subFrom])
        {
            var a = Polar(ctr, subR - 26, deg);
            var b = Polar(ctr, subR + 26, deg);
            c.DrawLine(a, b, p);
        }
        Label(c, sub.Label, ctr.X, ctr.Y + subR - 70, 44, Dim, SKTextAlign.Center, bold: true);
        Value(c, F0(sub.Value), sub.Unit, ctr.X, ctr.Y + subR + 100, 118, float.IsNaN(sub.Value) ? Dim : sub.Color, SKTextAlign.Center);
    }

    private static void MidDial(SKCanvas c, DashboardState st, Ignition ign, Dial d, SKPoint ctr, float r,
        float value, string digits)
    {
        float frac = Needle(st, ign, "a" + d.Key, value, d.Max);
        DialFace(c, d, ctr, r, frac, 52, 150);
        Label(c, digits, ctr.X, ctr.Y + 40, 118, float.IsNaN(value) ? Dim : Text, SKTextAlign.Center, bold: true);
        Label(c, d.Unit, ctr.X, ctr.Y + 100, 44, Dim, SKTextAlign.Center, bold: true);
        Label(c, d.Title, ctr.X, ctr.Y + r - 40, 52, Gold, SKTextAlign.Center, bold: true);
    }

    /// <summary>The centre column: shift lights, three readouts and the time.</summary>
    private static void TripComputer(SKCanvas c, DashboardState st, Ignition ign, string tgt, SKRect r, float load,
        (string Label, string Value, string Unit)[] rows)
    {
        using var p = new SKPaint { IsAntialias = true };
        p.Color = CardFill;
        c.DrawRoundRect(r, 34, 34, p);
        p.IsStroke = true;
        p.StrokeWidth = 4;
        p.Color = CardEdge;
        c.DrawRoundRect(r, 34, 34, p);
        p.IsStroke = false;

        // Shift lights: seven LEDs that fill with load; above 92 % they flash.
        const int leds = 7;
        float lf = Math.Max(st.Ease(tgt + "shift", float.IsNaN(load) ? 0 : load / 100f), ign.Sweep);
        bool flash = lf > 0.92f && ign.Sweep == 0 && (int)(ign.Time * 6) % 2 == 0;
        float lx0 = r.Left + 50, lx1 = r.Right - 50, ly = r.Top + 70, step = (lx1 - lx0) / (leds - 1);
        for (int i = 0; i < leds; i++)
        {
            bool on = lf * leds > i + 0.35f && !flash;
            var col = i < 4 ? Gold : i < 6 ? new SKColor(0xFF, 0x8A, 0x1E) : Hot;
            p.Color = on ? col : Track;
            var ctr = new SKPoint(lx0 + i * step, ly);
            if (on)
            {
                using var glow = new SKPaint { IsAntialias = true, Color = col.WithAlpha(90), MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 9) };
                c.DrawCircle(ctr, 20, glow);
            }
            c.DrawCircle(ctr, 15, p);
        }

        // Readouts.
        float y = r.Top + 135, rowH = 205;
        p.StrokeWidth = 4;
        p.IsStroke = true;
        for (int i = 0; i < rows.Length; i++)
        {
            var (label, value, unit) = rows[i];
            float top = y + i * rowH;
            p.Color = Track;
            c.DrawLine(r.Left + 40, top, r.Right - 40, top, p);
            Label(c, label, r.MidX, top + 68, 46, Gold, SKTextAlign.Center, bold: true);
            if (unit.Length > 0) Value(c, value, unit, r.MidX, top + 176, 116, value == "--" ? Dim : Text, SKTextAlign.Center);
            else Label(c, value, r.MidX, top + 176, 116, value == "--" ? Dim : Text, SKTextAlign.Center, bold: true);
        }
        float bottom = y + rows.Length * rowH;
        p.Color = Track;
        c.DrawLine(r.Left + 40, bottom, r.Right - 40, bottom, p);
        Label(c, SceneClock.Now.ToString("HH:mm"), r.MidX, r.Bottom - 40, 72, Dim, SKTextAlign.Center, bold: true);
    }

    /// <summary>Bottom AIO strip: memory, network and the hottest drive, like an odometer line.</summary>
    private static void Odometer(SKCanvas c, Snapshot s, SKRect r)
    {
        using var p = new SKPaint { IsAntialias = true, Color = CardFill };
        c.DrawRoundRect(r, 34, 34, p);
        p.IsStroke = true;
        p.StrokeWidth = 4;
        p.Color = CardEdge;
        c.DrawRoundRect(r, 34, 34, p);

        var (dv, du) = Rate(s.NetDown);
        float drive = s.Drives.Count > 0 ? s.Drives.Max(d => d.Temp) : float.NaN;
        var cells = new (string Label, string Value, string Unit, SKColor Color)[]
        {
            ("RAM", F1(s.RamUsedGb), "GB", Text),
            ("NET", dv, du, Text),
            ("NVME", F0(drive), "°C", Warm(drive, 30, 55, 75)),
            ("DIMM", F0(s.DimmMax), "°C", Warm(s.DimmMax, DimmCool, DimmWarm, DimmLimit)),
        };
        float cw = r.Width / cells.Length, baseY = r.MidY + 34;
        for (int i = 0; i < cells.Length; i++)
        {
            float x = r.Left + i * cw;
            if (i > 0)
            {
                p.Color = Track;
                c.DrawLine(x, r.Top + 30, x, r.Bottom - 30, p);
            }
            var (label, value, unit, color) = cells[i];
            Label(c, label, x + 50, baseY, 48, Gold, bold: true);
            Value(c, value, unit, x + cw - 50, baseY + 8, 104, value == "--" ? Dim : color, SKTextAlign.Right);
        }
    }
}
