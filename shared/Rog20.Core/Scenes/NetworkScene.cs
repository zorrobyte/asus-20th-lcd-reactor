using SkiaSharp;
using static Rog20Monitor.Gfx;

namespace Rog20Monitor;

/// <summary>
/// Internet traffic as a mirrored waveform: download rises above a centre line, upload hangs below it, over the
/// last two minutes. Big live rates, peak and average for the window, auto-scaling round scale labels, and
/// packets that glide along each curve toward "now" (faster and more of them when the line is busy).
/// On the AIO pair the centre line is the gap between the two screens: download on top, upload below.
/// </summary>
public sealed class NetworkScene : IScene
{
    private const int W = Panels.W, H = Panels.H, N = DashboardState.HistorySeconds;
    private const int Packets = 10;

    public string Id => "network";
    public string Name => "Network";
    public string Description => "Internet traffic as a mirrored waveform: download above the line, upload below, over the last two minutes, with live rates, peak and average.";
    public SceneTargets Targets => SceneTargets.Both;
    public int Order => 42;

    // The GPU panel and the AIO pair draw on different threads, so each keeps its own feed.
    private readonly Feed _gpu = new(), _aio = new();

    public void DrawGpu(SKCanvas c, DashboardState st)
    {
        var f = _gpu;
        f.Update(st);
        Background(c, W, H);
        Header(c, f, 100);

        // Left: the live numbers, download over upload like the chart.
        var card = new SKRect(48, 140, 720, 1040);
        Card(c, card);
        using (var div = new SKPaint { Color = CardEdge, StrokeWidth = 4, IsAntialias = true })
            c.DrawLine(card.Left + 40, 590, card.Right - 40, 590, div);
        Hero(c, f, true, 96, 672, 232, 405, 170, 486, 556, 60);
        Hero(c, f, false, 96, 672, 682, 855, 170, 936, 1006, 60);

        // Right: the mirrored waveform.
        Card(c, new SKRect(752, 140, 2192, 1040));
        Chart(c, f, 804, 2140, 240, 590, 590, 940, 208, 1002);
    }

    public void DrawAio(SKCanvas c, DashboardState st)
    {
        var f = _aio;
        f.Update(st);
        Background(c, W, H * 2);

        // Top screen: header, download numbers, download waveform resting on the seam.
        Header(c, f, 100);
        Hero(c, f, true, 66, 2180, 240, 455, 230, 330, 430, 72, rowsLeft: 1480);

        // The two baselines sit just either side of the physical gap between the screens.
        Chart(c, f, 60, 2180, 574, 1046, 1114, 1586, 540, 1650);

        // Bottom screen: upload numbers.
        Hero(c, f, false, 66, 2180, 1790, 2005, 230, 1880, 1980, 72, rowsLeft: 1480);
    }

    // ---------------------------------------------------------------- pieces

    private static void Header(SKCanvas c, Feed f, float y)
    {
        float w = Label(c, "NETWORK", 60, y, 68, Gold, bold: true);
        Label(c, "LAST 2 MINUTES", 60 + w + 36, y, 46, Dim);
        float tw = Label(c, Bytes(f.Total), W - 60, y, 68, Text, SKTextAlign.Right, bold: true);
        Label(c, "TRANSFERRED", W - 60 - tw - 28, y, 46, Dim, SKTextAlign.Right);
    }

    /// <summary>Title with an arrow, the big live rate, and peak / average rows.</summary>
    private static void Hero(SKCanvas c, Feed f, bool down, float x, float right, float titleY, float valueY,
        float size, float row1Y, float row2Y, float rowSize, float rowsLeft = float.NaN)
    {
        var color = down ? Cool : Gold;
        Arrow(c, x + 20, titleY - 20, 22, down, color);
        Label(c, down ? "DOWNLOAD" : "UPLOAD", x + 58, titleY, 54, color, bold: true);
        var (num, unit) = Rate(down ? f.LiveDown : f.LiveUp);
        Value(c, num, unit, x - 4, valueY, size, Text);

        float rl = float.IsNaN(rowsLeft) ? x : rowsLeft;
        Row(c, rl, right, row1Y, "PEAK", down ? f.PeakDown : f.PeakUp, rowSize);
        Row(c, rl, right, row2Y, "AVERAGE", down ? f.AvgDown : f.AvgUp, rowSize);
    }

