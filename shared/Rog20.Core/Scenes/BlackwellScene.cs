using SkiaSharp;
using static Rog20Monitor.Gfx;

namespace Rog20Monitor;

/// <summary>
/// A stylised die shot of the GB202 chip behind the RTX 5090, drawn as a live engineering diagram. Each block
/// lights up with the engine it stands for: the shader array (12 GPCs of 8 TPCs, 170 of the 192 SMs enabled
/// as on the 5090) with 3D load, the GDDR7 PHYs along the top and bottom edges and the L2 slices with the memory
/// controller, the PCIe 5.0 interface with its traffic each way, the copy engines, and the media engine's three
/// NVENC and two NVDEC units. The floorplan is an illustration, not a literal map of the silicon.
/// </summary>
public sealed class BlackwellScene : IScene
{
    private const int W = Panels.W, H = Panels.H;

    public string Id => "blackwell";
    public string Name => "Blackwell";
    public string Description => "A living GB202 die shot: the SM array, memory PHYs, PCIe 5.0 link, copy engines and NVENC/NVDEC blocks light up with their live load, beside core clock, voltage and temperature.";
    public SceneTargets Targets => SceneTargets.Gpu;
    public int Order => 72;

    // ---------------------------------------------------------------- floorplan (full-resolution pixels)
    private static readonly SKRect Die = new(40, 132, 1484, 1052);
    private const float PhyTop = 156, PhyH = 62, MidTop = 236, MidBottom = 948;
    private const float ColL = 64, ColLR = 420, ColR = 1144, ColRR = 1460;
    private const float ArrL = 440, ArrR = 1124;
    private static readonly SKRect L2 = new(ArrL, 546, ArrR, 638);
    private const int Gpcs = 12, GpcCols = 6, Tpcs = 8, Sms = Gpcs * Tpcs * 2, EnabledSms = 170;
    private const int PhysPerEdge = 8;      // 512-bit bus: sixteen 32-bit GDDR7 controllers, eight per edge

    private readonly record struct Sm(SKRect R, float Gate, float Phase, float Rate, bool Fused);

    private static readonly SKRect[] GpcRects = new SKRect[Gpcs];
    private static readonly Sm[] SmTiles = Layout();

    private static Sm[] Layout()
    {
        var rng = new Random(202);
        var fused = new HashSet<int>();
        while (fused.Count < Sms - EnabledSms) fused.Add(rng.Next(Sms));
        var tiles = new Sm[Sms];
        float gap = 12, gw = (ArrR - ArrL - gap * (GpcCols - 1)) / GpcCols;
        int k = 0;
        for (int g = 0; g < Gpcs; g++)
        {
            int col = g % GpcCols, row = g / GpcCols;
            float x = ArrL + col * (gw + gap);
            float top = row == 0 ? MidTop : L2.Bottom + 10, bottom = row == 0 ? L2.Top - 10 : MidBottom;
            GpcRects[g] = new SKRect(x, top, x + gw, bottom);
            // A raster strip on the side facing the L2, then eight TPC rows of two SMs.
            float y0 = row == 0 ? top + 10 : top + 30, y1 = row == 0 ? bottom - 30 : bottom - 10;
            float th = (y1 - y0) / Tpcs, sw = (gw - 20 - 6) / 2;
            for (int t = 0; t < Tpcs; t++)
                for (int s = 0; s < 2; s++, k++)
                {
                    float sx = x + 10 + s * (sw + 6), sy = y0 + t * th;
                    tiles[k] = new Sm(new SKRect(sx, sy + 2, sx + sw, sy + th - 3),
                        rng.NextSingle(), rng.NextSingle() * MathF.Tau, 1.5f + rng.NextSingle() * 3, fused.Contains(k));
                }
        }
        return tiles;
    }

    // ---------------------------------------------------------------- animation state (GPU panel only)
    private static readonly AnimClock Clock = new();
    private static float _wave, _rx, _tx, _copy, _enc, _dec;

