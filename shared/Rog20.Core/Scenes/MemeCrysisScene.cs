using SkiaSharp;
using static Rog20Monitor.Gfx;

namespace Rog20Monitor;

/// <summary>
/// "But can it run Crysis?", answered live. An answer engine "analyses" the card one reading at a time (load,
/// clock against a 2007 flagship, free VRAM against what Crysis asked for, temperature, power headroom) while a
/// scan bar sweeps the list, then stamps a verdict that escalates each cycle: "YES.", "YES, AT 4K, WHILE
/// STREAMING", how many copies would fit in free VRAM... While a game runs the verdict is simply that game and its
/// frame rate ("SO… YES."); at full load it is busy running something else. A footnote answers the follow-up
/// question with a fan that spins at the card's real fan speed. Typography and drawn shapes only (GPU panel).
/// </summary>
public sealed class MemeCrysisScene : IScene
{
    private const int W = Panels.W, H = Panels.H;

    /// <summary>One answer cycle: <see cref="ScanSecs"/> of analysis, then the verdict for the rest.</summary>
    private const float CycleSecs = 15, ScanSecs = 4.6f;

    /// <summary>2007 yardsticks: a flagship card's core clock (MHz) and Crysis's minimum video memory (MB).</summary>
    private const float FlagshipMhz2007 = 575, CrysisVramMb = 256;

    public string Id => "meme-crysis";
    public string Name => "Can It Run Crysis?";
    public string Description => "The eternal question, answered live: an answer engine scans the GPU's load, clocks, VRAM, temperature and power headroom, then stamps an escalating verdict, or names the game it is already running and its frame rate.";
    public SceneTargets Targets => SceneTargets.Gpu;
    public int Order => 93;

    private static readonly SKTypeface BoldFace = Face("BarlowSemiCondensed-Bold.ttf");
    private static readonly SKTypeface SemiFace = Face("BarlowSemiCondensed-SemiBold.ttf");
    private static readonly SKPath FanPath = BuildFan(7);
    private static readonly SKColor QuipColor = Lerp(GoldDim, Gold, 0.75f);

    private static readonly string[] ScanQuips =
    [
        "LOOKING UP 2007 SYSTEM REQUIREMENTS",
        "COMPARING TO A 2007 FLAGSHIP",
        "COUNTING SHADER CORES ON FINGERS",
        "ASKING THE FANS POLITELY",
        "RENDERING ONE (1) JUNGLE IN ITS HEAD",
    ];

    // Animation state (GPU panel only, so one set).
    private readonly AnimClock _clock = new();
    private float _fanAngle;
    private int _cycle = -1;
    private Kind _kind;

    private enum Kind { NoData, Game, Busy, Hot, Yes, Streaming, Copies, Effortless }

    private readonly record struct Line(string Text, float Size, SKColor Color);

    // ---------------------------------------------------------------- frame

    public void DrawGpu(SKCanvas c, DashboardState st)
    {
        _clock.Tick();
        var s = st.Now;
        float t = _clock.Time;
        int cycle = (int)(t / CycleSecs);
        float phase = t - cycle * CycleSecs;
        if (cycle != _cycle) { _cycle = cycle; _kind = Choose(s, st.Game, cycle); }
        // A game starting or stopping mid-verdict changes the answer at once.
        if ((st.Game != null) != (_kind == Kind.Game)) _kind = Choose(s, st.Game, cycle);

        Background(c, W, H);
        Headline(c, t);

        var left = new SKRect(48, 262, 1176, 900);
        var right = new SKRect(1208, 262, 2192, 900);
        Analysis(c, s, left, phase);
        if (phase < ScanSecs) Scanning(c, right, phase, t);
        else Verdict(c, right, Lines(s, st.Game, _kind), phase - ScanSecs, t);

        Footnote(c, s, t);
    }

    // ---------------------------------------------------------------- header

    private static void Headline(SKCanvas c, float t)
    {
        const float size = 168, y = 214;
        using var bold = new SKFont(BoldFace, size);
        const string a = "BUT CAN IT RUN ", b = "CRYSIS?";
        float wa = bold.MeasureText(a), wb = bold.MeasureText(b), x = (W - wa - wb) / 2;
        using var p = new SKPaint { IsAntialias = true, Color = Text };
        c.DrawText(a, x, y, SKTextAlign.Left, bold, p);

        // The question word shimmers: a soft highlight drifts across the gold.
        float sx = x + wa + (wb + 400) * ((t * 0.18f) % 1) - 200;
        using var shimmer = new SKPaint
        {
            IsAntialias = true,
            Shader = SKShader.CreateLinearGradient(new SKPoint(sx - 200, 0), new SKPoint(sx + 200, 0),
                [Gold, new SKColor(0xFF, 0xE6, 0xA6), Gold], [0, 0.5f, 1], SKShaderTileMode.Clamp),
        };
        c.DrawText(b, x + wa, y, SKTextAlign.Left, bold, shimmer);
        Label(c, "THE ETERNAL QUESTION  ·  ANSWERED LIVE FROM REAL SENSOR DATA", W / 2f, 62, 44, Dim, SKTextAlign.Center);
    }