    private static void Row(SKCanvas c, float left, float right, float y, string label, float bps, float size)
    {
        Label(c, label, left, y, 46, Dim);
        var (num, unit) = Rate(bps);
        float uw = Label(c, unit, right, y, 46, Dim, SKTextAlign.Right);
        Label(c, num, right - uw - 14, y, size, Text, SKTextAlign.Right, bold: true);
    }

    private static void Arrow(SKCanvas c, float cx, float cy, float r, bool down, SKColor color)
    {
        using var pb = new SKPathBuilder();
        float s = down ? 1 : -1;
        pb.MoveTo(cx - r, cy - r * 0.6f * s);
        pb.LineTo(cx + r, cy - r * 0.6f * s);
        pb.LineTo(cx, cy + r * 0.8f * s);
        pb.Close();
        using var path = pb.Detach();
        using var p = new SKPaint { Color = color, IsAntialias = true };
        c.DrawPath(path, p);
    }

    /// <summary>
    /// The mirrored waveform between <paramref name="left"/> and <paramref name="right"/>: download fills from
    /// <paramref name="downBase"/> up to <paramref name="downTop"/> (its full scale), upload from
    /// <paramref name="upBase"/> down to <paramref name="upBottom"/>. Scale labels sit on the given baselines.
    /// </summary>
    private static void Chart(SKCanvas c, Feed f, float left, float right, float downTop, float downBase,
        float upBase, float upBottom, float downLabelY, float upLabelY)
    {
        float t = f.Clock.Time;
        float dx = (right - left) / N;
        // Sample i is (N-1-i)+Frac seconds old; index N is the live head at "now".
        for (int i = 0; i <= N; i++) f.Xs[i] = i == N ? right : right - (N - 1 - i + f.Frac) * dx;
        for (int i = 0; i <= N; i++)
        {
            float vd = i == N ? f.LiveDown : f.Down[i], vu = i == N ? f.LiveUp : f.Up[i];
            f.Yd[i] = float.IsNaN(vd) ? float.NaN : downBase - Math.Clamp(vd / f.ScaleDown, 0, 1) * (downBase - downTop);
            f.Yu[i] = float.IsNaN(vu) ? float.NaN : upBase + Math.Clamp(vu / f.ScaleUp, 0, 1) * (upBottom - upBase);
        }

        // Grid: full scale and half scale, dashed; time ticks every 30 s on the baselines.
        using (var grid = new SKPaint
               {
                   Color = Track, StrokeWidth = 4, IsAntialias = true,
                   PathEffect = SKPathEffect.CreateDash([18, 18], 0),
               })
        {
            c.DrawLine(left, downTop, right, downTop, grid);
            c.DrawLine(left, (downTop + downBase) / 2, right, (downTop + downBase) / 2, grid);
            c.DrawLine(left, upBottom, right, upBottom, grid);
            c.DrawLine(left, (upBase + upBottom) / 2, right, (upBase + upBottom) / 2, grid);
        }
        Label(c, ScaleText(f.TargetDown), left, downLabelY, 44, Dim);
        Label(c, ScaleText(f.TargetUp), left, upLabelY, 44, Dim);
        Label(c, "NOW", right, downLabelY, 44, Dim, SKTextAlign.Right);

        c.Save();
        c.ClipRect(new SKRect(left, downTop - 30, right + 60, upBottom + 30));
        Area(c, f, f.Yd, downBase, downTop, Cool);
        Area(c, f, f.Yu, upBase, upBottom, Gold);
        c.Restore();

        // Baselines (one centre line on the GPU panel, one per screen on the AIO) with time ticks.
        using (var axis = new SKPaint { Color = GoldDim, StrokeWidth = 4, IsAntialias = true })
        {
            c.DrawLine(left, downBase, right, downBase, axis);
            if (upBase != downBase) c.DrawLine(left, upBase, right, upBase, axis);
            for (int k = 1; k < 4; k++)
            {
                float x = right - k * 30 * dx;
                c.DrawLine(x, downBase - 14, x, downBase + (upBase == downBase ? 14 : 0), axis);
                if (upBase != downBase) c.DrawLine(x, upBase, x, upBase + 14, axis);
            }
        }

        // Between the half-scale line and full scale, clear of the dashed grid.
        Collecting(c, f, f.Yd, left, right, downBase - (downBase - downTop) * 0.75f + 16);
        Collecting(c, f, f.Yu, left, right, upBase + (upBottom - upBase) * 0.75f + 16);

        Flow(c, f, f.Yd, f.LiveDown, f.PhaseDown, Cool);
        Flow(c, f, f.Yu, f.LiveUp, f.PhaseUp, Gold);
        Head(c, right, f.Yd[N], t, Cool);
        Head(c, right, f.Yu[N], t + 0.7f, Gold);
    }