    public void DrawGpu(SKCanvas c, DashboardState st)
    {
        var s = st.Now;
        Clock.Tick();
        float t = Clock.Time, dt = Clock.Dt;

        float load3d = float.IsNaN(s.Gpu3dLoad) ? s.GpuLoad : s.Gpu3dLoad;
        float sm = st.Ease("bw3d", load3d / 100f);
        float mem = st.Ease("bwMem", s.GpuMemCtrlLoad / 100f);
        float bus = st.Ease("bwBus", s.GpuBusLoad / 100f);
        float copy = st.Ease("bwCopy", s.GpuCopyLoad / 100f);
        float enc = st.Ease("bwEnc", s.GpuEncodeLoad / 100f);
        float dec = st.Ease("bwDec", s.GpuDecodeLoad / 100f);
        float vid = st.Ease("bwVid", s.GpuVideoLoad / 100f);
        float clk = Math.Clamp(float.IsNaN(s.GpuCoreClock) ? 0 : s.GpuCoreClock / 3000f, 0, 1);

        // The dispatch wave across the SM array runs at the core clock; the other engines at their load.
        _wave += dt * (0.6f + 2.4f * clk);
        _rx = (_rx + dt * (0.15f + 1.4f * RateFrac(s.PcieRx))) % 1f;
        _tx = (_tx + dt * (0.15f + 1.4f * RateFrac(s.PcieTx))) % 1f;
        _copy = (_copy + dt * (0.1f + 1.6f * MathF.Sqrt(copy))) % 1f;
        _enc += dt * (1 + 22 * MathF.Sqrt(enc));
        _dec += dt * (1 + 22 * MathF.Sqrt(dec));

        Background(c, W, H);
        float hw = Label(c, "BLACKWELL", 60, 98, 68, Gold, bold: true);
        Label(c, "GB202  ·  GEFORCE RTX 5090", 60 + hw + 36, 98, 46, Dim);
        Label(c, SceneClock.Now.ToString("HH:mm"), W - 60, 98, 68, Text, SKTextAlign.Right, bold: true);

        DrawDie(c, s, t);
        DrawArray(c, sm, t);
        DrawL2(c, mem, t);
        DrawPhys(c, mem, t);
        DrawMemory(c, s, mem);
        DrawPcie(c, s, bus);
        DrawCopy(c, s, copy);
        DrawMedia(c, s, vid, enc, dec);
        DrawReadout(c, st, s, load3d, sm);
    }

    // ---------------------------------------------------------------- the die
    private static void DrawDie(SKCanvas c, Snapshot s, float t)
    {
        using var p = new SKPaint { IsAntialias = true };
        // Silicon, warmed from the centre by the core temperature.
        p.Color = new SKColor(0x0B, 0x0B, 0x10);
        c.DrawRoundRect(Die, 22, 22, p);
        float heat = float.IsNaN(s.GpuTemp) ? 0 : Math.Clamp((s.GpuTemp - 30) / 60, 0, 1);
        var hc = Heat(s.GpuTemp, 35, 62, 88);
        var mid = new SKPoint((ArrL + ArrR) / 2, (MidTop + MidBottom) / 2);
        p.Shader = SKShader.CreateRadialGradient(mid, 700,
            [hc.WithAlpha((byte)(18 + 46 * heat)), hc.WithAlpha((byte)(6 + 14 * heat)), SKColors.Transparent],
            [0, 0.55f, 1], SKShaderTileMode.Clamp);
        c.DrawRoundRect(Die, 22, 22, p);
        p.Shader = null;

        // Seal ring and corner fiducials.
        p.IsStroke = true;
        p.StrokeWidth = 4;
        p.Color = GoldDim;
        c.DrawRoundRect(Die, 22, 22, p);
        p.Color = Track;
        var inner = new SKRect(Die.Left + 10, Die.Top + 10, Die.Right - 10, Die.Bottom - 10);
        c.DrawRoundRect(inner, 14, 14, p);
        p.Color = Gold.WithAlpha(150);
        p.StrokeWidth = 5;
        p.StrokeCap = SKStrokeCap.Round;
        float m = 26, l = 34;
        foreach (var (x, y, sx, sy) in new[] { (Die.Left + m, Die.Top + m, 1, 1), (Die.Right - m, Die.Top + m, -1, 1),
                     (Die.Left + m, Die.Bottom - m, 1, -1), (Die.Right - m, Die.Bottom - m, -1, -1) })
        {
            // Small L marks, tucked between the PHY band and the die edge.
            c.DrawLine(x, y - sy * 10, x + sx * l, y - sy * 10, p);
        }
    }

