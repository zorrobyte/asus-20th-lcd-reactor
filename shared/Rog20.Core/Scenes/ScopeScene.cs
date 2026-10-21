using System.Diagnostics;
using SkiaSharp;
using static Rog20Monitor.Gfx;

namespace Rog20Monitor;

/// <summary>
/// A lab oscilloscope: four phosphor traces (CPU load, GPU load, GPU temperature, GPU power) on a graticule,
/// redrawn by a beam that sweeps once a minute (so the beam is also the second hand). Channel readouts and a
/// measurement strip sit beside the screen; the AIO adds an XY plot of CPU against GPU load.
/// </summary>
public sealed class ScopeScene : IScene
{
    private const int W = Panels.W, H = Panels.H;

    // One sweep is one wall-clock minute, sampled 4 times a second.
    private const int Rate = 4, SweepSeconds = 60, N = Rate * SweepSeconds;
    private const int Blank = 8;                  // samples blanked ahead of the beam (2 s)
    private const int Cols = 12, Rows = 10;       // graticule divisions: 5 s and 10 % per division

    private sealed record Channel(string Tag, string Name, string Short, string Unit, float Lo, float Hi, string PerDiv,
        SKColor Color, Func<Snapshot, float> Read, Func<DashboardState, Series> History);

    private static readonly SKColor Coral = new(0xFF, 0x6A, 0x4D);
    private static readonly SKColor Pale = new(0xEC, 0xE4, 0xD2);

    private static readonly Channel[] Ch =
    [
        new("CH1", "CPU LOAD", "CPU", "%", 0, 100, "10 %/div", Gold, s => s.CpuLoad, st => st.CpuLoad),
        new("CH2", "GPU LOAD", "GPU", "%", 0, 100, "10 %/div", Cool, s => s.GpuLoad, st => st.GpuLoad),
        new("CH3", "GPU TEMP", "TEMP", "°C", 20, 100, "8 °C/div", Coral, s => s.GpuTemp, st => st.GpuTemp),
        new("CH4", "GPU POWER", "PWR", "W", 0, 600, "60 W/div", Pale, s => s.GpuPower, st => st.GpuPower),
    ];

    /// <summary>Sample memory of one target (the GPU panel and the AIO draw on different threads).</summary>
    private sealed class Probe
    {
        public readonly float[][] Raw = [new float[N], new float[N], new float[N], new float[N]];
        public readonly float[] Prev = new float[4];
        public long Last = -1;
        public readonly AnimClock Clock = new();
    }

    private readonly Probe _gpu = new(), _aio = new();

    public string Id => "scope";
    public string Name => "Scope";
    public string Description => "A four-channel oscilloscope: glowing traces of CPU load, GPU load, GPU temperature and power swept across a graticule once a minute, with live channel readouts and measurements.";
    public SceneTargets Targets => SceneTargets.Both;
    public int Order => 46;

    // ---------------------------------------------------------------- 5090 panel
    public void DrawGpu(SKCanvas c, DashboardState st)
    {
        var now = SceneClock.Now;
        var p = _gpu;
        Sample(p, st, now);
        p.Clock.Tick();
        Background(c, W, H);
        Header(c, now, p.Clock.Time, 0);

        var screen = new SKRect(48, 136, 1600, 868);
        Graticule(c, p, screen, Inset(screen, 36, 34), now);
        Measurements(c, p, new SKRect(48, 896, 1600, 1048));

        float top = 136, gap = 22, h = (1048 - top - gap * 3) / 4;
        for (int i = 0; i < 4; i++)
            ChannelCompact(c, st, i, new SKRect(1628, top + i * (h + gap), 2192, top + i * (h + gap) + h));
    }