    /// <summary>Filled area plus a glowing edge line for one half of the waveform.</summary>
    private static void Area(SKCanvas c, Feed f, float[] ys, float baseY, float fullY, SKColor color)
    {
        int first = Array.FindIndex(ys, v => !float.IsNaN(v));
        if (first < 0 || first >= N) return;
        using var edge = new SKPathBuilder();
        using var fill = new SKPathBuilder();
        fill.MoveTo(f.Xs[first], baseY);
        bool started = false;
        for (int i = first; i <= N; i++)
        {
            float y = float.IsNaN(ys[i]) ? baseY : ys[i];
            if (!started) { edge.MoveTo(f.Xs[i], y); started = true; } else edge.LineTo(f.Xs[i], y);
            fill.LineTo(f.Xs[i], y);
        }
        fill.LineTo(f.Xs[N], baseY);
        fill.Close();
        using var area = fill.Detach();
        using var line = edge.Detach();
        using var pFill = new SKPaint
        {
            IsAntialias = true,
            Shader = SKShader.CreateLinearGradient(new SKPoint(0, fullY), new SKPoint(0, baseY),
                [color.WithAlpha(150), color.WithAlpha(22)], SKShaderTileMode.Clamp),
        };
        c.DrawPath(area, pFill);
        using var glow = new SKPaint
        {
            Color = color.WithAlpha(60), IsStroke = true, StrokeWidth = 16, IsAntialias = true,
            StrokeJoin = SKStrokeJoin.Round, StrokeCap = SKStrokeCap.Round,
        };
        using var stroke = new SKPaint
        {
            Color = color, IsStroke = true, StrokeWidth = 6, IsAntialias = true,
            StrokeJoin = SKStrokeJoin.Round, StrokeCap = SKStrokeCap.Round,
        };
        c.DrawPath(line, glow);
        c.DrawPath(line, stroke);
    }

