using SkiaSharp;
using static Rog20Monitor.Gfx;

namespace Rog20Monitor;

/// <summary>
/// Every logical CPU thread as a ribbon of heat flowing right to left: each row is a thread, each column half a
/// second, the colour its load (dark at idle, gold when working, red when pinned). Rows are grouped by CCD, a live
/// bar per thread sits at the "now" edge, and a side card gives load, clock, package temperature, the busier CCD
/// and the busiest thread. The scene keeps its own short per-thread history (one per target, since the GPU panel
/// and the AIO pair draw on different threads).
/// </summary>
public sealed class ThreadsScene : IScene
{
    private const int W = Panels.W, H = Panels.H;

    /// <summary>Seconds per heat-map column.</summary>
    private const float Period = 0.5f;

    /// <summary>Columns kept; more than the widest grid shows.</summary>
    private const int Capacity = 128;

    public string Id => "threads";
    public string Name => "Threads";
    public string Description => "All 32 CPU threads as a scrolling heat map grouped by CCD, with live per-thread bars, load, clock, package temperature and the busier CCD.";
    public SceneTargets Targets => SceneTargets.Both;
    public int Order => 43;

    private readonly Lane _gpu = new(), _aio = new();

    // ---------------------------------------------------------------- per-target state

    private sealed class Lane
    {
        public readonly AnimClock Clock = new();
        public readonly float[][] Hist = Enumerable.Range(0, Capacity).Select(_ => new float[64]).ToArray();
        public readonly int[] Lengths = new int[Capacity];
        public int Head = -1, Count;
        public float NextAt;
        public float[] Live = [];

        /// <summary>Advances the clock, stores a column every <see cref="Period"/>, eases the live bars. Returns the
        /// fraction (0..1) of the current column that has elapsed, for smooth scrolling.</summary>
        public float Update(float[] loads)
        {
            Clock.Tick();
            if (Head < 0)
            {
                Backfill();
                Push(loads);
                NextAt = Clock.Time + Period;
            }
            while (Clock.Time >= NextAt)
            {
                Push(loads);
                NextAt += Period;
                if (Clock.Time - NextAt > Period * 4) NextAt = Clock.Time + Period; // resumed after a pause
            }
            if (Live.Length != loads.Length) Live = (float[])loads.Clone();
            float k = 1 - MathF.Exp(-Clock.Dt * 9);
            for (int i = 0; i < Live.Length; i++)
            {
                float t = float.IsNaN(loads[i]) ? 0 : loads[i];
                Live[i] = float.IsNaN(Live[i]) ? t : Live[i] + (t - Live[i]) * k;
            }
            return Math.Clamp(1 - (NextAt - Clock.Time) / Period, 0, 1);
        }

        private void Push(float[] loads)
        {
            Head = (Head + 1) % Capacity;
            int n = Math.Min(loads.Length, 64);
            Array.Copy(loads, Hist[Head], n);
            Lengths[Head] = n;
            Count = Math.Min(Count + 1, Capacity);
        }

        /// <summary>Column <paramref name="age"/> (0 = newest stored), or null if there is none yet.</summary>
        public float[]? At(int age, out int len)
        {
            len = 0;
            if (age >= Count) return null;
            int i = ((Head - age) % Capacity + Capacity) % Capacity;
            len = Lengths[i];
            return Hist[i];
        }

