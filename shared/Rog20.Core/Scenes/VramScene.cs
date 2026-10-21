using SkiaSharp;
using static Rog20Monitor.Gfx;

namespace Rog20Monitor;

/// <summary>
/// The RTX 5090's 32 GB of GDDR7 as a board plan: sixteen 2 GB packages routed to the GB202 die over a 512-bit
/// bus. Allocations are interleaved across every channel, so all sixteen packages fill together to the share of
/// VRAM in use, tinted by the memory-junction temperature. Data pulses run along the traces as fast and as dense
/// as the memory controller is busy. Beside it: used and free GB, the reported memory clock, controller load,
/// junction temperature with headroom, the rated peak bandwidth and two minutes of VRAM use.
/// </summary>
public sealed class VramScene : IScene
{
    private const int W = Panels.W, H = Panels.H;
    private const int Packages = 16, Slots = 6, HistoryLen = DashboardState.HistorySeconds;
    // GDDR7 on the RTX 5090: 28 Gbps per pin on a 512-bit bus = 1792 GB/s. A spec, not a measurement.
    private const float RatedGbps = 28, BusBits = 512, RatedGBs = RatedGbps * BusBits / 8;
    // Junction temperature the headroom is measured against (GDDR7 junction limit).
    private const float JunctionLimit = 105;

    public string Id => "vram";
    public string Name => "VRAM";
    public string Description => "The 5090's sixteen GDDR7 packages around the GPU die, filling as VRAM is used and tinted by memory temperature, with data pulses paced by the memory controller.";
    public SceneTargets Targets => SceneTargets.Gpu;
    public int Order => 73;

    // ---------------------------------------------------------------- board geometry (fixed, built once)
    private static readonly SKRect Board = new(48, 140, 1340, 800);
    private static readonly SKRect Die = new(504, 350, 884, 590);
    private const float Cx = 694, Cy = 470, Chamfer = 18;

    /// <summary>One memory package and the trace that feeds it from the die.</summary>
    private sealed class Lane
    {
        public required SKRect Chip;
        public required SKPoint Grow;      // unit vector: the direction the fill grows (away from the die)
        public required SKPoint[] Pts;     // trace, die end first
        public required float[] Cum;       // cumulative length at each point
        public required SKPath Path;
        public float Length => Cum[^1];
    }

    private static readonly Lane[] Lanes = BuildLanes();

    private static Lane[] BuildLanes()
    {
        var lanes = new List<Lane>(Packages);
        // Top and bottom rows: five packages each, mirrored about the die.
        for (int k = 0; k < 5; k++)
        {
            float cx = Cx + (k - 2) * 180, ax = Cx + (k - 2) * 80;
            float mid = k == 2 ? float.NaN : (k is 1 or 3 ? 300 : 325);
            foreach (bool top in new[] { true, false })
            {
                float Y(float y) => top ? y : 2 * Cy - y;
                var chip = top ? new SKRect(cx - 70, 170, cx + 70, 254) : new SKRect(cx - 70, Y(254), cx + 70, Y(170));
                SKPoint[] corners = float.IsNaN(mid)
                    ? [new(ax, Y(350)), new(cx, Y(254))]
                    : [new(ax, Y(350)), new(ax, Y(mid)), new(cx, Y(mid)), new(cx, Y(254))];
                lanes.Add(Make(chip, new SKPoint(0, top ? -1 : 1), corners));
            }
        }
        // Side columns: three packages each.
        for (int j = 0; j < 3; j++)
        {
            float cy = Cy + (j - 1) * 160, ay = Cy + (j - 1) * 70;
            foreach (bool left in new[] { true, false })
            {
                float X(float x) => left ? x : 2 * Cx - x;
                var chip = left ? new SKRect(108, cy - 70, 192, cy + 70) : new SKRect(X(192), cy - 70, X(108), cy + 70);
                SKPoint[] corners = j == 1
                    ? [new(X(504), ay), new(X(192), cy)]
                    : [new(X(504), ay), new(X(300), ay), new(X(300), cy), new(X(192), cy)];
                lanes.Add(Make(chip, new SKPoint(left ? -1 : 1, 0), corners));
            }
        }
        return [.. lanes];
    }

