using SkiaSharp;
using static Rog20Monitor.Gfx;

namespace Rog20Monitor;

/// <summary>
/// What the GPU is busy with, engine by engine, for streamers and creators: 3D, memory controller, NVENC, NVDEC,
/// video, copy and PCIe bus as rows of live meters with a minute of history each, grouped into render, media and
/// transfer. A PCIe 5.0 x16 card shows host-to-GPU and GPU-to-host traffic as two lanes of packets flowing in
/// opposite directions, with the live rates, their peaks and a shared two-minute mirrored history. Status chips in
/// the header answer the usual questions at a glance: encoding? decoding? copy-bound? bus saturated?
/// The scene keeps its own history at 2 Hz (GPU panel only, so one set of state).
/// </summary>
public sealed class EnginesScene : IScene
{
    private const int W = Panels.W;

    /// <summary>Seconds per history sample.</summary>
    private const float Period = 0.5f;

    /// <summary>Samples kept: two minutes (the PCIe chart); the engine rows show the newest minute.</summary>
    private const int Cap = 240, RowSamples = 120;

    /// <summary>Usable PCIe 5.0 x16 bandwidth per direction, bytes/s (32 GT/s x 16 lanes, 128b/130b).</summary>
    private const float LinkBps = 63e9f;

    public string Id => "engines";
    public string Name => "Engines";
    public string Description => "Every GPU engine (3D, memory, NVENC, NVDEC, video, copy, PCIe) as live meters with history, plus PCIe 5.0 x16 traffic in both directions.";
    public SceneTargets Targets => SceneTargets.Gpu;
    public int Order => 75;

    private static readonly Engine[] Engines =
    [
        new("3D", "RENDER · COMPUTE", 0),
        new("MEMORY", "CONTROLLER", 0),
        new("NVENC", "ENCODE", 1),
        new("NVDEC", "DECODE", 1),
        new("VIDEO", "ENGINE", 1),
        new("COPY", "DMA TRANSFERS", 2),
        new("PCIe BUS", "INTERFACE", 2),
    ];

    private sealed record Engine(string Name, string Sub, int Group);

    private static float ReadEngine(Snapshot s, int i) => i switch
    {
        0 => s.Gpu3dLoad,
        1 => s.GpuMemCtrlLoad,
        2 => s.GpuEncodeLoad,
        3 => s.GpuDecodeLoad,
        4 => s.GpuVideoLoad,
        5 => s.GpuCopyLoad,
        _ => s.GpuBusLoad,
    };

    private static readonly SKColor Pale = Lerp(Gold, Text, 0.45f);

    private static SKColor GroupColor(int g) => g switch { 1 => Cool, 2 => Pale, _ => Gold };

    private readonly Lane _lane = new();

    // ---------------------------------------------------------------- state

    private sealed class Lane
    {
        public readonly AnimClock Clock = new();
        public readonly float[][] Eng = Enumerable.Range(0, 7).Select(_ => Empty()).ToArray();
        public readonly float[] Rx = Empty(), Tx = Empty();
        public readonly float[] Live = Enumerable.Repeat(float.NaN, 7).ToArray();
        public readonly float[] Active = new float[7];
        public readonly float[] Xs = new float[Cap + 1], Ys = new float[Cap + 1];
        public float LiveRx = float.NaN, LiveTx = float.NaN, Frac, Scale, PeakRx, PeakTx, PhaseRx, PhaseTx;
        public bool Encoding, Decoding, CopyBound, Saturated;
        private float _nextAt = float.NaN, _lastDraw;

        private static float[] Empty() => Enumerable.Repeat(float.NaN, Cap).ToArray();

