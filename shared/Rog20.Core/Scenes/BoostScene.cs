using SkiaSharp;
using static Rog20Monitor.Gfx;

namespace Rog20Monitor;

/// <summary>
/// GPU Boost for overclockers: a live voltage / frequency plot where the current operating point glows and leaves a
/// fading two-minute trail (coloured by how close the board is to its power limit), so the card's V/F curve
/// emerges as it works; the upper envelope of the trail is traced as the curve seen so far. Beside it a modest,
/// clearly-labelled guess at what is holding the clocks back, power-limit and temperature gauges, and clock and
/// voltage history. The scene keeps its own history (GPU panel only).
/// </summary>
public sealed class BoostScene : IScene
{
    private const int W = Panels.W, H = Panels.H;

    /// <summary>Seconds between stored samples, and samples kept (two minutes).</summary>
    private const float Period = 0.25f;
    private const int Capacity = 480;

    /// <summary>Heuristic thresholds: board power as % of limit, core temperature (the 5090 tops out near 90 °C), load.</summary>
    private const float PowerPct = 95, ThermalC = 84, TempLimitC = 90, IdleLoad = 20;

    public string Id => "boost";
    public string Name => "Boost";
    public string Description => "GPU Boost for overclockers: a live voltage–frequency plot whose trail traces the card's V/F curve, power-limit and temperature gauges, a guess at what is holding the clocks back, and clock and voltage history.";
    public SceneTargets Targets => SceneTargets.Gpu;
    public int Order => 74;

    // ---------------------------------------------------------------- history

    private struct Sample
    {
        public float V, Mhz, Pct;
        public SKColor Color;
    }

    private readonly AnimClock _clock = new();
    private readonly Sample[] _hist = new Sample[Capacity];
    private int _head = -1, _count;
    private float _nextAt;

    // Eased plot ranges and operating point, so the axes glide instead of jumping.
    private bool _primed;
    private float _xLo, _xHi, _yLo, _yHi, _ptV, _ptF;

    // Limiter verdict with a little hysteresis, so it doesn't flicker on a boundary.
    private Verdict _verdict = Verdict.NoData, _candidate = Verdict.NoData;
    private float _candidateSince;

    // Scratch buffers reused every frame.
    private readonly float[] _sparkBuf = new float[Capacity];
    private readonly float[] _env = new float[MaxBins];
    private const int MaxBins = 256;

    private void Update(Snapshot s)
    {
        _clock.Tick();
        if (_head < 0)
        {
            Backfill();
            Push(s);
            _nextAt = _clock.Time + Period;
        }
        while (_clock.Time >= _nextAt)
        {
            Push(s);
            _nextAt += Period;
            if (_clock.Time - _nextAt > Period * 4) _nextAt = _clock.Time + Period; // resumed after a pause
        }
    }

    private void Push(Snapshot s)
    {
        _head = (_head + 1) % Capacity;
        _hist[_head] = new Sample { V = s.GpuVoltage, Mhz = s.GpuCoreClock, Pct = s.GpuPowerLimitPct, Color = PctColor(s.GpuPowerLimitPct) };
        _count = Math.Min(_count + 1, Capacity);
    }

    /// <summary>Sample <paramref name="age"/> (0 = newest).</summary>
    private ref Sample At(int age) => ref _hist[((_head - age) % Capacity + Capacity) % Capacity];