    /// <summary>An orthogonal route with its corners cut at 45°, PCB style.</summary>
    private static Lane Make(SKRect chip, SKPoint grow, SKPoint[] corners)
    {
        var pts = new List<SKPoint> { corners[0] };
        for (int i = 1; i < corners.Length - 1; i++)
        {
            SKPoint a = corners[i - 1], b = corners[i], n = corners[i + 1];
            float c1 = Math.Min(Chamfer, Dist(a, b) / 2), c2 = Math.Min(Chamfer, Dist(b, n) / 2);
            pts.Add(Toward(b, a, c1));
            pts.Add(Toward(b, n, c2));
        }
        pts.Add(corners[^1]);
        var cum = new float[pts.Count];
        for (int i = 1; i < pts.Count; i++) cum[i] = cum[i - 1] + Dist(pts[i - 1], pts[i]);
        var pb = new SKPathBuilder();
        pb.MoveTo(pts[0]);
        for (int i = 1; i < pts.Count; i++) pb.LineTo(pts[i]);
        return new Lane { Chip = chip, Grow = grow, Pts = [.. pts], Cum = cum, Path = pb.Detach() };

        static SKPoint Toward(SKPoint from, SKPoint to, float d)
        {
            float len = Dist(from, to);
            return len <= 0 ? from : new SKPoint(from.X + (to.X - from.X) / len * d, from.Y + (to.Y - from.Y) / len * d);
        }
    }

    private static float Dist(SKPoint a, SKPoint b) => MathF.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    private static SKPoint At(Lane l, float t)
    {
        float d = Math.Clamp(t, 0, 1) * l.Length;
        for (int i = 1; i < l.Pts.Length; i++)
        {
            if (d > l.Cum[i] && i < l.Pts.Length - 1) continue;
            float seg = l.Cum[i] - l.Cum[i - 1], u = seg <= 0 ? 0 : (d - l.Cum[i - 1]) / seg;
            return new SKPoint(l.Pts[i - 1].X + (l.Pts[i].X - l.Pts[i - 1].X) * u, l.Pts[i - 1].Y + (l.Pts[i].Y - l.Pts[i - 1].Y) * u);
        }
        return l.Pts[^1];
    }

    // Per-pulse layout: start offset along the trace and the load it needs to be visible (0..1 each).
    private static readonly (float Offset, float Gate)[,] Pulse = MakePulses();

    private static (float, float)[,] MakePulses()
    {
        var rng = new Random(73);
        var p = new (float, float)[Packages, Slots];
        for (int i = 0; i < Packages; i++)
            for (int k = 0; k < Slots; k++)
                p[i, k] = ((k + rng.NextSingle() * 0.7f) / Slots, k == 0 ? 0 : (k + rng.NextSingle()) / Slots);
        return p;
    }

    // ---------------------------------------------------------------- state (GPU panel only, one draw thread)
    private readonly AnimClock _clock = new();
    private float _travel;                         // pulse distance travelled, px
    private readonly float[] _hist = Enumerable.Repeat(float.NaN, HistoryLen).ToArray();
    private readonly float[] _histOut = new float[HistoryLen];
    private int _histNext, _histCount;
    private double _lastSample = double.NegativeInfinity;
    private readonly float[] _arrive = new float[Packages]; // per package: glow from pulses landing

    private void Sample(float usedGb)
    {
        if (_clock.Time - _lastSample < 1) return;
        _lastSample = _clock.Time;
        _hist[_histNext] = usedGb;
        _histNext = (_histNext + 1) % HistoryLen;
        if (_histCount < HistoryLen) _histCount++;
    }

    private float[] History()
    {
        for (int i = 0; i < HistoryLen; i++) _histOut[i] = _hist[(_histNext + i) % HistoryLen];
        return _histOut;
    }