    // ---------------------------------------------------------------- AIO pair
    public void DrawAio(SKCanvas c, DashboardState st)
    {
        var now = SceneClock.Now;
        var p = _aio;
        Sample(p, st, now);
        p.Clock.Tick();
        Background(c, W, H * 2);

        // Top screen: the scope itself.
        Header(c, now, p.Clock.Time, 0);
        var screen = new SKRect(48, 136, 2192, 1040);
        Graticule(c, p, screen, Inset(screen, 40, 38), now);

        // Bottom screen: channel readouts and the XY display.
        const float y0 = H + 40, y1 = 2 * H - 40, gap = 32;
        float cw = (1400 - 48 - gap) / 2f, chh = (y1 - y0 - gap) / 2f;
        for (int i = 0; i < 4; i++)
        {
            float x = 48 + (i % 2) * (cw + gap), y = y0 + (i / 2) * (chh + gap);
            ChannelLarge(c, st, p, i, new SKRect(x, y, x + cw, y + chh));
        }
        Xy(c, p, now, new SKRect(1432, y0, 2192, y1));
    }

    // ---------------------------------------------------------------- sampling
    /// <summary>
    /// Writes the current readings into the sample ring (one slot per 250 ms of wall-clock time, interpolating
    /// over slots skipped between frames). After a long pause or on first use the ring is seeded from the
    /// 1-per-second history, so the screen shows the last minute straight away.
    /// </summary>
    private static void Sample(Probe p, DashboardState st, DateTime now)
    {
        long cur = now.Ticks / (TimeSpan.TicksPerSecond / Rate);
        var s = st.Now;
        if (p.Last < 0 || cur < p.Last || cur - p.Last >= N)
        {
            for (int k = 0; k < 4; k++)
            {
                var raw = p.Raw[k];
                Array.Fill(raw, float.NaN);
                var hist = Ch[k].History(st).ToArray();
                for (int back = 1; back < N; back++)
                {
                    float pos = hist.Length - 1 - back / (float)Rate;
                    if (pos < 0) break;
                    int i0 = (int)pos;
                    float a = hist[i0], b = hist[Math.Min(i0 + 1, hist.Length - 1)];
                    float v = float.IsNaN(a) ? b : float.IsNaN(b) ? a : a + (b - a) * (pos - i0);
                    raw[Slot(cur - back)] = v;
                }
                p.Prev[k] = Ch[k].Read(s);
            }
            p.Last = cur - 1;
            if (Environment.GetEnvironmentVariable("ROG20_DEMO") is { Length: > 0 }) SeedDemo(p, cur);
        }
        for (int k = 0; k < 4; k++)
        {
            float v = Ch[k].Read(s), prev = p.Prev[k];
            var raw = p.Raw[k];
            for (long t = p.Last + 1; t < cur; t++)
            {
                float f = (t - p.Last) / (float)(cur - p.Last);
                raw[Slot(t)] = float.IsNaN(prev) ? v : float.IsNaN(v) ? prev : prev + (v - prev) * f;
            }
            raw[Slot(cur)] = v;
            p.Prev[k] = v;
        }
        p.Last = cur;
    }

    /// <summary>
    /// Demo mode only: fills the slots the short demo history leaves empty with the demo sensor's own curve,
    /// run backwards from the demo clock (which starts with the process), so previews show a full sweep.
    /// </summary>
    private static void SeedDemo(Probe p, long cur)
    {
        double tNow = (DateTime.Now - Process.GetCurrentProcess().StartTime).TotalSeconds;
        for (int back = 1; back < N; back++)
        {
            int slot = Slot(cur - back);
            var s = DemoData.Snapshot(tNow - back / (double)Rate);
            for (int k = 0; k < 4; k++)
                if (float.IsNaN(p.Raw[k][slot])) p.Raw[k][slot] = Ch[k].Read(s);
        }
    }

    private static int Slot(long t) => (int)(((t % N) + N) % N);

    /// <summary>Fraction of the sweep the beam has covered: the seconds of the current minute.</summary>
    private static float Phase(DateTime now) => (now.Second + now.Millisecond / 1000f) / SweepSeconds;

    private static (float Mean, float Max, float Min) Stats(Probe p, int k)
    {
        float sum = 0, max = float.MinValue, min = float.MaxValue;
        int n = 0;
        foreach (var v in p.Raw[k])
        {
            if (float.IsNaN(v)) continue;
            sum += v; n++;
            if (v > max) max = v;
            if (v < min) min = v;
        }
        return n == 0 ? (float.NaN, float.NaN, float.NaN) : (sum / n, max, min);
    }