    /// <summary>Under ROG20_DEMO the synthetic sensors have a past, so the preview shows a populated plot.</summary>
    private void Backfill()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ROG20_DEMO"))) return;
        for (int k = Capacity - 1; k >= 1; k--) Push(DemoData.Snapshot(-k * Period));
    }

    private static bool Valid(in Sample p) => !float.IsNaN(p.V) && !float.IsNaN(p.Mhz) && p.V > 0.3f && p.Mhz > 0;

    // ---------------------------------------------------------------- colour

    /// <summary>Power-limit % to colour: dim gold when relaxed, gold under load, red as it reaches the limit.</summary>
    private static SKColor PctColor(float pct)
    {
        if (float.IsNaN(pct)) return GoldDim;
        if (pct < 70) return Lerp(GoldDim, Gold, Math.Clamp((pct - 20) / 50, 0, 1));
        return Lerp(Gold, Hot, Math.Clamp((pct - 80) / 20, 0, 1));
    }
    private static SKColor TempColor(float t) => Heat(t, 35, 65, 88);

    // ---------------------------------------------------------------- layout

    public void DrawGpu(SKCanvas c, DashboardState st)
    {
        var s = st.Now;
        Update(s);
        Background(c, W, H);
        Header(c, 100);

        var plotCard = new SKRect(48, 140, 1420, 800);
        Plot(c, s, plotCard);

        Limiter(c, s, new SKRect(1452, 140, 2192, 424));
        Gauges(c, st, s, new SKRect(1452, 448, 2192, 800));

        History(c, new SKRect(48, 832, 1104, 1048), "CORE CLOCK", s.GpuCoreClock, "MHz", F0, x => x.Mhz, 100, 300, Gold);
        History(c, new SKRect(1136, 832, 2192, 1048), "CORE VOLTAGE", s.GpuVoltage, "V", Volts, x => x.V, 0.01f, 0.05f, Cool);
    }

    private static void Header(SKCanvas c, float y)
    {
        float w = Label(c, "BOOST", 60, y, 68, Gold, bold: true);
        Label(c, "GPU BOOST  ·  V/F BEHAVIOUR", 60 + w + 36, y, 46, Dim);
        Label(c, SceneClock.Now.ToString("HH:mm"), W - 60, y, 68, Text, SKTextAlign.Right, bold: true);
    }

    private static string Volts(float v) => float.IsNaN(v) ? "--" : v.ToString("0.000");

    // ---------------------------------------------------------------- V/F plot

    private void Plot(SKCanvas c, Snapshot s, SKRect card)
    {
        Card(c, card, "V/F CURVE");
        Label(c, "MHz  vs  CORE VOLTS  ·  2 MIN", card.Right - 48, card.Top + 88, 44, Dim, SKTextAlign.Right);
        var plot = new SKRect(card.Left + 200, card.Top + 140, card.Right - 60, card.Bottom - 110);

        // Data extent over the window.
        float vMin = float.MaxValue, vMax = float.MinValue, fMin = float.MaxValue, fMax = float.MinValue;
        int valid = 0;
        for (int a = 0; a < _count; a++)
        {
            ref var p = ref At(a);
            if (!Valid(p)) continue;
            valid++;
            vMin = Math.Min(vMin, p.V); vMax = Math.Max(vMax, p.V);
            fMin = Math.Min(fMin, p.Mhz); fMax = Math.Max(fMax, p.Mhz);
        }
        bool live = !float.IsNaN(s.GpuVoltage) && !float.IsNaN(s.GpuCoreClock) && s.GpuVoltage > 0.3f;
        if (live)
        {
            vMin = Math.Min(vMin, s.GpuVoltage); vMax = Math.Max(vMax, s.GpuVoltage);
            fMin = Math.Min(fMin, s.GpuCoreClock); fMax = Math.Max(fMax, s.GpuCoreClock);
        }

        // Target ranges, snapped to round numbers with a minimum span, then eased.
        float txLo = 0.70f, txHi = 1.10f, tyLo = 1800, tyHi = 3000;
        if (valid > 0 || live)
        {
            txLo = MathF.Floor((vMin - 0.015f) / 0.05f) * 0.05f;
            txHi = MathF.Ceiling((vMax + 0.015f) / 0.05f) * 0.05f;
            while (txHi - txLo < 0.199f) { txLo -= 0.025f; txHi += 0.025f; }
            tyLo = MathF.Floor((fMin - 40) / 100) * 100;
            tyHi = MathF.Ceiling((fMax + 60) / 100) * 100;
            while (tyHi - tyLo < 599) { tyLo -= 50; tyHi += 50; }
            tyLo = Math.Max(0, tyLo);
        }
        float k = 1 - MathF.Exp(-_clock.Dt * 3);
        float kp = 1 - MathF.Exp(-_clock.Dt * 8);
        if (!_primed)
        {
            (_xLo, _xHi, _yLo, _yHi) = (txLo, txHi, tyLo, tyHi);
            if (live) (_ptV, _ptF) = (s.GpuVoltage, s.GpuCoreClock);
            _primed = true;
        }
        _xLo += (txLo - _xLo) * k; _xHi += (txHi - _xHi) * k;
        _yLo += (tyLo - _yLo) * k; _yHi += (tyHi - _yHi) * k;
        if (live)
        {
            if (_ptV <= 0) (_ptV, _ptF) = (s.GpuVoltage, s.GpuCoreClock);
            _ptV += (s.GpuVoltage - _ptV) * kp;
            _ptF += (s.GpuCoreClock - _ptF) * kp;
        }

        float xLo = _xLo, xSpan = Math.Max(1e-3f, _xHi - _xLo), yLo = _yLo, ySpan = Math.Max(1, _yHi - _yLo);
        SKPoint Map(float v, float f) => new(plot.Left + (v - xLo) / xSpan * plot.Width, plot.Bottom - (f - yLo) / ySpan * plot.Height);

        var livePt = live ? Map(_ptV, _ptF) : new SKPoint(float.NaN, float.NaN);
        Grid(c, plot, xLo, _xHi, yLo, _yHi, Map, livePt);

        if (valid == 0 && !live)
        {
            Label(c, "NO VOLTAGE / CLOCK SENSORS", plot.MidX, plot.MidY + 18, 56, Dim, SKTextAlign.Center, bold: true);
            return;
        }

        c.Save();
        c.ClipRect(new SKRect(plot.Left - 24, plot.Top - 24, plot.Right + 24, plot.Bottom + 24));

        // Upper envelope: the highest clock seen at each voltage, i.e. the curve as far as it's been explored.
        const float bin = 0.005f;
        int nb = Math.Clamp((int)MathF.Ceiling(xSpan / bin), 1, MaxBins);
        Array.Fill(_env, float.NaN, 0, nb);
        float peakF = float.NaN;
        for (int a = 0; a < _count; a++)
        {
            ref var p = ref At(a);
            if (!Valid(p)) continue;
            int b = (int)((p.V - xLo) / xSpan * nb);
            if (b < 0 || b >= nb) continue;
            if (float.IsNaN(_env[b]) || p.Mhz > _env[b]) _env[b] = p.Mhz;
            if (float.IsNaN(peakF) || p.Mhz > peakF) peakF = p.Mhz;
        }
        using (var env = new SKPathBuilder())
        {
            bool started = false;
            int pts = 0;
            for (int b = 0; b < nb; b++)
            {
                if (float.IsNaN(_env[b])) continue;
                var pt = Map(xLo + (b + 0.5f) / nb * xSpan, _env[b]);
                if (!started) { env.MoveTo(pt); started = true; } else env.LineTo(pt);
                pts++;
            }
            if (pts > 1)
            {
                using var path = env.Detach();
                using var glow = new SKPaint
                {
                    Color = Gold.WithAlpha(40), IsStroke = true, StrokeWidth = 18, IsAntialias = true,
                    StrokeJoin = SKStrokeJoin.Round, StrokeCap = SKStrokeCap.Round,
                };
                using var line = new SKPaint
                {
                    Color = Gold.WithAlpha(170), IsStroke = true, StrokeWidth = 5, IsAntialias = true,
                    StrokeJoin = SKStrokeJoin.Round, StrokeCap = SKStrokeCap.Round,
                };
                c.DrawPath(path, glow);
                c.DrawPath(path, line);
            }
        }

        // Peak clock of the window: a dashed rule.
        if (!float.IsNaN(peakF))
        {
            float py = Map(xLo, peakF).Y;
            using var dash = new SKPaint
            {
                Color = GoldDim, IsStroke = true, StrokeWidth = 4, IsAntialias = true,
                PathEffect = SKPathEffect.CreateDash([18, 14], 0),
            };
            c.DrawLine(plot.Left, py, plot.Right, py, dash);
        }

        // Trail: oldest first so the newest sit on top; older points fade and shrink.
        using var dot = new SKPaint { IsAntialias = true };
        for (int a = _count - 1; a >= 0; a--)
        {
            ref var p = ref At(a);
            if (!Valid(p)) continue;
            float age = (float)a / Capacity, life = 1 - age;
            dot.Color = p.Color.WithAlpha((byte)(30 + 200 * life * life));
            c.DrawCircle(Map(p.V, p.Mhz), 5 + 5 * life, dot);
        }

        // The last few seconds as a fading streak leading into the live point.
        using var streak = new SKPaint { IsStroke = true, StrokeWidth = 6, IsAntialias = true, StrokeCap = SKStrokeCap.Round };
        const int tail = 20;
        SKPoint? prev = live ? Map(_ptV, _ptF) : null;
        for (int a = 0; a < Math.Min(tail, _count); a++)
        {
            ref var p = ref At(a);
            if (!Valid(p)) { prev = null; continue; }
            var pt = Map(p.V, p.Mhz);
            if (prev is { } q)
            {
                streak.Color = Text.WithAlpha((byte)(200 * (1 - (float)a / tail)));
                c.DrawLine(q, pt, streak);
            }
            prev = pt;
        }
        c.Restore();

        if (!float.IsNaN(peakF))
        {
            float py = Map(xLo, peakF).Y;
            Pill(c, "PEAK " + F0(peakF), plot.Right - 6, py, GoldDim, Gold, SKTextAlign.Right);
        }

        if (!live) return;

        // Live operating point: crosshair to the axes, readouts on them, and a breathing glow.
        var now = Map(_ptV, _ptF);
        now = new SKPoint(Math.Clamp(now.X, plot.Left, plot.Right), Math.Clamp(now.Y, plot.Top, plot.Bottom));
        using (var cross = new SKPaint
        {
            Color = Gold.WithAlpha(150), IsStroke = true, StrokeWidth = 4, IsAntialias = true,
            PathEffect = SKPathEffect.CreateDash([10, 10], 0),
        })
        {
            c.DrawLine(plot.Left, now.Y, now.X, now.Y, cross);
            c.DrawLine(now.X, now.Y, now.X, plot.Bottom, cross);
        }

        float pulse = 0.5f + 0.5f * MathF.Sin(_clock.Time * 3.4f);
        var col = PctColor(s.GpuPowerLimitPct);
        using (var halo = new SKPaint
        {
            Shader = SKShader.CreateRadialGradient(now, 90 + 20 * pulse,
                [col.WithAlpha((byte)(110 + 50 * pulse)), col.WithAlpha(0)], SKShaderTileMode.Clamp),
        })
            c.DrawCircle(now, 110, halo);
        using (var ring = new SKPaint { Color = col, IsStroke = true, StrokeWidth = 5, IsAntialias = true })
            c.DrawCircle(now, 26 + 6 * pulse, ring);
        using (var core = new SKPaint { Color = Text, IsAntialias = true })
            c.DrawCircle(now, 14, core);

        Pill(c, F0(s.GpuCoreClock), plot.Left - 16, now.Y, Gold, Gold, SKTextAlign.Right, filled: true);
        Pill(c, Volts(s.GpuVoltage) + " V", now.X, plot.Bottom + 56, Gold, Gold, SKTextAlign.Center, filled: true);
    }

    /// <summary>Grid lines with tick labels on the left (MHz) and below (V).</summary>
    private static void Grid(SKCanvas c, SKRect plot, float xLo, float xHi, float yLo, float yHi, Func<float, float, SKPoint> map, SKPoint avoid)
    {
        using var line = new SKPaint { Color = Track, StrokeWidth = 4, IsAntialias = true };
        float ySpan = yHi - yLo, xSpan = xHi - xLo;
        float yStep = ySpan <= 700 ? 100 : ySpan <= 1300 ? 200 : ySpan <= 1800 ? 250 : ySpan <= 3500 ? 500 : 1000;
        float xStep = xSpan <= 0.26f ? 0.05f : xSpan <= 0.6f ? 0.1f : 0.2f;

        for (float f = MathF.Ceiling(yLo / yStep) * yStep; f <= yHi + 0.1f; f += yStep)
        {
            float y = map(xLo, f).Y;
            if (y < plot.Top - 2 || y > plot.Bottom + 2) continue;
            c.DrawLine(plot.Left, y, plot.Right, y, line);
            if (MathF.Abs(y - avoid.Y) < 56) continue; // the live clock readout sits here
            Label(c, f.ToString("0"), plot.Left - 28, y + 16, 44, Dim, SKTextAlign.Right);
        }
        for (float v = MathF.Ceiling(xLo / xStep - 1e-3f) * xStep; v <= xHi + 1e-4f; v += xStep)
        {
            float x = map(v, yLo).X;
            if (x < plot.Left - 2 || x > plot.Right + 2) continue;
            c.DrawLine(x, plot.Top, x, plot.Bottom, line);
            if (MathF.Abs(x - avoid.X) < 150) continue; // the live voltage readout sits here
            Label(c, v.ToString("0.00"), x, plot.Bottom + 72, 44, Dim, SKTextAlign.Center);
        }
        using var axis = new SKPaint { Color = CardEdge, StrokeWidth = 5, IsAntialias = true };
        c.DrawLine(plot.Left, plot.Bottom, plot.Right, plot.Bottom, axis);
        c.DrawLine(plot.Left, plot.Top, plot.Left, plot.Bottom, axis);
    }

    /// <summary>A small rounded tag centred vertically on <paramref name="y"/>.</summary>
    private static void Pill(SKCanvas c, string text, float x, float y, SKColor edge, SKColor color, SKTextAlign align, bool filled = false)
    {
        float tw = TextWidth(text) + 36, h = 60;
        float left = align switch { SKTextAlign.Right => x - tw, SKTextAlign.Center => x - tw / 2, _ => x };
        var r = new SKRect(left, y - h / 2, left + tw, y + h / 2);
        using var fill = new SKPaint { Color = filled ? new SKColor(0x1C, 0x17, 0x0C) : CardFill, IsAntialias = true };
        using var stroke = new SKPaint { Color = edge, IsStroke = true, StrokeWidth = 4, IsAntialias = true };
        c.DrawRoundRect(r, h / 2, h / 2, fill);
        c.DrawRoundRect(r, h / 2, h / 2, stroke);
        Label(c, text, r.MidX, y + 16, 44, color, SKTextAlign.Center, bold: true);
    }

    // Measuring via Label's return value would draw; estimate from a hidden draw instead.
    private static readonly SKSurface Measure = SKSurface.Create(new SKImageInfo(1, 1));
    private static readonly object MeasureGate = new();
    private static float TextWidth(string text)
    {
        lock (MeasureGate) return Label(Measure.Canvas, text, -10000, -10000, 44, Text, bold: true);
    }

    // ---------------------------------------------------------------- limiter heuristic

    private enum Verdict { NoData, Idle, Power, Thermal, PowerThermal, Boosting }

    private static Verdict Judge(Snapshot s)
    {
        bool hasLoad = !float.IsNaN(s.GpuLoad), hasPct = !float.IsNaN(s.GpuPowerLimitPct), hasT = !float.IsNaN(s.GpuTemp);
        if (!hasLoad && !hasPct && !hasT) return Verdict.NoData;
        bool power = hasPct && s.GpuPowerLimitPct >= PowerPct;
        bool hot = hasT && s.GpuTemp >= ThermalC;
        if (power && hot) return Verdict.PowerThermal;
        if (power) return Verdict.Power;
        if (hot) return Verdict.Thermal;
        if (hasLoad && s.GpuLoad < IdleLoad) return Verdict.Idle;
        return Verdict.Boosting;
    }

    private void Limiter(SKCanvas c, Snapshot s, SKRect r)
    {
        Card(c, r, "HOLDING IT BACK");
        Label(c, "BEST GUESS", r.Right - 48, r.Top + 88, 44, Dim, SKTextAlign.Right);

        var cand = Judge(s);
        if (cand != _candidate) { _candidate = cand; _candidateSince = _clock.Time; }
        if (_verdict == Verdict.NoData || _clock.Time - _candidateSince >= 1.2f) _verdict = _candidate;

        var hotPower = Lerp(Gold, Hot, 0.55f);
        var (word, color, why) = _verdict switch
        {
            Verdict.Power => ("POWER LIMIT", hotPower, $"board at {F0(s.GpuPowerLimitPct)}% of its power limit"),
            Verdict.Thermal => ("THERMAL", Hot, $"core {F0(s.GpuTemp)} °C, near the ~{TempLimitC:0} °C limit"),
            Verdict.PowerThermal => ("POWER + THERMAL", Hot, $"{F0(s.GpuPowerLimitPct)}% of power limit  ·  {F0(s.GpuTemp)} °C"),
            Verdict.Idle => ("IDLE", Cool, $"load {F0(s.GpuLoad)}%  ·  clocks parked low"),
            Verdict.Boosting => ("BOOSTING", Gold, "under its power and thermal limits"),
            _ => ("--", Dim, "no load, power or temperature sensor"),
        };

        float x = r.Left + 64, y = r.Top + 200;
        // Status lamp: breathes when something is limiting.
        bool limiting = _verdict is Verdict.Power or Verdict.Thermal or Verdict.PowerThermal;
        float pulse = limiting ? 0.5f + 0.5f * MathF.Sin(_clock.Time * 4f) : 1;
        var lamp = new SKPoint(x + 22, y - 36);
        using (var halo = new SKPaint
        {
            Shader = SKShader.CreateRadialGradient(lamp, 54, [color.WithAlpha((byte)(70 + 80 * pulse)), color.WithAlpha(0)], SKShaderTileMode.Clamp),
        })
            c.DrawCircle(lamp, 54, halo);
        using (var dot = new SKPaint { Color = color, IsAntialias = true }) c.DrawCircle(lamp, 18, dot);

        Label(c, word, x + 70, y, _verdict == Verdict.PowerThermal ? 84 : 104, color, bold: true);
        Label(c, why, x, r.Bottom - 32, 44, Dim);
    }

    // ---------------------------------------------------------------- gauges

    private static void Gauges(SKCanvas c, DashboardState st, Snapshot s, SKRect r)
    {
        Card(c, r);
        float cy = r.Top + 138, rad = 104;
        float lx = r.Left + r.Width * 0.27f, rx = r.Left + r.Width * 0.73f;

        // Power limit: % inside, board watts in the gap of the arc, a mark at 95 % where the heuristic calls it.
        var pc = PctColor(s.GpuPowerLimitPct);
        Gauge(c, new SKPoint(lx, cy), rad, 24, st.Ease("boost.pct", s.GpuPowerLimitPct / 100f), pc);
        Tick(c, new SKPoint(lx, cy), rad, PowerPct / 100f);
        Value(c, F0(s.GpuPowerLimitPct), "%", lx, cy + 30, 88, Text, SKTextAlign.Center);
        Label(c, F0(s.GpuPower) + " W", lx, cy + 106, 52, Text, SKTextAlign.Center, bold: true);
        Label(c, "POWER LIMIT", lx, r.Bottom - 40, 44, Dim, SKTextAlign.Center);

        // Core temperature against ~90 °C, memory junction in the gap, a mark where THERMAL is called.
        var tc = TempColor(s.GpuTemp);
        Gauge(c, new SKPoint(rx, cy), rad, 24, st.Ease("boost.temp", s.GpuTemp / TempLimitC), tc);
        Tick(c, new SKPoint(rx, cy), rad, ThermalC / TempLimitC);
        Value(c, F0(s.GpuTemp), "°C", rx, cy + 30, 88, Text, SKTextAlign.Center);
        Label(c, "MEM " + F0(s.GpuMemJunction) + " °C", rx, cy + 106, 52, Text, SKTextAlign.Center, bold: true);
        Label(c, "CORE TEMP", rx, r.Bottom - 40, 44, Dim, SKTextAlign.Center);
    }

    /// <summary>A short radial mark across a 270° gauge at fraction <paramref name="frac"/>.</summary>
    private static void Tick(SKCanvas c, SKPoint center, float radius, float frac)
    {
        float a = (135 + 270 * Math.Clamp(frac, 0, 1)) * MathF.PI / 180;
        float ci = MathF.Cos(a), si = MathF.Sin(a);
        using var p = new SKPaint { Color = Text.WithAlpha(200), StrokeWidth = 5, IsAntialias = true, StrokeCap = SKStrokeCap.Round };
        c.DrawLine(center.X + ci * (radius - 22), center.Y + si * (radius - 22), center.X + ci * (radius + 22), center.Y + si * (radius + 22), p);
    }

    // ---------------------------------------------------------------- history strips

    private void History(SKCanvas c, SKRect r, string title, float now, string unit, Func<float, string> fmt,
        Func<Sample, float> pick, float snap, float minSpan, SKColor color)
    {
        Card(c, r);
        float x = r.Left + 48;
        Label(c, title, x, r.Top + 70, 46, Dim);
        Value(c, fmt(now), unit, x, r.Top + 176, 92, Text);

        // Scene history, oldest first, scaled to its own min..max so small swings read.
        int n = Capacity;
        float lo = float.MaxValue, hi = float.MinValue;
        for (int i = 0; i < n; i++)
        {
            int age = n - 1 - i;
            float v = float.NaN;
            if (age < _count)
            {
                var p = At(age);
                v = pick(p);
                if (!Valid(p)) v = float.NaN;
            }
            _sparkBuf[i] = v;
            if (!float.IsNaN(v)) { lo = Math.Min(lo, v); hi = Math.Max(hi, v); }
        }
        var g = new SKRect(r.Left + 450, r.Top + 30, r.Right - 40, r.Bottom - 30);
        if (lo > hi) return;
        lo = MathF.Floor(lo / snap) * snap;
        hi = MathF.Ceiling(hi / snap) * snap;
        if (hi - lo < minSpan) { float mid = (hi + lo) / 2; lo = mid - minSpan / 2; hi = mid + minSpan / 2; }
        for (int i = 0; i < n; i++) if (!float.IsNaN(_sparkBuf[i])) _sparkBuf[i] -= lo;
        Spark(c, g, _sparkBuf, hi - lo, color);
    }
}