    // ---------------------------------------------------------------- analysis list

    private static (string Label, string Value, string Quip, SKColor Color)[] Rows(Snapshot s)
    {
        float load = s.GpuLoad, clk = s.GpuCoreClock, temp = s.GpuTemp, pl = s.GpuPowerLimitPct;
        float freeMb = s.VramTotalMb - s.VramUsedMb;
        float head = float.IsNaN(pl) ? float.NaN : Math.Max(0, 100 - pl);
        return
        [
            ("GPU LOAD", float.IsNaN(load) ? "--" : $"{load:0}%",
                float.IsNaN(load) ? "SHY" : load < 15 ? "BORED" : load < 60 ? "WARMED UP" : load < 90 ? "WORKING" : "BUSY",
                Heat(load, 0, 60, 100)),
            ("CORE CLOCK", float.IsNaN(clk) ? "--" : $"{clk:0} MHz",
                float.IsNaN(clk) ? "UNKNOWN" : $"{clk / FlagshipMhz2007:0.0}× A 2007 FLAGSHIP", Gold),
            ("FREE VRAM", float.IsNaN(freeMb) ? "--" : $"{freeMb / 1024:0.0} GB",
                float.IsNaN(freeMb) ? "UNKNOWN" : $"{freeMb / CrysisVramMb:0}× CRYSIS MINIMUM", Gold),
            ("GPU TEMP", float.IsNaN(temp) ? "--" : $"{temp:0} °C",
                float.IsNaN(temp) ? "UNKNOWN" : temp < 50 ? "ICE COLD" : temp < 70 ? "COMFY" : temp < 83 ? "TOASTY" : "SPICY",
                Heat(temp, 35, 65, 88)),
            ("POWER HEADROOM", float.IsNaN(head) ? "--" : $"{head:0}%",
                float.IsNaN(head) ? "UNKNOWN" : head > 50 ? "PLENTY" : head > 15 ? "SOME" : "NONE. IT'S TRYING",
                float.IsNaN(head) ? Dim : Lerp(Hot, Gold, Math.Clamp(head / 40, 0, 1))),
        ];
    }

    private static void Analysis(SKCanvas c, Snapshot s, SKRect r, float phase)
    {
        Card(c, r, "ANSWER ENGINE");
        var rows = Rows(s);
        const float top = 452, step = 98;
        float per = ScanSecs / rows.Length;
        using var p = new SKPaint { IsAntialias = true };
        for (int i = 0; i < rows.Length; i++)
        {
            float y = top + i * step;
            float done = phase >= ScanSecs ? 1 : Math.Clamp((phase - i * per) / per, 0, 1);
            bool active = phase < ScanSecs && done > 0 && done < 1;

            if (active)
            {
                // The scan bar: a gold band on the row being "analysed", with a bright edge sweeping across it.
                var band = new SKRect(r.Left + 20, y - 62, r.Right - 20, y + 30);
                p.Shader = null;
                p.Color = Gold.WithAlpha(26);
                c.DrawRoundRect(band, 18, 18, p);
                float ex = band.Left + band.Width * done;
                p.Shader = SKShader.CreateLinearGradient(new SKPoint(ex - 260, 0), new SKPoint(ex, 0),
                    [Gold.WithAlpha(0), Gold.WithAlpha(90)], SKShaderTileMode.Clamp);
                c.DrawRect(new SKRect(Math.Max(band.Left, ex - 260), band.Top, ex, band.Bottom), p);
                p.Shader.Dispose();
                p.Shader = null;
                p.Color = Gold;
                c.DrawRect(new SKRect(ex - 3, band.Top, ex + 3, band.Bottom), p);
            }

            Status(c, r.Left + 70, y - 16, done, phase);
            var (label, value, quip, color) = rows[i];
            Label(c, label, r.Left + 116, y, 48, done > 0 ? Text : Dim);
            if (done <= 0) continue;
            Label(c, value, r.Left + 640, y, 60, done >= 1 ? color : Dim, SKTextAlign.Right, bold: true);
            if (done >= 1) Label(c, quip, r.Left + 676, y, 44, QuipColor);
            else Label(c, Dots(phase), r.Left + 676, y, 44, Dim);
        }
    }