    /// <summary>Twelve GPCs of eight TPCs (two SMs each); 22 SMs are fused off as on the 5090.</summary>
    private static void DrawArray(SKCanvas c, float load, float t)
    {
        using var p = new SKPaint { IsAntialias = true };
        // Soft bloom behind the array that grows with load.
        var mid = new SKPoint((ArrL + ArrR) / 2, (MidTop + MidBottom) / 2);
        p.Shader = SKShader.CreateRadialGradient(mid, 520, [Gold.WithAlpha((byte)(10 + 40 * load)), SKColors.Transparent], SKShaderTileMode.Clamp);
        c.DrawRect(ArrL - 20, MidTop, ArrR - ArrL + 40, MidBottom - MidTop, p);
        p.Shader = null;

        // GPC outlines and raster strips.
        using var edge = new SKPaint { IsAntialias = true, IsStroke = true, StrokeWidth = 4, Color = Lerp(Track, GoldDim, 0.5f + 0.5f * load) };
        for (int g = 0; g < Gpcs; g++)
        {
            var r = GpcRects[g];
            c.DrawRoundRect(r, 10, 10, edge);
            bool top = g < GpcCols;
            var strip = top ? new SKRect(r.Left + 10, r.Bottom - 22, r.Right - 10, r.Bottom - 10)
                            : new SKRect(r.Left + 10, r.Top + 10, r.Right - 10, r.Top + 22);
            float pulse = 0.5f + 0.5f * MathF.Sin(_wave * 3 + g);
            p.Color = Lerp(Track, Gold, load * (0.55f + 0.45f * pulse));
            c.DrawRoundRect(strip, 4, 4, p);
        }

        // SMs: the share lit follows the 3D load; a dispatch wave sweeps across them at the core clock.
        foreach (var sm in SmTiles)
        {
            var r = sm.R;
            if (sm.Fused)
            {
                // Fused off: an empty outline rather than a dark hole, so it reads as disabled, not dead.
                p.Color = new SKColor(0x0B, 0x0B, 0x10);
                c.DrawRoundRect(r, 4, 4, p);
                p.IsStroke = true;
                p.StrokeWidth = 4;
                p.Color = Track;
                c.DrawRoundRect(new SKRect(r.Left + 2, r.Top + 2, r.Right - 2, r.Bottom - 2), 3, 3, p);
                p.IsStroke = false;
                continue;
            }
            float act = Math.Clamp((load * 1.08f - sm.Gate) * 7, 0, 1);
            float wave = 0.5f + 0.5f * MathF.Sin(_wave * 2.2f - r.MidX * 0.006f - r.MidY * 0.003f);
            float flick = 0.5f + 0.5f * MathF.Sin(t * sm.Rate + sm.Phase);
            float b = act * (0.35f + 0.4f * wave + 0.25f * flick);
            p.Color = b < 0.02f ? Track : Lerp(Lerp(Track, GoldDim, 0.6f), Gold, b);
            c.DrawRoundRect(r, 4, 4, p);
            if (b > 0.78f)
            {
                // The hottest SMs get a bright core.
                p.Color = new SKColor(0xFF, 0xE6, 0xA8, (byte)(255 * (b - 0.78f) / 0.22f));
                c.DrawRoundRect(new SKRect(r.Left + 6, r.Top + 6, r.Right - 6, r.Bottom - 6), 3, 3, p);
            }
        }
    }

    /// <summary>The L2 between the two rows of GPCs: slices shimmer with memory traffic, a crossbar runs through it.</summary>
    private static void DrawL2(SKCanvas c, float mem, float t)
    {
        using var p = new SKPaint { IsAntialias = true };
        p.Color = new SKColor(0x0E, 0x0E, 0x14);
        c.DrawRoundRect(L2, 10, 10, p);
        const int slices = 16;
        float sw = (L2.Width - 24 - (slices - 1) * 6) / slices;
        float vis = MathF.Sqrt(mem);
        for (int i = 0; i < slices; i++)
        {
            float x = L2.Left + 12 + i * (sw + 6);
            for (int row = 0; row < 2; row++)
            {
                float y = row == 0 ? L2.Top + 10 : L2.Bottom - 26;
                float b = vis * (0.4f + 0.6f * (0.5f + 0.5f * MathF.Sin(t * 3.1f + i * 1.7f + row * 2.3f)));
                p.Color = Lerp(Track, Cool, 0.85f * b);
                c.DrawRoundRect(new SKRect(x, y, x + sw, y + 16), 3, 3, p);
            }
        }
        // Crossbar: a line with packets running along it.
        float cy = L2.MidY;
        p.Color = Track;
        c.DrawRect(L2.Left + 12, cy - 3, L2.Width - 24, 6, p);
        Pill(c, "L2 CACHE  ·  96 MB", L2.MidX, cy, Cool);
    }