    /// <summary>Packets riding the curve toward "now"; more and faster when the line is busy.</summary>
    private static void Flow(SKCanvas c, Feed f, float[] ys, float live, float phase, SKColor color)
    {
        if (float.IsNaN(live)) return;
        int first = Array.FindIndex(ys, v => !float.IsNaN(v));
        if (first < 0 || first >= N) return;
        float x0 = f.Xs[first], x1 = f.Xs[N];
        if (x1 - x0 < 60) return;
        float activity = Activity(live);
        using var halo = new SKPaint { IsAntialias = true };
        using var core = new SKPaint { IsAntialias = true };
        var bright = Lerp(color, Text, 0.55f);
        for (int k = 0; k < Packets; k++)
        {
            float a = Math.Clamp(activity * Packets + 2 - k, 0, 1);
            if (a <= 0) continue;
            // Golden-ratio spacing keeps the packets from marching in lockstep.
            float u = Frac(k * 0.618034f + phase * (1 + (k % 3) * 0.12f));
            float x = x0 + u * (x1 - x0);
            float y = CurveY(f, ys, first, x);
            if (float.IsNaN(y)) continue;
            a *= MathF.Sin(u * MathF.PI); // fade in at the start, out at "now"
            halo.Color = color.WithAlpha((byte)(80 * a));
            core.Color = bright.WithAlpha((byte)(255 * a));
            c.DrawCircle(x, y, 24, halo);
            c.DrawCircle(x, y, 9, core);
        }
    }

    /// <summary>The live end of a curve: a solid dot with a ring that keeps pulsing outward.</summary>
    private static void Head(SKCanvas c, float x, float y, float t, SKColor color)
    {
        if (float.IsNaN(y)) return;
        float p = Frac(t / 1.6f);
        using var ring = new SKPaint
        {
            Color = color.WithAlpha((byte)(170 * (1 - p))), IsStroke = true, StrokeWidth = 5, IsAntialias = true,
        };
        c.DrawCircle(x, y, 12 + 34 * p, ring);
        using var dot = new SKPaint { Color = Lerp(color, Text, 0.4f), IsAntialias = true };
        c.DrawCircle(x, y, 12, dot);
    }

    /// <summary>While a half has too little history to read, says so in the empty part instead of looking broken.</summary>
    private static void Collecting(SKCanvas c, Feed f, float[] ys, float left, float right, float y)
    {
        int first = Array.FindIndex(ys, v => !float.IsNaN(v));
        float start = first < 0 ? right : f.Xs[first];
        float empty = (start - left) / (right - left);
        float a = Math.Clamp((empty - 0.5f) / 0.15f, 0, 1);
        if (a <= 0) return;
        Label(c, "COLLECTING HISTORY", (left + start) / 2, y, 44, Dim.WithAlpha((byte)(200 * a)), SKTextAlign.Center);
    }

    private static float CurveY(Feed f, float[] ys, int first, float x)
    {
        for (int i = first; i < N; i++)
        {
            if (x > f.Xs[i + 1]) continue;
            float y0 = ys[i], y1 = ys[i + 1];
            if (float.IsNaN(y0) || float.IsNaN(y1)) return float.NaN;
            float span = f.Xs[i + 1] - f.Xs[i];
            return span <= 0 ? y1 : y0 + (y1 - y0) * (x - f.Xs[i]) / span;
        }
        return ys[N];
    }

    /// <summary>0 at 1 KB/s or less, 1 at 10 MB/s and above (logarithmic).</summary>
    private static float Activity(float bps) =>
        float.IsNaN(bps) ? 0 : Math.Clamp(MathF.Log10(Math.Max(bps, 1) / 1e3f) / 4f, 0, 1);

    private static float Frac(float v) => v - MathF.Floor(v);

    /// <summary>The next 1-2-5 step at or above <paramref name="v"/>, never below <paramref name="min"/>.</summary>
    private static float Nice(float v, float min)
    {
        v = Math.Max(float.IsNaN(v) ? 0 : v, min);
        float mag = MathF.Pow(10, MathF.Floor(MathF.Log10(v)));
        float m = v / mag;
        return (m <= 1.0001f ? 1 : m <= 2 ? 2 : m <= 5 ? 5 : 10) * mag;
    }

    private static string ScaleText(float bps) =>
        bps >= 1e9f ? $"{bps / 1e9f:0.#} GB/s"
        : bps >= 1e6f ? $"{bps / 1e6f:0.#} MB/s"
        : bps >= 1e3f ? $"{bps / 1e3f:0.#} KB/s"
        : $"{bps:0} B/s";