    /// <summary>Row status: a dim ring while waiting, a spinning arc while scanning, a gold tick when done.</summary>
    private static void Status(SKCanvas c, float x, float y, float done, float phase)
    {
        using var p = new SKPaint { IsAntialias = true, IsStroke = true, StrokeWidth = 6, StrokeCap = SKStrokeCap.Round };
        var rect = new SKRect(x - 22, y - 22, x + 22, y + 22);
        if (done <= 0) { p.Color = Track; c.DrawOval(rect, p); return; }
        if (done < 1)
        {
            p.Color = Track; c.DrawOval(rect, p);
            p.Color = Gold; c.DrawArc(rect, phase * 540, 110, false, p);
            return;
        }
        p.Style = SKPaintStyle.Fill; p.Color = Gold.WithAlpha(40); c.DrawOval(rect, p);
        p.Style = SKPaintStyle.Stroke; p.Color = Gold; p.StrokeJoin = SKStrokeJoin.Round;
        using var pb = new SKPathBuilder();
        pb.MoveTo(x - 11, y + 1); pb.LineTo(x - 3, y + 9); pb.LineTo(x + 12, y - 9);
        using var tick = pb.Detach();
        c.DrawPath(tick, p);
    }

    private static string Dots(float t) => new('.', 1 + (int)(t * 3) % 3);

    // ---------------------------------------------------------------- right card: scanning

    private static void Scanning(SKCanvas c, SKRect r, float phase, float t)
    {
        Card(c, r, "VERDICT");
        float cx = r.MidX;
        using (var f = new SKFont(BoldFace, 104))
            Label(c, "ANALYSING" + Dots(t), cx - f.MeasureText("ANALYSING...") / 2, 520, 104, Text, bold: true);

        float frac = Math.Clamp(phase / ScanSecs, 0, 1);
        var bar = new SKRect(r.Left + 70, 580, r.Right - 70, 616);
        Bar(c, bar, frac, Gold);
        Label(c, $"{frac * 100:0}%", bar.Right, 690, 56, Gold, SKTextAlign.Right, bold: true);

        int q = Math.Min(ScanQuips.Length - 1, (int)(frac * ScanQuips.Length));
        Label(c, ScanQuips[q], r.Left + 70, 690, 44, Dim);
        Label(c, "PLEASE DO NOT ASK AGAIN DURING ANALYSIS", cx, 820, 44, Lerp(Track, Dim, 0.5f), SKTextAlign.Center);
    }

    // ---------------------------------------------------------------- right card: verdict

    private static Kind Choose(Snapshot s, GameFrames? game, int cycle)
    {
        if (game != null) return Kind.Game;
        if (float.IsNaN(s.GpuLoad)) return Kind.NoData;
        if (s.GpuLoad >= 90) return Kind.Busy;
        if (s.GpuTemp >= 83) return Kind.Hot;
        // Otherwise the answer escalates, one notch per cycle.
        return (cycle % 4) switch { 0 => Kind.Yes, 1 => Kind.Streaming, 2 => Kind.Copies, _ => Kind.Effortless };
    }