        /// <summary>Under ROG20_DEMO the synthetic sensors have a past, so the preview shows a full map.</summary>
        private void Backfill()
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ROG20_DEMO"))) return;
            for (int k = Capacity - 1; k >= 1; k--) Push(DemoData.Snapshot(-k * Period).CoreLoads);
        }
    }

    // ---------------------------------------------------------------- colour

    private static readonly SKColor[] Ramp = MakeRamp();

    /// <summary>Load 0..100 to colour: near-black at idle, dim gold, gold, then red when pinned.</summary>
    private static SKColor[] MakeRamp()
    {
        var idle = new SKColor(0x1A, 0x18, 0x1F);
        var r = new SKColor[101];
        for (int i = 0; i <= 100; i++)
        {
            float v = i / 100f;
            r[i] = v < 0.3f ? Lerp(idle, GoldDim, v / 0.3f)
                : v < 0.7f ? Lerp(GoldDim, Gold, (v - 0.3f) / 0.4f)
                : Lerp(Gold, Hot, (v - 0.7f) / 0.3f);
        }
        return r;
    }

    private static SKColor LoadColor(float v) => float.IsNaN(v) ? Track : Ramp[(int)Math.Clamp(v, 0, 100)];

    private static SKColor TempColor(float t) => Heat(t, 40, 68, 90);

    // ---------------------------------------------------------------- layouts

    public void DrawGpu(SKCanvas c, DashboardState st)
    {
        var s = st.Now;
        var loads = s.CoreLoads;
        float frac = _gpu.Update(loads);
        var m = Measure(loads);
        Background(c, W, H);

        // Left: the numbers.
        var side = new SKRect(40, 40, 640, 1040);
        Card(c, side, "CPU");
        BigLoad(c, s, 100, 330, 230);
        Bar(c, new SKRect(100, 372, 580, 400), st.Ease("thr.load", s.CpuLoad / 100f), LoadColor(s.CpuLoad));
        Label(c, "CLOCK", 100, 500, 44, Dim);
        Value(c, Ghz(s.CpuClock), "GHz", 100, 600, 104, Text);
        Label(c, "PACKAGE", 580, 500, 44, Dim, SKTextAlign.Right);
        Value(c, F0(s.CpuTemp), "°C", 580, 600, 104, TempColor(s.CpuTemp), SKTextAlign.Right);
        Divider(c, 100, 580, 660);
        Busier(c, m, 100, 580, 740, 830);
        Peak(c, m, 100, 580, 910, 995);

        // Right: the map, CCD1 above CCD2.
        var main = new SKRect(680, 40, 2200, 1040);
        Card(c, main);
        int half = m.Half;
        CcdHeader(c, "CCD 1", m.Avg1, s.Ccd1, m.Busier == 1, 730, 2160, 128);
        Map(c, _gpu, frac, new SKRect(730, 160, 1880, 520), new SKRect(1920, 160, 2160, 520), 0, half, m.PeakIndex);
        CcdHeader(c, "CCD 2", m.Avg2, s.Ccd2, m.Busier == 2, 730, 2160, 628);
        Map(c, _gpu, frac, new SKRect(730, 660, 1880, 1000), new SKRect(1920, 660, 2160, 1000), half, m.N - half, m.PeakIndex);
    }

    public void DrawAio(SKCanvas c, DashboardState st)
    {
        var s = st.Now;
        var loads = s.CoreLoads;
        float frac = _aio.Update(loads);
        var m = Measure(loads);
        Background(c, W, H * 2);
        int half = m.Half;

        // Top screen: load and clock, CCD1.
        var top = new SKRect(40, 40, 640, 1040);
        Card(c, top, "CPU");
        BigLoad(c, s, 100, 380, 260);
        Bar(c, new SKRect(100, 430, 580, 460), st.Ease("thr.load", s.CpuLoad / 100f), LoadColor(s.CpuLoad));
        Label(c, "CLOCK", 100, 600, 44, Dim);
        Value(c, Ghz(s.CpuClock), "GHz", 100, 720, 130, Text);
        Divider(c, 100, 580, 790);
        Peak(c, m, 100, 580, 880, 990);

        var map1 = new SKRect(680, 40, 2200, 1040);
        Card(c, map1);
        CcdHeader(c, "CCD 1", m.Avg1, s.Ccd1, m.Busier == 1, 730, 2160, 130);
        Map(c, _aio, frac, new SKRect(730, 170, 1860, 1000), new SKRect(1900, 170, 2160, 1000), 0, half, m.PeakIndex);

        // Bottom screen: temperature and the CCD balance, CCD2.
        const float b = H;
        var bottom = new SKRect(40, b + 40, 640, b + 1040);
        Card(c, bottom, "PACKAGE");
        Value(c, F0(s.CpuTemp), "°C", 100, b + 330, 220, TempColor(s.CpuTemp));
        Bar(c, new SKRect(100, b + 372, 580, b + 400), st.Ease("thr.temp", (s.CpuTemp - 30) / 65f), TempColor(s.CpuTemp));
        Divider(c, 100, 580, b + 470);
        Busier(c, m, 100, 580, b + 560, b + 660);
        Balance(c, st, m, 100, 580, b + 770);

        var map2 = new SKRect(680, b + 40, 2200, b + 1040);
        Card(c, map2);
        CcdHeader(c, "CCD 2", m.Avg2, s.Ccd2, m.Busier == 2, 730, 2160, b + 130);
        Map(c, _aio, frac, new SKRect(730, b + 170, 1860, b + 1000), new SKRect(1900, b + 170, 2160, b + 1000), half, m.N - half, m.PeakIndex);
    }

    // ---------------------------------------------------------------- measurements

    private readonly record struct Metrics(int N, int Half, float Avg1, float Avg2, int Busier, int PeakIndex, float PeakLoad);

    private static Metrics Measure(float[] loads)
    {
        int n = loads.Length, half = (n + 1) / 2;
        if (n == 0) return new Metrics(32, 16, float.NaN, float.NaN, 0, -1, float.NaN);
        float s1 = 0, s2 = 0, peak = float.NaN;
        int c1 = 0, c2 = 0, pi = -1;
        for (int i = 0; i < n; i++)
        {
            float v = loads[i];
            if (float.IsNaN(v)) continue;
            if (i < half) { s1 += v; c1++; } else { s2 += v; c2++; }
            if (pi < 0 || v > peak) { peak = v; pi = i; }
        }
        float a1 = c1 > 0 ? s1 / c1 : float.NaN, a2 = c2 > 0 ? s2 / c2 : float.NaN;
        int busier = float.IsNaN(a1) || float.IsNaN(a2) ? 0 : Math.Abs(a1 - a2) < 3 ? 0 : a1 > a2 ? 1 : 2;
        return new Metrics(n, half, a1, a2, busier, pi, peak);
    }

    private static string Ghz(float mhz) => float.IsNaN(mhz) ? "--" : (mhz / 1000f).ToString("0.00");

    // ---------------------------------------------------------------- pieces

    private static void BigLoad(SKCanvas c, Snapshot s, float x, float y, float size)
    {
        Label(c, "LOAD", x + 480, y - size * 0.62f, 44, Dim, SKTextAlign.Right);
        Value(c, F0(s.CpuLoad), "%", x, y, size, Text);
    }

    private static void Divider(SKCanvas c, float l, float r, float y)
    {
        using var p = new SKPaint { Color = CardEdge, StrokeWidth = 4, IsAntialias = true };
        c.DrawLine(l, y, r, y, p);
    }

    /// <summary>Which CCD carries more of the load, and by how much.</summary>
    private static void Busier(SKCanvas c, Metrics m, float l, float r, float yLabel, float yValue)
    {
        Label(c, "BUSIER", l, yLabel, 44, Dim);
        if (m.Busier == 0)
        {
            Label(c, float.IsNaN(m.Avg1) ? "--" : "BALANCED", l, yValue, 84, Text, bold: true);
            return;
        }
        Label(c, m.Busier == 1 ? "CCD 1" : "CCD 2", l, yValue, 84, Gold, bold: true);
        float diff = MathF.Abs(m.Avg1 - m.Avg2);
        Value(c, "+" + F0(diff), "%", r, yValue, 84, Text, SKTextAlign.Right);
    }

    /// <summary>The busiest single thread.</summary>
    private static void Peak(SKCanvas c, Metrics m, float l, float r, float yLabel, float yValue)
    {
        Label(c, "PEAK THREAD", l, yLabel, 44, Dim);
        Label(c, m.PeakIndex < 0 ? "--" : $"T{m.PeakIndex}", l, yValue, 84, Gold, bold: true);
        Value(c, F0(m.PeakLoad), "%", r, yValue, 84, m.PeakLoad >= 70 ? LoadColor(m.PeakLoad) : Text, SKTextAlign.Right);
    }

    /// <summary>Two bars, CCD1 and CCD2 average load.</summary>
    private static void Balance(SKCanvas c, DashboardState st, Metrics m, float l, float r, float y)
    {
        for (int k = 0; k < 2; k++)
        {
            float avg = k == 0 ? m.Avg1 : m.Avg2, yy = y + k * 130;
            bool hi = m.Busier == k + 1;
            Label(c, k == 0 ? "CCD 1" : "CCD 2", l, yy, 48, hi ? Gold : Dim, bold: true);
            Value(c, F0(avg), "%", r, yy, 60, Text, SKTextAlign.Right);
            Bar(c, new SKRect(l, yy + 28, r, yy + 52), st.Ease($"thr.ccd{k}", avg / 100f), hi ? Gold : GoldDim);
        }
    }

    private static void CcdHeader(SKCanvas c, string name, float avg, float temp, bool busier, float l, float r, float y)
    {
        using var accent = new SKPaint { Color = busier ? Gold : GoldDim, IsAntialias = true };
        c.DrawRoundRect(new SKRect(l, y - 44, l + 10, y + 4), 4, 4, accent);
        float x = l + 30;
        x += Label(c, name, x, y, 60, busier ? Gold : Text, bold: true) + 56;
        x += Value(c, F0(avg), "%", x, y, 60, Text) + 56;
        Value(c, F0(temp), "°C", x, y, 60, TempColor(temp));
        Label(c, "NOW", r, y, 44, Dim, SKTextAlign.Right);
    }

    /// <summary>
    /// Heat map of threads [<paramref name="from"/>, from + <paramref name="count"/>) in <paramref name="map"/>, newest at
    /// the right edge and scrolling smoothly left, plus one live bar per thread in <paramref name="bars"/>.
    /// </summary>
    private static void Map(SKCanvas c, Lane lane, float frac, SKRect map, SKRect bars, int from, int count, int peak)
    {
        if (count <= 0) count = 16;
        const float gap = 6;
        float rowH = (map.Height + gap) / count, cellH = rowH - gap;
        float cw = 20;

        using var cell = new SKPaint { IsAntialias = false };
        using var round = new SKPaint { IsAntialias = true };

        c.Save();
        for (int row = 0; row < count; row++)
        {
            int t = from + row;
            float y0 = map.Top + row * rowH, y1 = y0 + cellH;
            var rowRect = new SKRect(map.Left, y0, map.Right, y1);
            float rad = Math.Min(10, cellH / 2);

            // Row track, then clip the ribbon to it so its ends are rounded like everything else.
            round.Color = Track;
            c.DrawRoundRect(rowRect, rad, rad, round);
            c.Save();
            c.ClipRoundRect(new SKRoundRect(rowRect, rad, rad), antialias: true);

            // The column being filled right now shows the live value.
            float edge = map.Right - frac * cw;
            if (t < lane.Live.Length)
            {
                cell.Color = LoadColor(lane.Live[t]);
                c.DrawRect(new SKRect(edge, y0, map.Right, y1), cell);
            }
            for (int age = 0; ; age++)
            {
                float xr = edge - age * cw;
                if (xr <= map.Left) break;
                var col = lane.At(age, out int len);
                if (col == null) break;
                if (t >= len) continue;
                cell.Color = LoadColor(col[t]);
                c.DrawRect(new SKRect(Math.Max(map.Left, xr - cw), y0, xr, y1), cell);
            }
            c.Restore();

            // The busiest thread gets a gold tick in the margin, tying it to "PEAK THREAD".
            if (t == peak)
            {
                round.Color = Gold;
                c.DrawRoundRect(new SKRect(map.Left - 34, y0 - 3, map.Left - 20, y1 + 3), 5, 5, round);
            }

            // Live bar.
            var track = new SKRect(bars.Left, y0, bars.Right, y1);
            round.Color = Track;
            c.DrawRoundRect(track, rad, rad, round);
            float v = t < lane.Live.Length ? lane.Live[t] : float.NaN;
            if (!float.IsNaN(v) && v > 0.5f)
            {
                float w = Math.Max(cellH, bars.Width * Math.Clamp(v / 100f, 0, 1));
                round.Color = LoadColor(Math.Max(v, 30));
                c.DrawRoundRect(new SKRect(bars.Left, y0, bars.Left + w, y1), rad, rad, round);
            }
        }
        c.Restore();

        // Older columns fade into the card, so the eye lands on the "now" edge and the OLED gets a rest.
        float fadeW = map.Width * 0.35f;
        using var fade = new SKPaint
        {
            Shader = SKShader.CreateLinearGradient(new SKPoint(map.Left - 2, 0), new SKPoint(map.Left + fadeW, 0),
                [CardFill.WithAlpha(235), CardFill.WithAlpha(0)], SKShaderTileMode.Clamp),
        };
        c.DrawRect(new SKRect(map.Left - 2, map.Top - 2, map.Left + fadeW, map.Bottom + 2), fade);

        // The "now" edge: a thin gold rule between the map and the bars.
        float nx = (map.Right + bars.Left) / 2;
        using var rule = new SKPaint { Color = GoldDim, StrokeWidth = 4, IsAntialias = true, StrokeCap = SKStrokeCap.Round };
        c.DrawLine(nx, map.Top, nx, map.Bottom - gap, rule);
    }
}