    private static string Bytes(float b) =>
        float.IsNaN(b) || b <= 0 ? "0 MB"
        : b >= 1e12f ? $"{b / 1e12f:0.0} TB"
        : b >= 1e9f ? $"{b / 1e9f:0.0} GB"
        : b >= 1e6f ? (b >= 1e8f ? $"{b / 1e6f:0} MB" : $"{b / 1e6f:0.0} MB")
        : $"{b / 1e3f:0} KB";

    // ---------------------------------------------------------------- per-target history and animation state

    private sealed class Feed
    {
        public readonly AnimClock Clock = new();
        public readonly float[] Down = Empty(), Up = Empty();
        public readonly float[] Xs = new float[N + 1], Yd = new float[N + 1], Yu = new float[N + 1];
        public float Frac, LiveDown, LiveUp;
        public float PeakDown, PeakUp, AvgDown, AvgUp, Total;
        public float TargetDown, TargetUp, ScaleDown, ScaleUp, PhaseDown, PhaseUp;
        private float _lastSample = float.NaN, _lastDraw;

        private static float[] Empty() => Enumerable.Repeat(float.NaN, N).ToArray();

        public void Update(DashboardState st)
        {
            Clock.Tick();
            float t = Clock.Time;
            LiveDown = st.Now.NetDown;
            LiveUp = st.Now.NetUp;

            if (float.IsNaN(_lastSample) || t - _lastDraw > 3)
            {
                // First frame, or back after being off screen: take the engine's download history (it keeps
                // recording while we are not drawn); upload only exists while drawn, so leave a gap for the
                // time we missed.
                Array.Copy(st.NetDown.ToArray(), Down, N);
                int missed = float.IsNaN(_lastSample) ? N : (int)Math.Min(N, t - _lastSample);
                Shift(Up, missed, float.NaN);
                _lastSample = t;
            }
            while (t - _lastSample >= 1)
            {
                Shift(Down, 1, LiveDown);
                Shift(Up, 1, LiveUp);
                _lastSample += 1;
            }
            _lastDraw = t;
            Frac = Math.Clamp(t - _lastSample, 0, 1);

            (PeakDown, AvgDown, float sumD) = Stats(Down, LiveDown);
            (PeakUp, AvgUp, float sumU) = Stats(Up, LiveUp);
            Total = sumD + sumU;

            TargetDown = Nice(PeakDown * 1.1f, 100e3f);
            TargetUp = Nice(PeakUp * 1.1f, 100e3f);
            float k = Math.Min(1, Clock.Dt * 4);
            ScaleDown = ScaleDown <= 0 ? TargetDown : ScaleDown + (TargetDown - ScaleDown) * k;
            ScaleUp = ScaleUp <= 0 ? TargetUp : ScaleUp + (TargetUp - ScaleUp) * k;

            PhaseDown += Clock.Dt * (0.05f + 0.16f * Activity(LiveDown));
            PhaseUp += Clock.Dt * (0.05f + 0.16f * Activity(LiveUp));
        }

        /// <summary>Moves everything <paramref name="n"/> places toward the start and fills the end with <paramref name="v"/>.</summary>
        private static void Shift(float[] a, int n, float v)
        {
            if (n <= 0) return;
            n = Math.Min(n, a.Length);
            Array.Copy(a, n, a, 0, a.Length - n);
            for (int i = a.Length - n; i < a.Length; i++) a[i] = v;
        }

        private static (float Peak, float Avg, float Sum) Stats(float[] a, float live)
        {
            float peak = float.NaN, sum = 0;
            int n = 0;
            foreach (var v in a)
            {
                if (float.IsNaN(v)) continue;
                sum += v;
                n++;
                if (float.IsNaN(peak) || v > peak) peak = v;
            }
            if (!float.IsNaN(live) && (float.IsNaN(peak) || live > peak)) peak = live;
            float avg = n > 0 ? sum / n : live;
            return (peak, avg, sum);
        }
    }
}