    // ---------------------------------------------------------------- GPU panel
    public void DrawGpu(SKCanvas c, DashboardState st)
    {
        var s = st.Now;
        _clock.Tick();
        float usedGb = s.VramUsedMb / 1024f, totalGb = s.VramTotalMb / 1024f;
        bool hasUse = !float.IsNaN(usedGb) && !float.IsNaN(totalGb) && totalGb > 0;
        float frac = st.Ease("vram.fill", hasUse ? usedGb / totalGb : 0);
        float load = float.IsNaN(s.GpuMemCtrlLoad) ? 0 : Math.Clamp(s.GpuMemCtrlLoad / 100f, 0, 1);
        float loadE = st.Ease("vram.mc", load);
        var heat = Heat(s.GpuMemJunction, 40, 80, 100);
        if (!float.IsNaN(usedGb)) Sample(usedGb);

        // Pulses: speed and density follow the controller; a slow trickle when idle so the board never freezes.
        _travel += _clock.Dt * (90 + 1300 * loadE);

        Background(c, W, H);
        float hw = Label(c, "VRAM", 60, 100, 68, Gold, bold: true);
        Label(c, $"{F0(totalGb)} GB GDDR7  ·  {BusBits:0}-BIT  ·  {RatedGbps:0} Gbps / PIN  ·  16 × 2 GB", 60 + hw + 36, 100, 46, Dim);
        Label(c, SceneClock.Now.ToString("HH:mm"), W - 60, 100, 68, Text, SKTextAlign.Right, bold: true);

        BoardPlan(c, s, frac, loadE, heat);
        UsageCard(c, st, new SKRect(1372, 140, 2192, 460), usedGb, totalGb, hasUse);
        MemoryCard(c, new SKRect(1372, 480, 2192, 800), s, heat);
        HistoryCard(c, new SKRect(48, 832, 2192, 1048), totalGb, hasUse);
    }