    private static int Valid(Probe p)
    {
        int n = 0;
        foreach (var v in p.Raw[1]) if (!float.IsNaN(v)) n++;
        foreach (var v in p.Raw[0]) if (!float.IsNaN(v)) n++;
        return n / 2;
    }

    // ---------------------------------------------------------------- header
    private static void Header(SKCanvas c, DateTime now, float time, float y)
    {
        float w = Label(c, "SIGNAL ANALYSER", 60, y + 96, 66, Gold, bold: true);
        Label(c, "4 CH  ·  5 s/div  ·  60 s SWEEP", 60 + w + 40, y + 96, 46, Dim);

        // RUN indicator: a slowly breathing dot.
        float clockW = Label(c, now.ToString("HH:mm:ss"), W - 60, y + 96, 66, Text, SKTextAlign.Right, bold: true);
        float rx = W - 60 - clockW - 60;
        float runW = Label(c, "RUN", rx, y + 96, 52, Gold, SKTextAlign.Right, bold: true);
        float pulse = 0.55f + 0.45f * MathF.Sin(time * 3.2f);
        using var dot = new SKPaint { Color = Gold.WithAlpha((byte)(90 + 165 * pulse)), IsAntialias = true };
        using var halo = new SKPaint { Color = Gold.WithAlpha((byte)(40 * pulse)), IsAntialias = true };
        var dc = new SKPoint(rx - runW - 30, y + 78);
        c.DrawCircle(dc, 26, halo);
        c.DrawCircle(dc, 13, dot);
    }

    // ---------------------------------------------------------------- scope screen
    private static SKRect Inset(SKRect r, float dx, float dy) => new(r.Left + dx, r.Top + dy, r.Right - dx, r.Bottom - dy);

    private static void Graticule(SKCanvas c, Probe p, SKRect frame, SKRect r, DateTime now)
    {
        // Glass: a near-black screen with a faint gold vignette at the centre.
        using (var glass = new SKPaint { Color = new SKColor(0x08, 0x08, 0x0C), IsAntialias = true })
            c.DrawRoundRect(frame, 28, 28, glass);
        using (var glow = new SKPaint
               {
                   Shader = SKShader.CreateRadialGradient(new SKPoint(r.MidX, r.MidY), r.Width * 0.55f,
                       [Gold.WithAlpha(16), SKColors.Transparent], SKShaderTileMode.Clamp),
               })
            c.DrawRect(r, glow);
        using (var edge = new SKPaint { Color = CardEdge, IsStroke = true, StrokeWidth = 4, IsAntialias = true })
            c.DrawRoundRect(frame, 28, 28, edge);

        float dx = r.Width / Cols, dy = r.Height / Rows;
        using var grid = new SKPaint { Color = new SKColor(0x2A, 0x27, 0x2C), StrokeWidth = 4, IsAntialias = true };
        for (int i = 1; i < Cols; i++) c.DrawLine(r.Left + i * dx, r.Top, r.Left + i * dx, r.Bottom, grid);
        for (int j = 1; j < Rows; j++) c.DrawLine(r.Left, r.Top + j * dy, r.Right, r.Top + j * dy, grid);

        // Centre axes with minor ticks, like a real graticule.
        using var axis = new SKPaint { Color = GoldDim.WithAlpha(150), StrokeWidth = 4, IsAntialias = true };
        float cx = r.MidX, cy = r.MidY;
        c.DrawLine(r.Left, cy, r.Right, cy, axis);
        c.DrawLine(cx, r.Top, cx, r.Bottom, axis);
        for (int i = 0; i <= Cols * 5; i++)
        {
            float x = r.Left + i * dx / 5, t = i % 5 == 0 ? 18 : 10;
            c.DrawLine(x, cy - t, x, cy + t, axis);
        }
        for (int j = 0; j <= Rows * 5; j++)
        {
            float y = r.Top + j * dy / 5, t = j % 5 == 0 ? 18 : 10;
            c.DrawLine(cx - t, y, cx + t, y, axis);
        }
        using (var border = new SKPaint { Color = GoldDim, IsStroke = true, StrokeWidth = 4, IsAntialias = true })
            c.DrawRect(r, border);

        // Trigger marker at the start of the sweep, time stamps along the top edge (inside, above the traces).
        float phase = Phase(now);
        using (var trig = new SKPaint { Color = Gold, IsAntialias = true })
        {
            using var tri = new SKPathBuilder();
            tri.MoveTo(r.Left - 14, r.Top - 24);
            tri.LineTo(r.Left + 14, r.Top - 24);
            tri.LineTo(r.Left, r.Top - 4);
            tri.Close();
            using var path = tri.Detach();
            c.DrawPath(path, trig);
        }

        float bx = r.Left + phase * r.Width;
        Beam(c, r, bx);

        c.Save();
        c.ClipRect(Inset(r, -30, -30));
        int curSlot = Slot(p.Last);
        for (int k = 3; k >= 0; k--) Trace(c, p, k, r, curSlot, bx, phase);
        for (int k = 3; k >= 0; k--) Head(c, p, k, r, bx);
        c.Restore();

        if (Valid(p) < N / 3)
        {
            // Centred in the widest stretch of the screen that has no samples yet, between grid rows.
            var (start, len) = EmptyRun(p.Raw[1]);
            float mid = r.Left + r.Width * (((start + len / 2f) % N) / N);
            float x = Math.Clamp(mid, r.Left + 200, r.Right - 200);
            Label(c, "ACQUIRING", x, r.MidY - r.Height / Rows * 0.5f + 20, 56, GoldDim, SKTextAlign.Center, bold: true);
        }
    }