    /// <summary>Sixteen GDDR7 PHYs, eight on each long edge; their contacts light up with memory-controller load.</summary>
    private static void DrawPhys(SKCanvas c, float mem, float t)
    {
        using var p = new SKPaint { IsAntialias = true };
        float vis = MathF.Sqrt(mem), x0 = Die.Left + 24, span = Die.Width - 48;
        float pw = (span - (PhysPerEdge - 1) * 12) / PhysPerEdge;
        for (int edge = 0; edge < 2; edge++)
        {
            float y = edge == 0 ? PhyTop : Die.Bottom - 24 - PhyH;
            for (int i = 0; i < PhysPerEdge; i++)
            {
                float x = x0 + i * (pw + 12);
                var r = new SKRect(x, y, x + pw, y + PhyH);
                p.Color = new SKColor(0x10, 0x10, 0x17);
                c.DrawRoundRect(r, 8, 8, p);
                // Contacts: a travelling pulse along the edge, as bright as the controller is busy.
                const int fingers = 7;
                float fw = (pw - 24 - (fingers - 1) * 8) / fingers;
                for (int f = 0; f < fingers; f++)
                {
                    float phase = t * (2 + 5 * vis) - (i * fingers + f) * 0.28f + edge * 1.3f;
                    float b = vis * (0.45f + 0.55f * Math.Max(0, MathF.Sin(phase)));
                    p.Color = Lerp(Track, Gold, b);
                    float fx = x + 12 + f * (fw + 8);
                    c.DrawRoundRect(new SKRect(fx, y + 12, fx + fw, y + PhyH - 12), 3, 3, p);
                }
            }
        }
    }

    // ---------------------------------------------------------------- left column: memory, PCIe, copy
    private static readonly SKRect MemBlock = new(ColL, MidTop, ColLR, 466);
    private static readonly SKRect PcieBlock = new(ColL, 478, ColLR, 718);
    private static readonly SKRect CopyBlock = new(ColL, 730, ColLR, MidBottom);

    private static void DrawMemory(SKCanvas c, Snapshot s, float mem)
    {
        Block(c, MemBlock, "MEMORY", s.GpuMemCtrlLoad, mem);
        Label(c, "GDDR7  ·  512-BIT", MemBlock.Left + 24, MemBlock.Top + 120, 44, Dim);
        float used = s.VramUsedMb / 1024f, total = s.VramTotalMb / 1024f;
        Value(c, $"{F1(used)}/{F0(total)}", "GB", MemBlock.Left + 24, MemBlock.Top + 190, 60, Text);
        Bar(c, new SKRect(MemBlock.Left + 24, MemBlock.Top + 206, MemBlock.Right - 24, MemBlock.Top + 220),
            float.IsNaN(used / total) ? 0 : used / total, Cool);
    }

    private static void DrawPcie(SKCanvas c, Snapshot s, float bus)
    {
        Block(c, PcieBlock, "PCIe 5.0", s.GpuBusLoad, bus);
        Lane(c, PcieBlock, PcieBlock.Top + 130, "RX", s.PcieRx, _rx, true);
        Lane(c, PcieBlock, PcieBlock.Top + 206, "TX", s.PcieTx, _tx, false);
    }