    // ---------------------------------------------------------------- the board
    private void BoardPlan(SKCanvas c, Snapshot s, float frac, float load, SKColor heat)
    {
        Card(c, Board);

        // Traces: a dark copper bed with a thin gold core.
        using var bed = new SKPaint { Color = new SKColor(0x24, 0x1F, 0x16), IsStroke = true, StrokeWidth = 16, IsAntialias = true, StrokeJoin = SKStrokeJoin.Round, StrokeCap = SKStrokeCap.Round };
        using var core = new SKPaint { Color = GoldDim, IsStroke = true, StrokeWidth = 4, IsAntialias = true, StrokeJoin = SKStrokeJoin.Round };
        foreach (var l in Lanes) c.DrawPath(l.Path, bed);
        foreach (var l in Lanes) c.DrawPath(l.Path, core);

        // Pulses. Even slots are writes (die to package), odd slots reads (package to die).
        using var glow = new SKPaint { IsAntialias = true };
        using var dot = new SKPaint { IsAntialias = true };
        float visible = 0.12f + 0.88f * load;
        for (int i = 0; i < Lanes.Length; i++)
        {
            var l = Lanes[i];
            float arrive = 0;
            for (int k = 0; k < Slots; k++)
            {
                var (offset, gate) = Pulse[i, k];
                if (gate > visible) continue;
                float u = (_travel / l.Length * 0.35f + offset + i * 0.137f) % 1f;
                bool write = k % 2 == 0;
                float t = write ? u : 1 - u;
                // Fade in at the start and out at the end of each trip.
                float a = Math.Clamp(Math.Min(u, 1 - u) * 8, 0, 1);
                var p = At(l, t);
                glow.Color = (write ? Gold : Text).WithAlpha((byte)(60 * a));
                dot.Color = (write ? Gold : Text).WithAlpha((byte)(255 * a));
                c.DrawCircle(p, 17, glow);
                c.DrawCircle(p, 8, dot);
                if (write && u > 0.86f) arrive = Math.Max(arrive, (u - 0.86f) / 0.14f);
            }
            _arrive[i] = Math.Max(arrive, _arrive[i] * (1 - Math.Min(1, _clock.Dt * 5)));
        }

        // The die: dark silicon, a faint SM grid, a gold rim that breathes with the controller.
        using (var fill = new SKPaint { Color = new SKColor(0x0C, 0x0B, 0x10), IsAntialias = true })
            c.DrawRoundRect(Die, 18, 18, fill);
        using (var grid = new SKPaint { Color = Gold.WithAlpha(14), StrokeWidth = 4, IsAntialias = false })
        {
            for (float x = Die.Left + 38; x < Die.Right - 20; x += 38) c.DrawLine(x, Die.Top + 14, x, Die.Bottom - 14, grid);
            for (float y = Die.Top + 40; y < Die.Bottom - 20; y += 40) c.DrawLine(Die.Left + 14, y, Die.Right - 14, y, grid);
        }
        float breathe = 0.5f + 0.5f * MathF.Sin(_clock.Time * (1.5f + 5 * load));
        using (var rim = new SKPaint { Color = Lerp(GoldDim, Gold, 0.35f + 0.65f * load * breathe), IsStroke = true, StrokeWidth = 6, IsAntialias = true })
            c.DrawRoundRect(Die, 18, 18, rim);
        using (var shade = new SKPaint { Color = new SKColor(0x0C, 0x0B, 0x10).WithAlpha(200), IsAntialias = true })
            c.DrawRoundRect(new SKRect(Die.Left + 40, Die.Top + 22, Die.Right - 40, Die.Bottom - 22), 12, 12, shade);
        Label(c, "GB202", Cx, Die.Top + 66, 50, Gold, SKTextAlign.Center, bold: true);
        Value(c, F0(s.GpuMemCtrlLoad), "%", Cx, Die.Top + 160, 100, Text, SKTextAlign.Center);
        Label(c, "MEM CONTROLLER", Cx, Die.Bottom - 30, 44, Dim, SKTextAlign.Center);

        // Packages: every one fills to the share in use (allocations interleave across all channels).
        using var body = new SKPaint { Color = new SKColor(0x15, 0x14, 0x1B), IsAntialias = true };
        using var level = new SKPaint { IsAntialias = true };
        using var front = new SKPaint { IsAntialias = true };
        using var edge = new SKPaint { IsStroke = true, StrokeWidth = 4, IsAntialias = true };
        using var pin1 = new SKPaint { Color = Dim, IsAntialias = true };
        float f = Math.Clamp(frac, 0, 1);
        for (int i = 0; i < Lanes.Length; i++)
        {
            var l = Lanes[i];
            var r = l.Chip;
            c.DrawRoundRect(r, 10, 10, body);
            // The filled part grows from the die side outward.
            SKRect fr; SKPoint g0, g1;
            if (l.Grow.Y != 0)
            {
                float h = r.Height * f;
                fr = l.Grow.Y < 0 ? new SKRect(r.Left, r.Bottom - h, r.Right, r.Bottom) : new SKRect(r.Left, r.Top, r.Right, r.Top + h);
                g0 = new SKPoint(0, l.Grow.Y < 0 ? r.Bottom : r.Top);
                g1 = new SKPoint(0, l.Grow.Y < 0 ? fr.Top : fr.Bottom);
            }
            else
            {
                float w = r.Width * f;
                fr = l.Grow.X < 0 ? new SKRect(r.Right - w, r.Top, r.Right, r.Bottom) : new SKRect(r.Left, r.Top, r.Left + w, r.Bottom);
                g0 = new SKPoint(l.Grow.X < 0 ? r.Right : r.Left, 0);
                g1 = new SKPoint(l.Grow.X < 0 ? fr.Left : fr.Right, 0);
            }
            float lit = _arrive[i];
            if (f > 0.005f)
            {
                c.Save();
                c.ClipRoundRect(new SKRoundRect(r, 10, 10), antialias: true);
                level.Shader = SKShader.CreateLinearGradient(g0, g1, [heat.WithAlpha(110), heat.WithAlpha((byte)(190 + 50 * lit))], SKShaderTileMode.Clamp);
                c.DrawRect(fr, level);
                level.Shader?.Dispose();
                level.Shader = null;
                // The fill front: a bright line where the level stands.
                front.Color = Lerp(heat, Text, 0.25f + 0.5f * lit);
                if (l.Grow.Y != 0) c.DrawRect(new SKRect(r.Left, g1.Y - 3, r.Right, g1.Y + 3), front);
                else c.DrawRect(new SKRect(g1.X - 3, r.Top, g1.X + 3, r.Bottom), front);
                c.Restore();
            }
            edge.Color = Lerp(Lerp(CardEdge, heat, 0.45f), Text, 0.5f * lit);
            c.DrawRoundRect(r, 10, 10, edge);
            // Pin-1 mark in the corner away from the die.
            float px = l.Grow.X > 0 ? r.Right - 16 : r.Left + 16, py = l.Grow.Y > 0 ? r.Bottom - 16 : r.Top + 16;
            c.DrawCircle(px, py, 5, pin1);
        }
    }