    /// <summary>The longest run of empty slots, counted around the ring, as (first slot, length).</summary>
    private static (int Start, int Len) EmptyRun(float[] raw)
    {
        int bestStart = 0, bestLen = 0;
        int first = Array.FindIndex(raw, v => !float.IsNaN(v));
        if (first < 0) return (0, N);
        int runStart = -1;
        for (int j = 1; j <= N; j++)
        {
            int i = (first + j) % N;
            if (float.IsNaN(raw[i]))
            {
                if (runStart < 0) runStart = first + j;
            }
            else if (runStart >= 0)
            {
                int len = first + j - runStart;
                if (len > bestLen) (bestStart, bestLen) = (runStart % N, len);
                runStart = -1;
            }
        }
        return (bestStart, bestLen);
    }

    private static float Y(SKRect r, Channel ch, float v) =>
        r.Bottom - Math.Clamp((v - ch.Lo) / (ch.Hi - ch.Lo), -0.02f, 1.02f) * r.Height;

    /// <summary>The sweeping beam: a bright line with a soft wake behind it.</summary>
    private static void Beam(SKCanvas c, SKRect r, float bx)
    {
        float wake = r.Width * 0.09f;
        using var tail = new SKPaint
        {
            Shader = SKShader.CreateLinearGradient(new SKPoint(bx - wake, 0), new SKPoint(bx, 0),
                [SKColors.Transparent, Gold.WithAlpha(34)], SKShaderTileMode.Clamp),
        };
        c.DrawRect(new SKRect(Math.Max(r.Left, bx - wake), r.Top, bx, r.Bottom), tail);
        using var line = new SKPaint { Color = Gold.WithAlpha(110), StrokeWidth = 4, IsAntialias = true };
        c.DrawLine(bx, r.Top, bx, r.Bottom, line);
    }