        public void Update(Snapshot s)
        {
            Clock.Tick();
            float t = Clock.Time;
            if (float.IsNaN(_nextAt))
            {
                Backfill();
                Push(s);
                _nextAt = t + Period;
            }
            else if (t - _lastDraw > 3)
            {
                // Back after being off screen: leave a gap for the time we were not sampling.
                int missed = (int)Math.Min(Cap, (t - _lastDraw) / Period);
                for (int k = 0; k < missed; k++) Push(null);
                _nextAt = t + Period;
            }
            while (t >= _nextAt)
            {
                Push(s);
                _nextAt += Period;
            }
            _lastDraw = t;
            Frac = Math.Clamp(1 - (_nextAt - t) / Period, 0, 1);

            float k8 = 1 - MathF.Exp(-Clock.Dt * 8);
            for (int i = 0; i < 7; i++)
            {
                float v = ReadEngine(s, i);
                Live[i] = float.IsNaN(v) ? float.NaN : float.IsNaN(Live[i]) ? v : Live[i] + (v - Live[i]) * k8;
                float on = !float.IsNaN(v) && v >= 1 ? 1 : 0;
                Active[i] += (on - Active[i]) * (1 - MathF.Exp(-Clock.Dt * 4));
            }
            LiveRx = Ease(LiveRx, s.PcieRx, k8);
            LiveTx = Ease(LiveTx, s.PcieTx, k8);

            PeakRx = Peak(Rx, LiveRx);
            PeakTx = Peak(Tx, LiveTx);
            float target = Nice(Math.Max(PeakRx, PeakTx) * 1.1f, 10e6f);
            Scale = Scale <= 0 ? target : Scale + (target - Scale) * Math.Min(1, Clock.Dt * 4);
            PhaseRx += Clock.Dt * Speed(LiveRx);
            PhaseTx += Clock.Dt * Speed(LiveTx);

            // Status, with hysteresis so the chips don't flicker on a threshold.
            float enc = ReadEngine(s, 2), dec = ReadEngine(s, 3), copy = ReadEngine(s, 5), d3 = ReadEngine(s, 0), bus = ReadEngine(s, 6);
            Encoding = Hyst(Encoding, enc, 1.5f, 0.5f);
            Decoding = Hyst(Decoding, dec, 1.5f, 0.5f);
            // Copy-bound: the DMA engines are busy and doing at least about as much as the 3D engine.
            CopyBound = Hyst(CopyBound, copy, 50, 40) && copy >= Nz(d3) * 0.8f;
            float link = Math.Max(Nz(s.PcieRx), Nz(s.PcieTx)) / LinkBps * 100;
            Saturated = Hyst(Saturated, Math.Max(Nz(bus), link), 80, 70);
        }

        private static float Nz(float v) => float.IsNaN(v) ? 0 : v;

        private static bool Hyst(bool on, float v, float up, float down) =>
            !float.IsNaN(v) && (on ? v >= down : v >= up);

        private static float Ease(float cur, float v, float k) =>
            float.IsNaN(v) ? float.NaN : float.IsNaN(cur) ? v : cur + (v - cur) * k;

        private static float Peak(float[] a, float live)
        {
            float p = float.NaN;
            foreach (var v in a) if (!float.IsNaN(v) && (float.IsNaN(p) || v > p)) p = v;
            if (!float.IsNaN(live) && (float.IsNaN(p) || live > p)) p = live;
            return p;
        }

        /// <summary>Packet speed along the lane, lanes per second: a slow drift when idle, quick when busy.</summary>
        private static float Speed(float bps) => 0.06f + 0.7f * Activity(bps);

        private void Push(Snapshot? s)
        {
            for (int i = 0; i < 7; i++) Shift(Eng[i], s == null ? float.NaN : ReadEngine(s, i));
            Shift(Rx, s?.PcieRx ?? float.NaN);
            Shift(Tx, s?.PcieTx ?? float.NaN);
        }

        private static void Shift(float[] a, float v)
        {
            Array.Copy(a, 1, a, 0, a.Length - 1);
            a[^1] = v;
        }