    private static Line[] Lines(Snapshot s, GameFrames? game, Kind kind)
    {
        float load = s.GpuLoad, pl = s.GpuPowerLimitPct, freeMb = s.VramTotalMb - s.VramUsedMb;
        switch (kind)
        {
            case Kind.Game:
                string name = string.IsNullOrWhiteSpace(game?.Name) ? "SOMETHING" : game!.Name.ToUpperInvariant();
                string fps = game == null || float.IsNaN(game.Fps) ? "AN UNDISCLOSED" : $"{game.Fps:0}";
                return [new("IT'S RUNNING", 84, Text), new(name, 150, Gold), new($"AT {fps} FPS.", 84, Text), new("SO… YES.", 130, Gold)];
            case Kind.Busy:
                return [new("IT'S BUSY", 130, Text), new("RUNNING SOMETHING", 110, Gold), new("ELSE", 110, Gold),
                        new($"({load:0}% LOAD.) ASK AGAIN LATER.", 52, Dim)];
            case Kind.Hot:
                return [new("YES.", 250, Gold), new($"BUT IT'S SWEATING ({s.GpuTemp:0} °C)", 60, Text)];
            case Kind.NoData:
                return [new("NO IDEA.", 200, Gold), new("THE GPU ISN'T ANSWERING.", 60, Text), new("PROBABLY BUSY RUNNING CRYSIS.", 52, Dim)];
            case Kind.Streaming:
                return [new("YES,", 150, Gold), new("AT 4K,", 120, Text), new("WHILE STREAMING.", 120, Text),
                        new(float.IsNaN(pl) ? "AND STILL HAS POWER TO SPARE" : $"WITH {Math.Max(0, 100 - pl):0}% POWER HEADROOM TO SPARE", 52, Dim)];
            case Kind.Copies:
                if (float.IsNaN(freeMb)) goto default;
                return [new("YES.", 130, Text), new($"{freeMb / CrysisVramMb:0} COPIES", 150, Gold), new("AT ONCE.", 120, Text),
                        new("(CRYSIS ASKED FOR 256 MB OF VRAM)", 52, Dim)];
            case Kind.Effortless:
                return load < 15
                    ? [new("YES,", 150, Gold), new("IN ITS SLEEP.", 150, Text), new($"IT'S AT {load:0}% LOAD. IT'S NOT EVEN AWAKE.", 52, Dim)]
                    : [new("YES. ON MAX.", 140, Text), new("WITHOUT TRYING.", 140, Gold), new($"{s.GpuTemp:0} °C AND NOT BREAKING A SWEAT", 52, Dim)];
            default:
                return [new("YES.", 300, Gold), new("OBVIOUSLY. NEXT QUESTION.", 60, Dim)];
        }
    }