    /// <summary>
    /// One channel's trace. The brightness fades with the age of each sample (phosphor persistence): newest at
    /// the beam, oldest just ahead of it, where the previous sweep is about to be overwritten.
    /// </summary>
    private static void Trace(SKCanvas c, Probe p, int k, SKRect r, int curSlot, float bx, float phase)
    {
        var ch = Ch[k];
        var raw = p.Raw[k];
        float sx = r.Width / N;
        using var b = new SKPathBuilder();
        bool pen = false;

        // Current sweep: slot 0 .. the beam.
        for (int i = 0; i <= curSlot; i++)
        {
            float v = raw[i];
            if (float.IsNaN(v)) { pen = false; continue; }
            var pt = new SKPoint(r.Left + i * sx, Y(r, ch, v));
            if (pen) b.LineTo(pt); else b.MoveTo(pt);
            pen = true;
        }
        if (pen && !float.IsNaN(raw[curSlot])) b.LineTo(bx, Y(r, ch, raw[curSlot]));

        // Previous sweep, after the blanking gap, running into this sweep's first sample at the right edge.
        pen = false;
        for (int i = curSlot + Blank; i < N; i++)
        {
            float v = raw[i];
            if (float.IsNaN(v)) { pen = false; continue; }
            var pt = new SKPoint(r.Left + i * sx, Y(r, ch, v));
            if (pen) b.LineTo(pt); else b.MoveTo(pt);
            pen = true;
        }
        if (pen && curSlot + Blank < N && !float.IsNaN(raw[0])) b.LineTo(r.Right, Y(r, ch, raw[0]));
        using var path = b.Detach();

        // Age-based fade along x: left edge is `phase` minutes old, the beam is new, just past it is a minute old.
        static byte A(float age) => (byte)(255 * (0.28f + 0.72f * MathF.Pow(1 - age, 1.6f)));
        float pb = Math.Clamp(phase, 0.0005f, 0.9995f);
        float[] pos = [0, pb * 0.5f, pb, pb, pb + (1 - pb) * 0.5f, 1];
        float[] ages = [phase, phase * 0.5f, 0, 1, 1 - (1 - phase) * 0.5f, phase];
        var core = Lerp(ch.Color, SKColors.White, 0.25f);
        var colsCore = new SKColor[6];
        var colsGlow = new SKColor[6];
        for (int i = 0; i < 6; i++)
        {
            byte a = A(ages[i]);
            colsCore[i] = core.WithAlpha(a);
            colsGlow[i] = ch.Color.WithAlpha(a);
        }
        var p0 = new SKPoint(r.Left, 0);
        var p1 = new SKPoint(r.Right, 0);
        using var glowShader = SKShader.CreateLinearGradient(p0, p1, colsGlow, pos, SKShaderTileMode.Clamp);
        using var coreShader = SKShader.CreateLinearGradient(p0, p1, colsCore, pos, SKShaderTileMode.Clamp);
        using var paint = new SKPaint
        {
            IsStroke = true, IsAntialias = true, StrokeJoin = SKStrokeJoin.Round, StrokeCap = SKStrokeCap.Round,
            Shader = glowShader,
        };
        paint.Color = SKColors.White.WithAlpha(26); paint.StrokeWidth = 30; c.DrawPath(path, paint);
        paint.Color = SKColors.White.WithAlpha(60); paint.StrokeWidth = 16; c.DrawPath(path, paint);
        paint.Shader = coreShader;
        paint.Color = SKColors.White; paint.StrokeWidth = 7; c.DrawPath(path, paint);
    }

    /// <summary>The bright spot where the beam is writing.</summary>
    private static void Head(SKCanvas c, Probe p, int k, SKRect r, float bx)
    {
        float v = p.Raw[k][Slot(p.Last)];
        if (float.IsNaN(v)) return;
        var ch = Ch[k];
        var at = new SKPoint(bx, Y(r, ch, v));
        using var halo = new SKPaint
        {
            IsAntialias = true,
            Shader = SKShader.CreateRadialGradient(at, 46, [ch.Color.WithAlpha(150), ch.Color.WithAlpha(0)], SKShaderTileMode.Clamp),
        };
        c.DrawCircle(at, 46, halo);
        using var dot = new SKPaint { Color = Lerp(ch.Color, SKColors.White, 0.6f), IsAntialias = true };
        c.DrawCircle(at, 11, dot);
    }

    // ---------------------------------------------------------------- readouts
    private static string Fmt(float v) => F0(v);