        /// <summary>Under ROG20_DEMO the synthetic sensors have a past, so the preview shows full histories.</summary>
        private void Backfill()
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ROG20_DEMO"))) return;
            for (int k = Cap - 1; k >= 1; k--) Push(DemoData.Snapshot(-k * Period));
        }
    }

    /// <summary>0 at 100 KB/s or less, 1 at a saturated PCIe 5.0 x16 link (logarithmic).</summary>
    private static float Activity(float bps) =>
        float.IsNaN(bps) ? 0 : Math.Clamp(MathF.Log10(Math.Max(bps, 1) / 1e5f) / MathF.Log10(LinkBps / 1e5f), 0, 1);

    private static float Nice(float v, float min)
    {
        v = Math.Max(float.IsNaN(v) ? 0 : v, min);
        float mag = MathF.Pow(10, MathF.Floor(MathF.Log10(v)));
        float m = v / mag;
        return (m <= 1.0001f ? 1 : m <= 2 ? 2 : m <= 5 ? 5 : 10) * mag;
    }

    private static string ScaleText(float bps) =>
        bps >= 1e9f ? $"{bps / 1e9f:0.#} GB/s" : bps >= 1e6f ? $"{bps / 1e6f:0.#} MB/s" : $"{bps / 1e3f:0.#} KB/s";

    private static float Fr(float v) => v - MathF.Floor(v);

    // ---------------------------------------------------------------- layout

    public void DrawGpu(SKCanvas c, DashboardState st)
    {
        var s = st.Now;
        var L = _lane;
        L.Update(s);
        Background(c, W, Panels.H);

        Header(c, L);

        var left = new SKRect(48, 140, 1300, 1040);
        Card(c, left);
        EngineRows(c, L, left);

        var right = new SKRect(1332, 140, 2192, 1040);
        Pcie(c, L, s, right);
    }

    private static void Header(SKCanvas c, Lane L)
    {
        float w = Label(c, "ENGINES", 60, 100, 68, Gold, bold: true);
        Label(c, "RTX 5090  ·  LAST MINUTE", 60 + w + 36, 100, 46, Dim);

        // Chips, right to left.
        float x = W - 60;
        bool any = false;
        if (L.Saturated) { x = Chip(c, "BUS SATURATED", x, Hot) - 20; any = true; }
        if (L.CopyBound) { x = Chip(c, "COPY-BOUND", x, Pale) - 20; any = true; }
        if (L.Decoding) { x = Chip(c, "DECODING", x, Cool) - 20; any = true; }
        if (L.Encoding) { x = Chip(c, "ENCODING", x, Cool, live: true, t: L.Clock.Time) - 20; any = true; }
        if (!any) Chip(c, float.IsNaN(L.Live[0]) ? "NO DATA" : L.Live[0] >= 20 ? "RENDERING" : "IDLE", x, Dim);
    }

    /// <summary>A rounded outline pill ending at <paramref name="right"/>; returns its left edge.</summary>
    private static float Chip(SKCanvas c, string text, float right, SKColor color, bool live = false, float t = 0)
    {
        const float size = 46, padX = 30, top = 50, bottom = 118;
        float tw = Label(c, text, -10000, -10000, size, color, bold: true); // measure (drawn off canvas)
        float dotW = live ? 34 : 0;
        float l = right - tw - padX * 2 - dotW;
        var r = new SKRect(l, top, right, bottom);
        using var fill = new SKPaint { Color = color.WithAlpha(live ? (byte)(28 + 22 * (0.5f + 0.5f * MathF.Sin(t * 3))) : (byte)24), IsAntialias = true };
        using var edge = new SKPaint { Color = color.WithAlpha(200), IsStroke = true, StrokeWidth = 4, IsAntialias = true };
        c.DrawRoundRect(r, 34, 34, fill);
        c.DrawRoundRect(r, 34, 34, edge);
        if (live)
        {
            // Recording-light dot that breathes.
            using var dot = new SKPaint { Color = color.WithAlpha((byte)(150 + 105 * (0.5f + 0.5f * MathF.Sin(t * 3)))), IsAntialias = true };
            c.DrawCircle(l + padX + 10, (top + bottom) / 2, 12, dot);
        }
        Label(c, text, l + padX + dotW, 101, size, color, bold: true);
        return l;
    }

    // ---------------------------------------------------------------- engine rows

    private const float RowH = 114, GroupGap = 20;

    private static void EngineRows(SKCanvas c, Lane L, SKRect card)
    {
        float y = card.Top + 30;
        int lastGroup = 0;
        const float sparkL = 490, sparkR = 1036, meterL = 1062, meterR = 1086, valueR = 1258;

        using var div = new SKPaint { Color = CardEdge, StrokeWidth = 4, IsAntialias = true };
        for (int i = 0; i < Engines.Length; i++)
        {
            var e = Engines[i];
            if (e.Group != lastGroup)
            {
                c.DrawLine(card.Left + 36, y + GroupGap / 2 - 2, card.Right - 36, y + GroupGap / 2 - 2, div);
                y += GroupGap;
                lastGroup = e.Group;
            }
            float live = L.Live[i], act = L.Active[i];
            var col = GroupColor(e.Group);
            var shown = Lerp(Lerp(GoldDim, Dim, 0.4f), col, act);

            // Accent pill: lit while the engine is doing anything.
            using (var pill = new SKPaint { Color = Lerp(Track, col, act), IsAntialias = true })
                c.DrawRoundRect(new SKRect(card.Left + 36, y + 20, card.Left + 46, y + 94), 5, 5, pill);

            Label(c, e.Name, card.Left + 72, y + 56, 56, Lerp(Dim, Text, act), bold: true);
            Label(c, e.Sub, card.Left + 72, y + 104, 44, Dim);

            var spark = new SKRect(sparkL, y + 14, sparkR, y + RowH - 12);
            Spark(c, L, L.Eng[i], live, spark, shown, act);

            // Linear meter: the honest 0-100 next to the (square-root) history.
            var meter = new SKRect(meterL, spark.Top, meterR, spark.Bottom);
            using (var track = new SKPaint { Color = Track, IsAntialias = true })
                c.DrawRoundRect(meter, 8, 8, track);
            if (!float.IsNaN(live) && live > 0.3f)
            {
                float h = Math.Max(16, meter.Height * Math.Clamp(live / 100f, 0, 1));
                using var fill = new SKPaint { Color = live >= 90 ? Hot : shown, IsAntialias = true };
                c.DrawRoundRect(new SKRect(meter.Left, meter.Bottom - h, meter.Right, meter.Bottom), 8, 8, fill);
            }

            var vColor = float.IsNaN(live) ? Dim : live >= 90 ? Hot : Lerp(Dim, Text, act);
            float uw = Label(c, "%", valueR, y + 84, 44, Dim, SKTextAlign.Right);
            Label(c, Pct(live), valueR - uw - 6, y + 84, 84, vColor, SKTextAlign.Right, bold: true);
            y += RowH;
        }
    }

    private static string Pct(float v) => float.IsNaN(v) ? "--" : v < 9.95f ? v.ToString("0.0") : MathF.Round(v).ToString("0");

    /// <summary>
    /// The newest minute of one engine, newest at the right edge and scrolling smoothly left. Square-root scale, so a
    /// 3 % encoder still shows its rhythm while 100 % reaches the top; a dashed line marks 50 %.
    /// </summary>
    private static void Spark(SKCanvas c, Lane L, float[] hist, float live, SKRect r, SKColor color, float act)
    {
        int n = RowSamples, off = Cap - n;
        float dx = r.Width / n;
        using (var grid = new SKPaint { Color = Track, StrokeWidth = 4, IsAntialias = true, PathEffect = SKPathEffect.CreateDash([14, 14], 0) })
        {
            float y50 = r.Bottom - MathF.Sqrt(0.5f) * r.Height;
            c.DrawLine(r.Left, y50, r.Right, y50, grid);
        }
        using (var axis = new SKPaint { Color = Track, StrokeWidth = 4, IsAntialias = true })
            c.DrawLine(r.Left, r.Bottom, r.Right, r.Bottom, axis);

        // Sample j (0 = oldest of the window) is (n-1-j)+Frac periods old; index n is the live head.
        int first = -1;
        for (int j = 0; j <= n; j++)
        {
            float v = j == n ? live : hist[off + j];
            L.Xs[j] = j == n ? r.Right : r.Right - (n - 1 - j + L.Frac) * dx - dx * 0;
            L.Ys[j] = float.IsNaN(v) ? float.NaN : r.Bottom - MathF.Sqrt(Math.Clamp(v / 100f, 0, 1)) * r.Height;
            if (first < 0 && !float.IsNaN(L.Ys[j])) first = j;
        }
        if (first < 0 || first >= n) return;

        c.Save();
        c.ClipRect(new SKRect(r.Left, r.Top - 10, r.Right + 10, r.Bottom + 4));
        using var edgeB = new SKPathBuilder();
        using var fillB = new SKPathBuilder();
        fillB.MoveTo(Math.Max(r.Left, L.Xs[first]), r.Bottom);
        bool started = false;
        for (int j = first; j <= n; j++)
        {
            float x = Math.Max(r.Left, L.Xs[j]);
            float y = float.IsNaN(L.Ys[j]) ? r.Bottom : L.Ys[j];
            if (!started) { edgeB.MoveTo(x, y); started = true; } else edgeB.LineTo(x, y);
            fillB.LineTo(x, y);
        }
        fillB.LineTo(r.Right, r.Bottom);
        fillB.Close();
        using var area = fillB.Detach();
        using var line = edgeB.Detach();
        using var pFill = new SKPaint
        {
            IsAntialias = true,
            Shader = SKShader.CreateLinearGradient(new SKPoint(0, r.Top), new SKPoint(0, r.Bottom),
                [color.WithAlpha((byte)(60 + 70 * act)), color.WithAlpha(8)], SKShaderTileMode.Clamp),
        };
        using var pLine = new SKPaint
        {
            Color = color, IsStroke = true, StrokeWidth = 5, IsAntialias = true,
            StrokeJoin = SKStrokeJoin.Round, StrokeCap = SKStrokeCap.Round,
        };
        c.DrawPath(area, pFill);
        c.DrawPath(line, pLine);
        c.Restore();

        // Older samples fade into the card so the eye lands on "now".
        float fadeW = r.Width * 0.3f;
        using var fade = new SKPaint
        {
            Shader = SKShader.CreateLinearGradient(new SKPoint(r.Left - 2, 0), new SKPoint(r.Left + fadeW, 0),
                [CardFill.WithAlpha(220), CardFill.WithAlpha(0)], SKShaderTileMode.Clamp),
        };
        c.DrawRect(new SKRect(r.Left - 2, r.Top - 10, r.Left + fadeW, r.Bottom + 4), fade);

        if (!float.IsNaN(L.Ys[n]))
        {
            using var dot = new SKPaint { Color = Lerp(color, Text, 0.35f * act), IsAntialias = true };
            c.DrawCircle(r.Right, L.Ys[n], 9, dot);
        }
    }

    // ---------------------------------------------------------------- PCIe

    private static void Pcie(SKCanvas c, Lane L, Snapshot s, SKRect r)
    {
        Card(c, r, "PCIe 5.0 ×16");
        float link = Math.Max(float.IsNaN(L.LiveRx) ? 0 : L.LiveRx, float.IsNaN(L.LiveTx) ? 0 : L.LiveTx) / LinkBps * 100;
        bool none = float.IsNaN(L.LiveRx) && float.IsNaN(L.LiveTx);
        float lw = Label(c, "OF LINK", r.Right - 40, r.Top + 88, 44, Dim, SKTextAlign.Right);
        Label(c, none ? "--%" : (link < 9.95f ? link.ToString("0.0") : link.ToString("0")) + "%", r.Right - 40 - lw - 16, r.Top + 88, 56,
            link >= 80 ? Hot : Text, SKTextAlign.Right, bold: true);

        // Endpoints and the two lanes between them.
        float laneL = r.Left + 196, laneR = r.Right - 170, rxY = r.Top + 166, txY = r.Top + 252, laneH = 54;
        float midY = (rxY + txY) / 2;
        Label(c, "HOST", r.Left + 40, midY + 20, 56, Text, bold: true);
        Label(c, "GPU", r.Right - 40, midY + 20, 56, Gold, SKTextAlign.Right, bold: true);
        using (var pin = new SKPaint { Color = GoldDim, IsAntialias = true })
        {
            c.DrawRoundRect(new SKRect(laneL - 30, rxY - laneH / 2 - 10, laneL - 20, txY + laneH / 2 + 10), 5, 5, pin);
            c.DrawRoundRect(new SKRect(laneR + 20, rxY - laneH / 2 - 10, laneR + 30, txY + laneH / 2 + 10), 5, 5, pin);
        }
        Flow(c, laneL, laneR, rxY, laneH, L.LiveRx, L.PhaseRx, true, Cool);
        Flow(c, laneL, laneR, txY, laneH, L.LiveTx, L.PhaseTx, false, Gold);

        // Live rates.
        float colL = r.Left + 40, colR = r.Left + 450;
        Rate(c, "TO GPU", L.LiveRx, L.PeakRx, colL, r.Top + 352, Cool, true);
        Rate(c, "TO HOST", L.LiveTx, L.PeakTx, colR, r.Top + 352, Gold, false);

        // Shared two-minute mirrored history: to GPU above the line, to host below.
        float cTop = r.Top + 636, cBot = r.Bottom - 34, cMid = (cTop + cBot) / 2;
        Label(c, "LAST 2 MIN", r.Left + 40, r.Top + 608, 44, Dim);
        Label(c, "FULL SCALE " + ScaleText(L.Scale), r.Right - 40, r.Top + 608, 44, Dim, SKTextAlign.Right);
        Mirror(c, L, new SKRect(r.Left + 40, cTop, r.Right - 40, cBot), cMid);
    }

    private static void Rate(SKCanvas c, string title, float live, float peak, float x, float y, SKColor color, bool toGpu)
    {
        Arrow(c, x + 18, y - 18, 18, toGpu, color);
        Label(c, title, x + 52, y, 48, color, bold: true);
        var (num, unit) = Gfx.Rate(live);
        Value(c, num, unit, x - 4, y + 108, 116, Text);
        var (pn, pu) = Gfx.Rate(peak);
        float pw = Label(c, "PEAK", x, y + 160, 44, Dim);
        Label(c, $"{pn} {pu}", x + pw + 16, y + 160, 44, Text);
    }

    /// <summary>Right-pointing (to GPU) or left-pointing (to host) triangle.</summary>
    private static void Arrow(SKCanvas c, float cx, float cy, float r, bool right, SKColor color)
    {
        using var pb = new SKPathBuilder();
        float d = right ? 1 : -1;
        pb.MoveTo(cx - r * 0.7f * d, cy - r);
        pb.LineTo(cx + r * 0.9f * d, cy);
        pb.LineTo(cx - r * 0.7f * d, cy + r);
        pb.Close();
        using var path = pb.Detach();
        using var p = new SKPaint { Color = color, IsAntialias = true };
        c.DrawPath(path, p);
    }

    /// <summary>
    /// One direction of the link: a rounded lane with packets streaming toward the destination, more, brighter and
    /// faster the busier it is, and a chevron at the receiving end.
    /// </summary>
    private static void Flow(SKCanvas c, float l, float r, float cy, float h, float bps, float phase, bool toRight, SKColor color)
    {
        var lane = new SKRect(l, cy - h / 2, r, cy + h / 2);
        using (var track = new SKPaint { Color = Track, IsAntialias = true })
            c.DrawRoundRect(lane, h / 2, h / 2, track);

        float act = Activity(bps);
        if (float.IsNaN(bps)) return;
        const int count = 9;
        float len = r - l, pw = 30 + 50 * act, ph = h - 26;
        c.Save();
        c.ClipRoundRect(new SKRoundRect(lane, h / 2, h / 2), antialias: true);
        c.ClipRect(toRight ? new SKRect(l, lane.Top, r - 52, lane.Bottom) : new SKRect(l + 52, lane.Top, r, lane.Bottom));
        using var p = new SKPaint { IsAntialias = true };
        for (int k = 0; k < count; k++)
        {
            // Visible packets grow with activity; even an idle link keeps a couple drifting.
            float vis = Math.Clamp(act * count + 2 - k, 0, 1);
            if (vis <= 0) continue;
            float u = Fr(phase + k / (float)count);
            float x = toRight ? l + u * (len + pw) - pw : r - u * (len + pw);
            float a = vis * MathF.Sin(Math.Clamp(u, 0, 1) * MathF.PI) * (0.45f + 0.55f * act);
            float toEnd = toRight ? (r - 52) - (x + pw) : x - (l + 52);
            a *= Math.Clamp((toEnd + pw * 0.6f) / 90f, 0, 1); // dissolve into the chevron rather than being cut
            p.Color = Lerp(color, Text, 0.3f * act).WithAlpha((byte)(255 * Math.Clamp(a, 0, 1)));
            c.DrawRoundRect(new SKRect(x, cy - ph / 2, x + pw, cy + ph / 2), ph / 2, ph / 2, p);
        }
        c.Restore();

        // Chevron just past the destination end.
        using var chev = new SKPaint
        {
            Color = color.WithAlpha((byte)(110 + 145 * act)), IsStroke = true, StrokeWidth = 6, IsAntialias = true,
            StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round,
        };
        float ex = toRight ? r - 22 : l + 22, d = toRight ? 1 : -1, s = 12;
        using var pb = new SKPathBuilder();
        pb.MoveTo(ex - s * d, cy - s * 1.4f);
        pb.LineTo(ex + s * 0.4f * d, cy);
        pb.LineTo(ex - s * d, cy + s * 1.4f);
        using var path = pb.Detach();
        c.DrawPath(path, chev);
    }

    private static void Mirror(SKCanvas c, Lane L, SKRect r, float mid)
    {
        using (var grid = new SKPaint { Color = Track, StrokeWidth = 4, IsAntialias = true, PathEffect = SKPathEffect.CreateDash([14, 14], 0) })
        {
            c.DrawLine(r.Left, r.Top, r.Right, r.Top, grid);
            c.DrawLine(r.Left, r.Bottom, r.Right, r.Bottom, grid);
        }
        Half(c, L, L.Rx, L.LiveRx, r, mid, r.Top, Cool);
        Half(c, L, L.Tx, L.LiveTx, r, mid, r.Bottom, Gold);
        using var axis = new SKPaint { Color = GoldDim, StrokeWidth = 4, IsAntialias = true };
        c.DrawLine(r.Left, mid, r.Right, mid, axis);
        float dx = r.Width / Cap;
        for (int k = 1; k < 4; k++)
        {
            float x = r.Right - k * 60 * dx; // every 30 s
            c.DrawLine(x, mid - 12, x, mid + 12, axis);
        }
    }

    private static void Half(SKCanvas c, Lane L, float[] hist, float live, SKRect r, float baseY, float fullY, SKColor color)
    {
        float dx = r.Width / Cap;
        int first = -1;
        for (int j = 0; j <= Cap; j++)
        {
            float v = j == Cap ? live : hist[j];
            L.Xs[j] = j == Cap ? r.Right : r.Right - (Cap - 1 - j + L.Frac) * dx;
            L.Ys[j] = float.IsNaN(v) ? float.NaN : baseY + Math.Clamp(v / L.Scale, 0, 1) * (fullY - baseY);
            if (first < 0 && !float.IsNaN(L.Ys[j])) first = j;
        }
        if (first < 0 || first >= Cap) return;
        c.Save();
        c.ClipRect(new SKRect(r.Left, r.Top - 8, r.Right + 8, r.Bottom + 8));
        using var edgeB = new SKPathBuilder();
        using var fillB = new SKPathBuilder();
        fillB.MoveTo(Math.Max(r.Left, L.Xs[first]), baseY);
        bool started = false;
        for (int j = first; j <= Cap; j++)
        {
            float x = Math.Max(r.Left, L.Xs[j]), y = float.IsNaN(L.Ys[j]) ? baseY : L.Ys[j];
            if (!started) { edgeB.MoveTo(x, y); started = true; } else edgeB.LineTo(x, y);
            fillB.LineTo(x, y);
        }
        fillB.LineTo(r.Right, baseY);
        fillB.Close();
        using var area = fillB.Detach();
        using var line = edgeB.Detach();
        using var pFill = new SKPaint
        {
            IsAntialias = true,
            Shader = SKShader.CreateLinearGradient(new SKPoint(0, fullY), new SKPoint(0, baseY),
                [color.WithAlpha(140), color.WithAlpha(18)], SKShaderTileMode.Clamp),
        };
        using var pLine = new SKPaint
        {
            Color = color, IsStroke = true, StrokeWidth = 5, IsAntialias = true,
            StrokeJoin = SKStrokeJoin.Round, StrokeCap = SKStrokeCap.Round,
        };
        c.DrawPath(area, pFill);
        c.DrawPath(line, pLine);
        c.Restore();
        if (!float.IsNaN(L.Ys[Cap]))
        {
            using var dot = new SKPaint { Color = Lerp(color, Text, 0.4f), IsAntialias = true };
            c.DrawCircle(r.Right, L.Ys[Cap], 10, dot);
        }
    }
}