    // ---------------------------------------------------------------- right column
    private static void UsageCard(SKCanvas c, DashboardState st, SKRect r, float usedGb, float totalGb, bool hasUse)
    {
        Card(c, r, "IN USE");
        float x = r.Left + 64, right = r.Right - 56;
        string pct = hasUse ? F0(100 * usedGb / totalGb) : "--";
        float tw = Label(c, F1(totalGb) + " GB", right, r.Top + 88, 50, Text, SKTextAlign.Right, bold: true);
        float ow = Label(c, "OF", right - tw - 16, r.Top + 88, 46, Dim, SKTextAlign.Right);
        Label(c, pct + "%", right - tw - ow - 40, r.Top + 88, 50, Gold, SKTextAlign.Right, bold: true);
        Value(c, F1(usedGb), "GB", x, r.Top + 236, 150, Text);
        float free = hasUse ? Math.Max(totalGb - usedGb, 0) : float.NaN;
        Label(c, "FREE", right, r.Top + 160, 46, Dim, SKTextAlign.Right);
        Value(c, F1(free), "GB", right, r.Top + 236, 72, Cool, SKTextAlign.Right);
        Bar(c, new SKRect(x, r.Top + 262, right, r.Top + 292), st.Ease("vram.bar", hasUse ? usedGb / totalGb : 0), Gold);
    }

    private static void MemoryCard(SKCanvas c, SKRect r, Snapshot s, SKColor heat)
    {
        Card(c, r);
        float x0 = r.Left + 64, x1 = r.Left + r.Width / 2 + 24;
        // Top row: speed. Bottom row: heat. The rated peak is the spec figure (28 Gbps x 512 bits / 8), not a measurement.
        Tile(c, x0, r.Top + 28, "MEM CLOCK", F0(s.GpuMemClock), "MHz", Text);
        Tile(c, x1, r.Top + 28, "RATED PEAK · SPEC", RatedGBs.ToString("#,0"), "GB/s", Text);
        Tile(c, x0, r.Top + 180, "JUNCTION", F0(s.GpuMemJunction), "°C", heat);
        float room = float.IsNaN(s.GpuMemJunction) ? float.NaN : JunctionLimit - s.GpuMemJunction;
        Tile(c, x1, r.Top + 180, $"HEADROOM TO {JunctionLimit:0}°", F0(room), "°C",
            float.IsNaN(room) ? Dim : room < 10 ? Hot : room < 25 ? Gold : Text);
        using var div = new SKPaint { Color = CardEdge, StrokeWidth = 4 };
        c.DrawLine(r.Left + 40, r.Top + 166, r.Right - 40, r.Top + 166, div);
    }

    /// <summary>A small label with a reading under it, starting at <paramref name="top"/>.</summary>
    private static void Tile(SKCanvas c, float x, float top, string label, string value, string unit, SKColor color)
    {
        Label(c, label, x, top + 44, 44, Dim);
        Value(c, value, unit, x, top + 120, 80, color);
    }

    // ---------------------------------------------------------------- history
    private void HistoryCard(SKCanvas c, SKRect r, float totalGb, bool hasUse)
    {
        Card(c, r);
        Label(c, "VRAM USED", 90, 905, 46, Gold, bold: true);
        Label(c, "LAST 2 MIN", 90, 962, 46, Dim);
        float max = hasUse ? totalGb : 32;
        Label(c, $"SCALE 0–{F0(max)} GB", 90, 1019, 44, Dim);
        var graph = new SKRect(470, 866, 1700, 1018);
        using (var grid = new SKPaint { Color = Track, StrokeWidth = 4 })
        {
            c.DrawLine(graph.Left, graph.Bottom, graph.Right, graph.Bottom, grid);
            c.DrawLine(graph.Left, graph.Top, graph.Right, graph.Top, grid);
            c.DrawLine(graph.Left, graph.MidY, graph.Right, graph.MidY, grid);
        }
        float hi = float.NaN, lo = float.NaN;
        if (_histCount >= 2)
        {
            var h = History();
            foreach (var v in h)
            {
                if (float.IsNaN(v)) continue;
                if (float.IsNaN(hi) || v > hi) hi = v;
                if (float.IsNaN(lo) || v < lo) lo = v;
            }
            Spark(c, graph, h, max, Gold);
        }
        else Label(c, "COLLECTING…", graph.MidX, graph.MidY + 16, 46, Dim, SKTextAlign.Center);

        using (var div = new SKPaint { Color = CardEdge, StrokeWidth = 4 })
            c.DrawLine(1750, 866, 1750, 1018, div);
        Label(c, "PEAK", 1800, 925, 46, Dim);
        Value(c, F1(hi), "GB", 2150, 925, 64, Text, SKTextAlign.Right);
        Label(c, "LOW", 1800, 1012, 46, Dim);
        Value(c, F1(lo), "GB", 2150, 1012, 64, Text, SKTextAlign.Right);
    }
}