    /// <summary>One direction of the link: chevrons flowing into (RX) or out of (TX) the die, then the rate.</summary>
    private static void Lane(SKCanvas c, SKRect blk, float y, string name, float bps, float phase, bool inbound)
    {
        float f = RateFrac(bps);
        Label(c, name, blk.Left + 24, y, 44, Dim, bold: true);
        float x0 = blk.Left + 86, x1 = x0 + 84;
        using var p = new SKPaint { IsAntialias = true, IsStroke = true, StrokeWidth = 6, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
        p.Color = Track;
        c.DrawLine(x0, y - 16, x1, y - 16, p);
        for (int k = 0; k < 3; k++)
        {
            float u = (phase + k / 3f) % 1f;
            float x = inbound ? x0 + u * (x1 - x0) : x1 - u * (x1 - x0);
            float fade = Math.Clamp(Math.Min(u, 1 - u) * 6, 0, 1);
            p.Color = (inbound ? Gold : Cool).WithAlpha((byte)((60 + 195 * f) * fade));
            float d = inbound ? 1 : -1;
            c.DrawLine(x - 10 * d, y - 30, x, y - 16, p);
            c.DrawLine(x, y - 16, x - 10 * d, y - 2, p);
        }
        var (v, u2) = Rate(bps);
        Value(c, v, u2, blk.Right - 24, y, 54, Text, SKTextAlign.Right);
    }

    private static void DrawCopy(SKCanvas c, Snapshot s, float copy)
    {
        Block(c, CopyBlock, "COPY", s.GpuCopyLoad, copy);
        Label(c, "DMA ENGINES", CopyBlock.Left + 24, CopyBlock.Top + 120, 44, Dim);
        // Two DMA lanes with blocks being moved along them.
        using var p = new SKPaint { IsAntialias = true };
        float vis = MathF.Sqrt(copy), x0 = CopyBlock.Left + 24, x1 = CopyBlock.Right - 24;
        for (int lane = 0; lane < 2; lane++)
        {
            float y = CopyBlock.Top + 150 + lane * 32;
            p.Color = Track;
            c.DrawRoundRect(new SKRect(x0, y, x1, y + 18), 9, 9, p);
            for (int k = 0; k < 4; k++)
            {
                float u = (_copy * (lane == 0 ? 1 : 0.8f) + k / 4f + lane * 0.125f) % 1f;
                float x = x0 + u * (x1 - x0 - 40);
                float fade = Math.Clamp(Math.Min(u, 1 - u) * 8, 0, 1);
                p.Color = Gold.WithAlpha((byte)(255 * vis * fade));
                c.DrawRoundRect(new SKRect(x, y, x + 40, y + 18), 9, 9, p);
            }
        }
    }

    // ---------------------------------------------------------------- right column: the media engine
    private static void DrawMedia(SKCanvas c, Snapshot s, float vid, float enc, float dec)
    {
        var box = new SKRect(ColR, MidTop, ColRR, MidBottom);
        using var p = new SKPaint { IsAntialias = true, IsStroke = true, StrokeWidth = 4, Color = Lerp(Track, GoldDim, 0.4f + 0.6f * MathF.Sqrt(vid)) };
        c.DrawRoundRect(box, 14, 14, p);
        Label(c, "MEDIA", box.Left + 24, box.Top + 58, 44, Gold, bold: true);
        Pct(c, s.GpuVideoLoad, box.Right - 24, box.Top + 58);
        Engines(c, new SKRect(box.Left + 14, box.Top + 82, box.Right - 14, box.Top + 392), "NVENC", "×3", 3, s.GpuEncodeLoad, enc, _enc, false);
        Engines(c, new SKRect(box.Left + 14, box.Top + 404, box.Right - 14, box.Bottom - 14), "NVDEC", "×2", 2, s.GpuDecodeLoad, dec, _dec, true);
    }

    /// <summary>A group of video engines; each shows a macroblock grid being worked through at the engine's pace.</summary>
    private static void Engines(SKCanvas c, SKRect r, string name, string count, int n, float pct, float frac, float scan, bool reverse)
    {
        float vis = MathF.Sqrt(Math.Clamp(frac, 0, 1));
        using var p = new SKPaint { IsAntialias = true };
        p.Color = Lerp(CardFill, GoldDim, 0.25f * vis).WithAlpha(230);
        c.DrawRoundRect(r, 12, 12, p);
        float w = Label(c, name, r.Left + 20, r.Top + 56, 44, Text, bold: true);
        Label(c, count, r.Left + 20 + w + 10, r.Top + 56, 44, Dim);
        Pct(c, pct, r.Right - 20, r.Top + 56);

        const int cols = 4, rows = 5, blocks = cols * rows;
        float gap = 12, cw = (r.Width - 40 - (n - 1) * gap) / n, top = r.Top + 82, ch = r.Bottom - 18 - top;
        float bw = (cw - 16 - (cols - 1) * 4) / cols, bh = (ch - 16 - (rows - 1) * 4) / rows;
        for (int e = 0; e < n; e++)
        {
            float x = r.Left + 20 + e * (cw + gap);
            p.Color = new SKColor(0x0A, 0x0A, 0x0F);
            c.DrawRoundRect(new SKRect(x, top, x + cw, top + ch), 8, 8, p);
            float head = (scan + e * 7.3f) % blocks;
            for (int b = 0; b < blocks; b++)
            {
                int j = reverse ? blocks - 1 - b : b;
                float age = (head - b + blocks) % blocks;
                float lit = vis * MathF.Exp(-age * 0.28f);
                p.Color = Lerp(Track, reverse ? Cool : Gold, Math.Clamp(lit, 0, 1));
                float bx = x + 8 + j % cols * (bw + 4), by = top + 8 + j / cols * (bh + 4);
                c.DrawRoundRect(new SKRect(bx, by, bx + bw, by + bh), 3, 3, p);
            }
        }
    }

    // ---------------------------------------------------------------- readout card
    private static void DrawReadout(SKCanvas c, DashboardState st, Snapshot s, float load3d, float sm)
    {
        var r = new SKRect(1516, 132, 2200, 1052);
        Card(c, r, "SHADER ARRAY");
        float x = r.Left + 52, right = r.Right - 48;
        Value(c, F0(load3d), "%", x, r.Top + 290, 200, Text);
        Label(c, $"3D  ·  {EnabledSms} SMs", right, r.Top + 290, 46, Dim, SKTextAlign.Right);
        Bar(c, new SKRect(x, r.Top + 320, right, r.Top + 352), sm, Gold);

        Row(c, x, right, r.Top + 456, "CORE CLOCK", F0(s.GpuCoreClock), "MHz", Text);
        Row(c, x, right, r.Top + 548, "VOLTAGE", float.IsNaN(s.GpuVoltage) ? "--" : s.GpuVoltage.ToString("0.000"), "V", Text);
        Row(c, x, right, r.Top + 640, "TEMPERATURE", F0(s.GpuTemp), "°C", Heat(s.GpuTemp, 35, 65, 85));
        Row(c, x, right, r.Top + 732, "BOARD POWER", F0(s.GpuPower), "W", Text);

        var graph = new SKRect(x, r.Top + 780, right, r.Bottom - 40);
        using var grid = new SKPaint { Color = Track, StrokeWidth = 4 };
        c.DrawLine(graph.Left, graph.Bottom, graph.Right, graph.Bottom, grid);
        c.DrawLine(graph.Left, graph.MidY, graph.Right, graph.MidY, grid);
        Spark(c, graph, st.GpuLoad.ToArray(), 100, Gold);
    }

    private static void Row(SKCanvas c, float x, float right, float y, string name, string value, string unit, SKColor color)
    {
        Label(c, name, x, y, 46, Dim);
        Value(c, value, unit, right, y, 76, color, SKTextAlign.Right);
    }

    // ---------------------------------------------------------------- shared pieces
    /// <summary>A functional block on the die: outline and wash brighten with its load; name and live % on top.</summary>
    private static void Block(SKCanvas c, SKRect r, string name, float pct, float frac)
    {
        float vis = MathF.Sqrt(Math.Clamp(frac, 0, 1));
        using var p = new SKPaint { IsAntialias = true };
        p.Color = Lerp(CardFill, GoldDim, 0.22f * vis).WithAlpha(235);
        c.DrawRoundRect(r, 14, 14, p);
        p.IsStroke = true;
        p.StrokeWidth = 4;
        p.Color = Lerp(Track, Gold, 0.25f + 0.6f * vis);
        c.DrawRoundRect(r, 14, 14, p);
        Label(c, name, r.Left + 24, r.Top + 58, 44, Gold, bold: true);
        Pct(c, pct, r.Right - 24, r.Top + 58);
    }

    private static void Pct(SKCanvas c, float pct, float right, float y) =>
        Value(c, F0(pct), "%", right, y, 56, Text, SKTextAlign.Right);

    /// <summary>Text on a dark rounded pill, for labels that sit on top of busy artwork.</summary>
    private static void Pill(SKCanvas c, string text, float cx, float cy, SKColor color)
    {
        using var p = new SKPaint { IsAntialias = true, Color = new SKColor(0x08, 0x08, 0x0C, 235) };
        // Label returns the drawn width; measure with a transparent draw so the bundled font is used.
        float tw = Label(c, text, cx, cy, 44, SKColors.Transparent, SKTextAlign.Center, bold: true);
        var r = new SKRect(cx - tw / 2 - 26, cy - 34, cx + tw / 2 + 26, cy + 34);
        c.DrawRoundRect(r, 34, 34, p);
        p.IsStroke = true;
        p.StrokeWidth = 4;
        p.Color = color.WithAlpha(150);
        c.DrawRoundRect(r, 34, 34, p);
        Label(c, text, cx, cy + 16, 44, color, SKTextAlign.Center, bold: true);
    }

    /// <summary>PCIe rate on a log scale: 10 KB/s = 0, 10 GB/s = 1.</summary>
    private static float RateFrac(float bps) =>
        float.IsNaN(bps) || bps <= 0 ? 0 : Math.Clamp((MathF.Log10(bps) - 4) / 6, 0, 1);
}