    private static void Verdict(SKCanvas c, SKRect r, Line[] lines, float age, float t)
    {
        Card(c, r, "VERDICT");
        // Slow drifting scanlines keep the panel moving (OLED) and give it a broadcast feel.
        using (var scan = new SKPaint { Color = Gold.WithAlpha(12) })
        {
            c.Save();
            c.ClipRoundRect(new SKRoundRect(r, 28, 28));
            float off = (t * 30) % 24;
            for (float sy = r.Top + off; sy < r.Bottom; sy += 24) c.DrawRect(r.Left, sy, r.Width, 6, scan);
            c.Restore();
        }

        // Fit every line to the card, then centre the block in the space under the title.
        float maxW = r.Width - 120;
        var fonts = new SKFont[lines.Length];
        float total = 0;
        for (int i = 0; i < lines.Length; i++)
        {
            float size = lines[i].Size;
            fonts[i] = new SKFont(lines[i].Size >= 80 ? BoldFace : SemiFace, size);
            float w = fonts[i].MeasureText(lines[i].Text);
            if (w > maxW) fonts[i].Size = Math.Max(44, size * maxW / w);
            total += fonts[i].Size * 0.92f + (i > 0 ? 18 : 0);
        }
        float areaTop = r.Top + 150, areaBot = r.Bottom - 40;
        float fit = Math.Min(1, (areaBot - areaTop - 80) / total);
        if (fit < 1) { total = 0; for (int i = 0; i < lines.Length; i++) { fonts[i].Size = Math.Max(44, fonts[i].Size * fit); total += fonts[i].Size * 0.92f + (i > 0 ? 18 : 0); } }
        float y0 = areaTop + (areaBot - areaTop - total) / 2;

        // The stamp lands: it slams in from 1.5x with a flash, then settles with a tiny wobble.
        float slam = Math.Clamp(age / 0.22f, 0, 1);
        float scale = 1 + 0.5f * (1 - slam) * (1 - slam);
        float shake = age < 0.6f && slam >= 1 ? MathF.Sin(age * 70) * 8 * (0.6f - age) : 0;
        byte alpha = (byte)(255 * Math.Clamp(age / 0.12f, 0, 1));
        var mid = new SKPoint(r.MidX, areaTop + (areaBot - areaTop) / 2);
        c.Save();
        c.Translate(mid.X + shake, mid.Y);
        c.RotateDegrees(-2.5f);
        c.Scale(scale);
        c.Translate(-mid.X, -mid.Y);

        if (slam >= 1 && age < 0.7f)
        {
            using var flash = new SKPaint
            {
                IsAntialias = true,
                Shader = SKShader.CreateRadialGradient(mid, r.Width * 0.6f,
                    [Gold.WithAlpha((byte)(90 * (1 - age / 0.7f))), SKColors.Transparent], SKShaderTileMode.Clamp),
            };
            c.DrawCircle(mid, r.Width * 0.6f, flash);
        }

        // The stamp border, pulsing gently.
        float pulse = 0.5f + 0.5f * MathF.Sin(t * 2.2f);
        var frame = new SKRect(r.Left + 36, y0 - 34, r.Right - 36, y0 + total + 34);
        using (var border = new SKPaint
               {
                   IsAntialias = true, IsStroke = true, StrokeWidth = 8,
                   Color = Lerp(GoldDim, Gold, 0.4f + 0.4f * pulse).WithAlpha(alpha),
               })
            c.DrawRoundRect(frame, 22, 22, border);

        using var p = new SKPaint { IsAntialias = true };
        float y = y0;
        for (int i = 0; i < lines.Length; i++)
        {
            if (i > 0) y += 18;
            y += fonts[i].Size * 0.92f;
            float baseline = y - fonts[i].Size * 0.12f;
            if (lines[i].Color == Gold && fonts[i].Size >= 100)
            {
                p.Color = Gold.WithAlpha((byte)(alpha * (0.25f + 0.2f * pulse)));
                p.MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 18);
                c.DrawText(lines[i].Text, r.MidX, baseline, SKTextAlign.Center, fonts[i], p);
                p.MaskFilter?.Dispose();
                p.MaskFilter = null;
            }
            p.Color = lines[i].Color.WithAlpha(alpha);
            c.DrawText(lines[i].Text, r.MidX, baseline, SKTextAlign.Center, fonts[i], p);
            fonts[i].Dispose();
        }
        c.Restore();
    }

    // ---------------------------------------------------------------- footnote

    private void Footnote(SKCanvas c, Snapshot s, float t)
    {
        float rpm = s.GpuFans.Length == 0 ? float.NaN : s.GpuFans.Max();
        bool stopped = !float.IsNaN(rpm) && rpm < 1;
        // Real fan speed, slowed down a lot so it reads as spinning rather than a blur.
        float spin = float.IsNaN(rpm) ? 40 : rpm * 0.12f;
        _fanAngle = (_fanAngle + spin * _clock.Dt) % 360;

        var centre = new SKPoint(118, 990);
        const float rad = 62;
        using (var p = new SKPaint { IsAntialias = true, IsStroke = true, StrokeWidth = 5, Color = GoldDim })
            c.DrawCircle(centre, rad + 8, p);
        c.Save();
        c.Translate(centre);
        c.RotateDegrees(_fanAngle);
        c.Scale(rad);
        using (var p = new SKPaint { IsAntialias = true, Color = stopped ? Dim.WithAlpha(150) : Gold.WithAlpha(200) })
            c.DrawPath(FanPath, p);
        c.Restore();
        using (var hub = new SKPaint { IsAntialias = true, Color = Bg })
            c.DrawCircle(centre, 16, hub);

        Label(c, "* BUT CAN IT RUN DOOM?", 214, 972, 56, Gold, bold: true);
        string fan = float.IsNaN(rpm) ? "" : stopped ? "  (FANS PARKED AT 0 RPM. IT ISN'T EVEN TRYING.)" : $"  (CURRENTLY AT {rpm:0} RPM)";
        Label(c, "IT COULD RUN DOOM ON ITS FAN CONTROLLER" + fan, 214, 1040, 46, Dim);
    }

    // ---------------------------------------------------------------- shapes

    private static SKPath BuildFan(int n)
    {
        using var pb = new SKPathBuilder();
        for (int b = 0; b < n; b++)
        {
            float a0 = b * MathF.Tau / n;
            const int steps = 8;
            for (int k = 0; k <= steps; k++)
            {
                float u = k / (float)steps, rr = 0.26f + 0.72f * u, a = a0 + 0.7f * u;
                var pt = new SKPoint(rr * MathF.Cos(a), rr * MathF.Sin(a));
                if (k == 0) pb.MoveTo(pt); else pb.LineTo(pt);
            }
            for (int k = steps; k >= 0; k--)
            {
                float u = k / (float)steps, rr = 0.26f + 0.72f * u, a = a0 + 0.7f * u + 0.32f + 0.18f * u;
                pb.LineTo(rr * MathF.Cos(a), rr * MathF.Sin(a));
            }
            pb.Close();
        }
        return pb.Detach();
    }

    private static SKTypeface Face(string file)
    {
        using var stream = typeof(Gfx).Assembly.GetManifestResourceStream("Fonts." + file)
                           ?? throw new InvalidOperationException($"font resource {file} missing");
        return SKTypeface.FromStream(stream) ?? SKTypeface.Default;
    }
}