    private static void Tag(SKCanvas c, Channel ch, float x, float baseline, float size)
    {
        // A colored "CH1" chip, like the channel buttons on a scope.
        float w = size * 1.9f, h = size * 1.05f;
        var box = new SKRect(x, baseline - size * 0.86f, x + w, baseline - size * 0.86f + h);
        using var fill = new SKPaint { Color = ch.Color, IsAntialias = true };
        c.DrawRoundRect(box, 10, 10, fill);
        Label(c, ch.Tag, box.MidX, baseline, size * 0.82f, Bg, SKTextAlign.Center, bold: true);
    }

    /// <summary>GPU panel: one channel per row beside the screen.</summary>
    private static void ChannelCompact(SKCanvas c, DashboardState st, int k, SKRect r)
    {
        var ch = Ch[k];
        float v = ch.Read(st.Now);
        Card(c, r);
        Tag(c, ch, r.Left + 30, r.Top + 76, 54);
        Label(c, ch.Short, r.Left + 30 + 54 * 1.9f + 22, r.Top + 76, 52, Text, bold: true);
        Label(c, ch.PerDiv, r.Right - 30, r.Top + 76, 44, Dim, SKTextAlign.Right);
        Value(c, Fmt(v), ch.Unit, r.Right - 30, r.Bottom - 26, 112, float.IsNaN(v) ? Dim : ch.Color, SKTextAlign.Right);
        Bar(c, new SKRect(r.Left + 30, r.Bottom - 62, r.Left + 210, r.Bottom - 40),
            st.Ease("scope" + k, (v - ch.Lo) / (ch.Hi - ch.Lo)), ch.Color);
    }

    /// <summary>AIO bottom screen: a large card per channel with its minute statistics.</summary>
    private static void ChannelLarge(SKCanvas c, DashboardState st, Probe p, int k, SKRect r)
    {
        var ch = Ch[k];
        float v = ch.Read(st.Now);
        Card(c, r);
        Tag(c, ch, r.Left + 40, r.Top + 92, 60);
        Label(c, ch.Name, r.Left + 40 + 60 * 1.9f + 26, r.Top + 92, 58, Text, bold: true);
        Value(c, Fmt(v), ch.Unit, r.Left + 40, r.Top + 280, 190, float.IsNaN(v) ? Dim : ch.Color);
        Label(c, ch.PerDiv, r.Right - 40, r.Top + 280, 46, Dim, SKTextAlign.Right);
        using var rule = new SKPaint { Color = CardEdge, StrokeWidth = 4 };
        c.DrawLine(r.Left + 40, r.Top + 324, r.Right - 40, r.Top + 324, rule);
        var (mean, max, min) = Stats(p, k);
        float colW = (r.Width - 80) / 3;
        Stat(c, r.Left + 40, r.Top + 382, "MIN", Fmt(min));
        Stat(c, r.Left + 40 + colW, r.Top + 382, "MEAN", Fmt(mean));
        Stat(c, r.Left + 40 + 2 * colW, r.Top + 382, "MAX", Fmt(max));
    }

    private static void Stat(SKCanvas c, float x, float y, string label, string value)
    {
        Label(c, label, x, y, 44, Dim);
        Label(c, value, x, y + 66, 64, Text, bold: true);
    }

    /// <summary>GPU panel: the scope's measurement strip, one statistic per channel over the sweep.</summary>
    private static void Measurements(SKCanvas c, Probe p, SKRect r)
    {
        Card(c, r);
        float cell = r.Width / 4;
        (int K, string What, Func<(float, float, float), float> Pick)[] m =
        [
            (0, "MEAN", t => t.Item1), (1, "MEAN", t => t.Item1), (2, "MAX", t => t.Item2), (3, "MAX", t => t.Item2),
        ];
        using var sep = new SKPaint { Color = CardEdge, StrokeWidth = 4 };
        for (int i = 0; i < 4; i++)
        {
            var ch = Ch[m[i].K];
            float x = r.Left + i * cell + 36, y = r.MidY + 26;
            if (i > 0) c.DrawLine(r.Left + i * cell, r.Top + 30, r.Left + i * cell, r.Bottom - 30, sep);
            using var swatch = new SKPaint { Color = ch.Color, IsAntialias = true };
            c.DrawRoundRect(new SKRect(x, r.MidY - 34, x + 10, r.MidY + 34), 4, 4, swatch);
            Label(c, ch.Short, x + 30, y - 30, 46, ch.Color, bold: true);
            Label(c, m[i].What, x + 30, y + 22, 44, Dim);
            Value(c, Fmt(m[i].Pick(Stats(p, m[i].K))), ch.Unit, r.Left + (i + 1) * cell - 30, y + 18, 84, Text, SKTextAlign.Right);
        }
    }

    // ---------------------------------------------------------------- XY mode
    /// <summary>CPU load on X against GPU load on Y over the last minute: where the dots gather says what limits the system.</summary>
    private static void Xy(SKCanvas c, Probe p, DateTime now, SKRect card)
    {
        Card(c, card, "XY MODE");
        float side = Math.Min(card.Width - 100, card.Height - 300);
        var r = new SKRect(card.MidX - side / 2, card.Top + 130, card.MidX + side / 2, card.Top + 130 + side);

        using (var glass = new SKPaint { Color = new SKColor(0x08, 0x08, 0x0C) }) c.DrawRect(r, glass);
        using var grid = new SKPaint { Color = new SKColor(0x2A, 0x27, 0x2C), StrokeWidth = 4, IsAntialias = true };
        for (int i = 1; i < 4; i++)
        {
            c.DrawLine(r.Left + i * side / 4, r.Top, r.Left + i * side / 4, r.Bottom, grid);
            c.DrawLine(r.Left, r.Top + i * side / 4, r.Right, r.Top + i * side / 4, grid);
        }
        using (var diag = new SKPaint { Color = GoldDim.WithAlpha(120), StrokeWidth = 4, IsAntialias = true, PathEffect = SKPathEffect.CreateDash([14, 16], 0) })
            c.DrawLine(r.Left, r.Bottom, r.Right, r.Top, diag);
        using (var border = new SKPaint { Color = GoldDim, IsStroke = true, StrokeWidth = 4 }) c.DrawRect(r, border);

        Label(c, "GPU BOUND", r.Left + 24, r.Top + 64, 44, Cool.WithAlpha(110), bold: true);
        Label(c, "CPU BOUND", r.Right - 24, r.Bottom - 30, 44, Gold.WithAlpha(110), SKTextAlign.Right, bold: true);

        // Persistence: older points fade; the newest is a bright spot.
        var x = p.Raw[0];
        var y = p.Raw[1];
        int cur = Slot(p.Last);
        using var dot = new SKPaint { IsAntialias = true };
        SKPoint At(int i) => new(r.Left + Math.Clamp(x[i] / 100f, 0, 1) * side, r.Bottom - Math.Clamp(y[i] / 100f, 0, 1) * side);
        for (int back = N - 1; back >= 1; back--)
        {
            int i = Slot(cur - back);
            if (float.IsNaN(x[i]) || float.IsNaN(y[i])) continue;
            float age = back / (float)N;
            dot.Color = Lerp(Gold, Cool, 1 - age).WithAlpha((byte)(30 + 150 * (1 - age) * (1 - age)));
            c.DrawCircle(At(i), 9, dot);
        }
        if (!float.IsNaN(x[cur]) && !float.IsNaN(y[cur]))
        {
            var at = At(cur);
            using var halo = new SKPaint
            {
                IsAntialias = true,
                Shader = SKShader.CreateRadialGradient(at, 56, [Cool.WithAlpha(170), Cool.WithAlpha(0)], SKShaderTileMode.Clamp),
            };
            c.DrawCircle(at, 56, halo);
            dot.Color = Lerp(Cool, SKColors.White, 0.6f);
            c.DrawCircle(at, 15, dot);
        }

        float ly = r.Bottom + 80;
        Label(c, "X", r.Left, ly, 48, Dim, bold: true);
        Label(c, "CH1  CPU LOAD", r.Left + 50, ly, 48, Gold, bold: true);
        Label(c, "Y", r.Left, ly + 70, 48, Dim, bold: true);
        Label(c, "CH2  GPU LOAD", r.Left + 50, ly + 70, 48, Cool, bold: true);
    }
}
