using SkiaSharp;
using static Rog20Monitor.Gfx;

namespace Rog20Monitor;

/// <summary>
/// The Ryzen 9 9950X3D2 under the Ryujin cooler, seen from above: CCD1 on the top screen, CCD2 on the bottom (so
/// the gap between the screens falls between the dies), each with its 3D V-Cache layer glowing beneath it. Every
/// core is a tile that fills with its load (threads 2k and 2k+1 are core k, CCD1's first) and shows its power,
/// with a meter per SMT thread. The L3 strip through each die carries that CCD's temperature and core power. The
/// I/O die holds memory, DIMM temperatures and the uncore power, and the Infinity Fabric links to it pulse with
/// each CCD's load. Package temperature, power, clock and load sit beside CCD1.
/// </summary>
public sealed class RyzenScene : IScene
{
    private const int W = Panels.W, H = Panels.H;
    private const int CoresPerCcd = 8;

    public string Id => "ryzen";
    public string Name => "Ryzen";
    public string Description => "A top-down view of the 9950X3D2: both V-Cache CCDs core by core with load and power, the I/O die with memory, and live Infinity Fabric links.";
    public SceneTargets Targets => SceneTargets.Aio;
    public int Order => 76;

    // ---------------------------------------------------------------- geometry

    private static readonly SKRect Die1 = new(60, 60, 1300, 1000);
    private static readonly SKRect Die2 = new(60, H + 80, 1300, H + 1020);
    private static readonly SKRect PackageCard = new(1500, 60, 2180, 1000);
    private static readonly SKRect Iod = new(1500, H + 80, 2180, H + 1020);

    private const float DiePad = 40, TileGap = 24, BandH = 150;
    private const float VcacheShift = 20;

    /// <summary>Three parallel fabric traces per CCD (outer, middle, inner), nested so they never cross.</summary>
    private static readonly SKPath[] Link1 = MakeLinks(1), Link2 = MakeLinks(2);

    private static SKPath[] MakeLinks(int ccd)
    {
        var paths = new SKPath[3];
        for (int i = 0; i < 3; i++)
        {
            float o = (i - 1) * 26;
            using var pb = new SKPathBuilder();
            if (ccd == 1)
            {
                // Out of CCD1's L3 strip, down the gutter (across the screen gap) and into the I/O die's side.
                float y0 = BandMid(Die1) + o, x = 1400 - o, y1 = Iod.Top + 130 + o;
                pb.MoveTo(Die1.Right, y0);
                pb.LineTo(x, y0);
                pb.LineTo(x, y1);
                pb.LineTo(Iod.Left, y1);
            }
            else
            {
                float y = BandMid(Die2) + 40 + o;
                pb.MoveTo(Die2.Right, y);
                pb.LineTo(Iod.Left, y);
            }
            paths[i] = pb.Detach();
        }
        return paths;
    }

    private static float BandMid(SKRect die) => die.MidY;

    // ---------------------------------------------------------------- state (AIO only, one thread)

    private readonly AnimClock _clock = new();
    private float _flow1, _flow2;

    private static readonly string[] LevelKeys = Enumerable.Range(0, 16).Select(i => $"ryz.core{i}").ToArray();

    // ---------------------------------------------------------------- colour

    private static readonly SKColor[] Ramp = MakeRamp();

    /// <summary>Load 0..100: near-black at idle, dim gold, gold, then red when pinned (as on the Threads scene).</summary>
    private static SKColor[] MakeRamp()
    {
        var idle = new SKColor(0x2A, 0x26, 0x2E);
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

    private static readonly SKColor Silicon = new(0x0B, 0x0B, 0x11);
    private static readonly SKColor TileFill = new(0x13, 0x12, 0x19);
    private static readonly SKColor Cache = new(0x7A, 0x6C, 0xFF);

    // ---------------------------------------------------------------- data

    /// <summary>Logical threads per physical core (2 with SMT), from how many loads there are.</summary>
    private static int ThreadsPerCore(float[] loads) => loads.Length >= 32 ? 2 : 1;

    private static float ThreadLoad(float[] loads, int core, int t)
    {
        int i = core * ThreadsPerCore(loads) + t;
        return i < loads.Length ? loads[i] : float.NaN;
    }

    private static float CoreLoad(float[] loads, int core)
    {
        int tpc = ThreadsPerCore(loads);
        float sum = 0;
        int n = 0;
        for (int t = 0; t < tpc; t++)
        {
            float v = ThreadLoad(loads, core, t);
            if (float.IsNaN(v)) continue;
            sum += v;
            n++;
        }
        return n == 0 ? float.NaN : sum / n;
    }

    private static float At(float[] a, int i) => i < a.Length ? a[i] : float.NaN;

    private static float CcdSum(float[] a, int ccd)
    {
        if (a.Length < (ccd + 1) * CoresPerCcd) return float.NaN;
        float s = 0;
        for (int i = 0; i < CoresPerCcd; i++)
        {
            float v = a[ccd * CoresPerCcd + i];
            if (float.IsNaN(v)) return float.NaN;
            s += v;
        }
        return s;
    }

    private static float CcdLoad(float[] loads, int ccd)
    {
        float s = 0;
        int n = 0;
        for (int i = 0; i < CoresPerCcd; i++)
        {
            float v = CoreLoad(loads, ccd * CoresPerCcd + i);
            if (float.IsNaN(v)) continue;
            s += v;
            n++;
        }
        return n == 0 ? float.NaN : s / n;
    }

    private static float Nz(float v) => float.IsNaN(v) ? 0 : v;

    // ---------------------------------------------------------------- drawing

    public void DrawAio(SKCanvas c, DashboardState st)
    {
        var s = st.Now;
        _clock.Tick();
        float t = _clock.Time, dt = _clock.Dt;
        Background(c, W, H * 2);

        float l1 = CcdLoad(s.CoreLoads, 0), l2 = CcdLoad(s.CoreLoads, 1);
        _flow1 = (_flow1 + dt * (40 + 260 * Nz(l1) / 100)) % 10000;
        _flow2 = (_flow2 + dt * (40 + 260 * Nz(l2) / 100)) % 10000;

        // Busiest core across the package, marked on its tile.
        int busiest = -1;
        float best = -1;
        for (int k = 0; k < 2 * CoresPerCcd; k++)
        {
            float v = CoreLoad(s.CoreLoads, k);
            if (!float.IsNaN(v) && v > best) { best = v; busiest = k; }
        }

        Links(c, Link1, _flow1, l1);
        Links(c, Link2, _flow2, l2);
        Ccd(c, st, s, 0, Die1, t, busiest);
        Ccd(c, st, s, 1, Die2, t, busiest);
        Package(c, st, s, PackageCard);
        IoDie(c, st, s, Iod);
    }

    /// <summary>The fabric traces: a dim copper bed with bright packets running along it, faster with more load.</summary>
    private static void Links(SKCanvas c, SKPath[] paths, float flow, float load)
    {
        using var corner = SKPathEffect.CreateCorner(34);
        using var bed = new SKPaint
        {
            Color = GoldDim.WithAlpha(120), IsStroke = true, StrokeWidth = 8, IsAntialias = true,
            StrokeCap = SKStrokeCap.Round, PathEffect = corner,
        };
        foreach (var p in paths) c.DrawPath(p, bed);

        var col = LoadColor(Math.Max(Nz(load), 35));
        const float on = 34, off = 96;
        using var pulse = new SKPaint { Color = col, IsStroke = true, StrokeWidth = 8, IsAntialias = true, StrokeCap = SKStrokeCap.Round };
        for (int i = 0; i < paths.Length; i++)
        {
            // Middle trace carries data back the other way, and each trace is offset so the packets interleave.
            float ph = i == 1 ? flow * 0.8f + 40 : -flow - i * 40;
            ph = ((ph % (on + off)) + on + off) % (on + off);
            using var dash = SKPathEffect.CreateDash([on, off], ph);
            using var both = SKPathEffect.CreateCompose(dash, corner);
            pulse.PathEffect = both;
            c.DrawPath(paths[i], pulse);
        }

        // Contact pads where the traces meet the dies.
        using var pad = new SKPaint { Color = Gold.WithAlpha(200), IsAntialias = true };
        foreach (var p in paths)
        {
            var a = p.Points[0];
            var b = p.Points[^1];
            c.DrawRoundRect(new SKRect(a.X - 4, a.Y - 9, a.X + 14, a.Y + 9), 4, 4, pad);
            c.DrawRoundRect(new SKRect(b.X - 14, b.Y - 9, b.X + 4, b.Y + 9), 4, 4, pad);
        }
    }

    /// <summary>A die body: dark silicon, a faint lattice, a gold edge and a pin-1 notch.</summary>
    private static void DieBody(SKCanvas c, SKRect r, SKColor edge)
    {
        using var fill = new SKPaint { Color = Silicon, IsAntialias = true };
        c.DrawRoundRect(r, 18, 18, fill);
        using var grid = new SKPaint { Color = Gold.WithAlpha(9), StrokeWidth = 2 };
        for (float x = r.Left + 40; x < r.Right; x += 40) c.DrawLine(x, r.Top + 4, x, r.Bottom - 4, grid);
        for (float y = r.Top + 40; y < r.Bottom; y += 40) c.DrawLine(r.Left + 4, y, r.Right - 4, y, grid);
        using var stroke = new SKPaint { Color = edge, IsStroke = true, StrokeWidth = 4, IsAntialias = true };
        c.DrawRoundRect(r, 18, 18, stroke);
        using var notch = new SKPaint { Color = edge, IsAntialias = true };
        using var pb = new SKPathBuilder();
        pb.MoveTo(r.Left + 14, r.Top + 14);
        pb.LineTo(r.Left + 46, r.Top + 14);
        pb.LineTo(r.Left + 14, r.Top + 46);
        pb.Close();
        using var tri = pb.Detach();
        c.DrawPath(tri, notch);
    }

    private void Ccd(SKCanvas c, DashboardState st, Snapshot s, int ccd, SKRect die, float t, int busiest)
    {
        // 3D V-Cache: the stacked SRAM die, peeking out below-right and breathing softly.
        var vc = die;
        vc.Offset(VcacheShift, VcacheShift);
        float breathe = 0.5f + 0.5f * MathF.Sin(t * 1.3f + ccd * 1.7f);
        using (var glow = new SKPaint
               {
                   Color = Cache.WithAlpha((byte)(40 + 40 * breathe)), IsStroke = true, StrokeWidth = 18, IsAntialias = true,
                   MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 16),
               })
            c.DrawRoundRect(vc, 18, 18, glow);
        using (var layer = new SKPaint { Color = new SKColor(0x10, 0x0E, 0x1C), IsAntialias = true })
            c.DrawRoundRect(vc, 18, 18, layer);
        using (var vEdge = new SKPaint { Color = Cache.WithAlpha((byte)(90 + 60 * breathe)), IsStroke = true, StrokeWidth = 4, IsAntialias = true })
            c.DrawRoundRect(vc, 18, 18, vEdge);

        float temp = ccd == 0 ? s.Ccd1 : s.Ccd2;
        DieBody(c, die, Gold.WithAlpha(170));

        // Cores: four above the L3 strip, four below.
        float inner = die.Width - 2 * DiePad;
        float tileW = (inner - 3 * TileGap) / 4;
        float tileH = (die.Height - 2 * DiePad - BandH - 2 * TileGap) / 2;
        float bandTop = die.Top + DiePad + tileH + TileGap;
        for (int j = 0; j < CoresPerCcd; j++)
        {
            int row = j / 4, col = j % 4, core = ccd * CoresPerCcd + j;
            float x = die.Left + DiePad + col * (tileW + TileGap);
            float y = row == 0 ? die.Top + DiePad : bandTop + BandH + TileGap;
            Tile(c, st, s, core, new SKRect(x, y, x + tileW, y + tileH), core == busiest);
        }

        // L3 strip with the shared cache, the CCD's temperature and its core power.
        var band = new SKRect(die.Left + DiePad, bandTop, die.Right - DiePad, bandTop + BandH);
        L3Band(c, s, ccd, band, temp, t);
    }

    private static void L3Band(SKCanvas c, Snapshot s, int ccd, SKRect band, float temp, float t)
    {
        using (var fill = new SKPaint { Color = new SKColor(0x12, 0x10, 0x1E), IsAntialias = true })
            c.DrawRoundRect(band, 14, 14, fill);

        // A slow sheen sweeping along the cache, so the strip is never static.
        float sweep = ((t * 0.12f + ccd * 0.5f) % 1.4f - 0.2f) * band.Width + band.Left;
        using (var sheen = new SKPaint
               {
                   IsAntialias = true,
                   Shader = SKShader.CreateLinearGradient(new SKPoint(sweep - 260, 0), new SKPoint(sweep + 260, 0),
                       [Cache.WithAlpha(0), Cache.WithAlpha(46), Cache.WithAlpha(0)], SKShaderTileMode.Clamp),
               })
            c.DrawRoundRect(band, 14, 14, sheen);
        // SRAM banks: a row of faint cells.
        using (var cell = new SKPaint { Color = Cache.WithAlpha(22), IsAntialias = true })
            for (float x = band.Left + 20; x + 26 < band.Right - 10; x += 36)
            {
                c.DrawRect(new SKRect(x, band.Top + 14, x + 26, band.Top + 24), cell);
                c.DrawRect(new SKRect(x, band.Bottom - 24, x + 26, band.Bottom - 14), cell);
            }
        using (var edge = new SKPaint { Color = Cache.WithAlpha(110), IsStroke = true, StrokeWidth = 4, IsAntialias = true })
            c.DrawRoundRect(band, 14, 14, edge);

        float y = band.MidY + 26;
        float x0 = band.Left + 34;
        x0 += Label(c, ccd == 0 ? "CCD 1" : "CCD 2", x0, y, 76, Gold, bold: true) + 40;
        Label(c, "96 MB L3  ·  3D V-CACHE", x0, y - 6, 44, Cache.WithAlpha(230));

        float r = band.Right - 34;
        r -= Small(c, F0(temp), "°C", r, y, 76, TempColor(temp), SKTextAlign.Right) + 50;
        float pw = CcdSum(s.CorePowers, ccd);
        Small(c, F0(pw), "W", r, y, 76, Text, SKTextAlign.Right);
    }

    private static void Tile(SKCanvas c, DashboardState st, Snapshot s, int core, SKRect r, bool busiest)
    {
        float load = CoreLoad(s.CoreLoads, core);
        float lvl = st.Ease(LevelKeys[core], Nz(load) / 100f);
        var col = LoadColor(load);
        const float rad = 16;

        using var p = new SKPaint { IsAntialias = true, Color = TileFill };
        c.DrawRoundRect(r, rad, rad, p);

        // Load as a level filling the tile from the bottom.
        float top = r.Bottom - r.Height * Math.Clamp(lvl, 0, 1);
        if (lvl > 0.005f)
        {
            c.Save();
            using (var clip = new SKRoundRect(r, rad, rad)) c.ClipRoundRect(clip, antialias: true);
            p.Shader = SKShader.CreateLinearGradient(new SKPoint(0, top), new SKPoint(0, r.Bottom),
                [col.WithAlpha(120), col.WithAlpha(40)], SKShaderTileMode.Clamp);
            c.DrawRect(new SKRect(r.Left, top, r.Right, r.Bottom), p);
            p.Shader?.Dispose();
            p.Shader = null;
            p.Color = col;
            c.DrawRect(new SKRect(r.Left, top, r.Right, top + 5), p);
            c.Restore();
        }

        using var edge = new SKPaint
        {
            IsAntialias = true, IsStroke = true, StrokeWidth = 4,
            Color = load >= 60 ? col.WithAlpha(220) : CardEdge,
        };
        c.DrawRoundRect(r, rad, rad, edge);

        // SMT thread meters on the right edge.
        int tpc = ThreadsPerCore(s.CoreLoads);
        float mx = r.Right - 26 - (tpc - 1) * 20, mTop = r.Top + 34, mBot = r.Bottom - 34;
        for (int k = 0; k < tpc; k++)
        {
            float v = ThreadLoad(s.CoreLoads, core, k);
            var m = new SKRect(mx + k * 20 - 5, mTop, mx + k * 20 + 5, mBot);
            p.Color = Track;
            c.DrawRoundRect(m, 5, 5, p);
            if (!float.IsNaN(v) && v > 0.5f)
            {
                float h = Math.Max(10, m.Height * Math.Clamp(v / 100f, 0, 1));
                p.Color = LoadColor(Math.Max(v, 35));
                c.DrawRoundRect(new SKRect(m.Left, m.Bottom - h, m.Right, m.Bottom), 5, 5, p);
            }
        }

        float x = r.Left + 26;
        Label(c, $"CORE {core}", x, r.Top + 62, 44, busiest ? Gold : Dim, bold: busiest);
        Small(c, F0(load), "%", x, r.Top + r.Height * 0.62f, 104, Text);
        Small(c, F1(At(s.CorePowers, core)), "W", x, r.Bottom - 30, 60, Gold);
    }

    /// <summary>A number with its unit kept at 44 px (Gfx.Value would shrink the unit below that at these sizes).</summary>
    private static float Small(SKCanvas c, string number, string unit, float x, float y, float size, SKColor color,
        SKTextAlign align = SKTextAlign.Left)
    {
        if (align == SKTextAlign.Right)
        {
            float wu = Label(c, unit, x, y, 44, Dim, SKTextAlign.Right);
            return wu + 6 + Label(c, number, x - wu - 6, y, size, color, SKTextAlign.Right, bold: true);
        }
        float w = Label(c, number, x, y, size, color, bold: true);
        return w + 6 + Label(c, unit, x + w + 6, y, 44, Dim);
    }

    private static void Divider(SKCanvas c, float l, float r, float y)
    {
        using var p = new SKPaint { Color = CardEdge, StrokeWidth = 4, IsAntialias = true };
        c.DrawLine(l, y, r, y, p);
    }

    private static void Package(SKCanvas c, DashboardState st, Snapshot s, SKRect r)
    {
        Card(c, r);
        float l = r.Left + 50, rr = r.Right - 50;
        Label(c, "RYZEN 9", l, r.Top + 100, 56, Dim, bold: true);
        Label(c, "9950X3D2", l, r.Top + 220, 124, Gold, bold: true);
        Label(c, "16 CORES  ·  32 THREADS  ·  ZEN 5", l, r.Top + 290, 44, Dim);
        Divider(c, l, rr, r.Top + 330);

        Label(c, "PACKAGE", l, r.Top + 410, 44, Dim);
        Value(c, F0(s.CpuTemp), "°C", l, r.Top + 560, 160, TempColor(s.CpuTemp));
        Bar(c, new SKRect(l, r.Top + 592, rr, r.Top + 620), st.Ease("ryz.temp", (s.CpuTemp - 30) / 65f), TempColor(s.CpuTemp));

        Label(c, "POWER", l, r.Top + 690, 44, Dim);
        Small(c, F0(s.CpuPower), "W", l, r.Top + 790, 100, Text);
        Label(c, "CLOCK", rr, r.Top + 690, 44, Dim, SKTextAlign.Right);
        Small(c, float.IsNaN(s.CpuClock) ? "--" : (s.CpuClock / 1000f).ToString("0.00"), "GHz", rr, r.Top + 790, 100, Text, SKTextAlign.Right);

        Label(c, "LOAD", l, r.Top + 880, 44, Dim);
        Small(c, F0(s.CpuLoad), "%", rr, r.Top + 880, 60, Text, SKTextAlign.Right);
        Bar(c, new SKRect(l, r.Top + 904, rr, r.Top + 930), st.Ease("ryz.load", s.CpuLoad / 100f), LoadColor(Math.Max(Nz(s.CpuLoad), 35)));
    }

    private static void IoDie(SKCanvas c, DashboardState st, Snapshot s, SKRect r)
    {
        DieBody(c, r, Gold.WithAlpha(170));
        float l = r.Left + 50, rr = r.Right - 50;
        Label(c, "I/O DIE", l, r.Top + 100, 64, Gold, bold: true);
        Label(c, "DDR5", rr, r.Top + 100, 44, Dim, SKTextAlign.Right);

        // Memory controller block.
        var mc = new SKRect(r.Left + 30, r.Top + 140, r.Right - 30, r.Top + 560);
        using (var blk = new SKPaint { Color = TileFill, IsAntialias = true }) c.DrawRoundRect(mc, 14, 14, blk);
        using (var e = new SKPaint { Color = CardEdge, IsStroke = true, StrokeWidth = 4, IsAntialias = true }) c.DrawRoundRect(mc, 14, 14, e);

        Label(c, "MEMORY", l, mc.Top + 70, 44, Dim);
        Label(c, $"OF {F0(s.RamTotalGb)} GB", rr, mc.Top + 70, 44, Dim, SKTextAlign.Right);
        Value(c, F1(s.RamUsedGb), "GB", l, mc.Top + 200, 120, Text);
        float frac = s.RamUsedGb / s.RamTotalGb;
        Bar(c, new SKRect(l, mc.Top + 230, rr, mc.Top + 256), st.Ease("ryz.ram", frac), Cool);

        // DIMMs, by slot.
        var temps = s.DimmTemps;
        int n = temps.Length;
        if (n > 0)
        {
            float gap = 16, cw = (rr - l - gap * (n - 1)) / n;
            using var chip = new SKPaint { IsAntialias = true };
            for (int i = 0; i < n; i++)
            {
                var cr = new SKRect(l + i * (cw + gap), mc.Top + 290, l + i * (cw + gap) + cw, mc.Bottom - 30);
                chip.Color = GoldDim.WithAlpha(40);
                chip.Style = SKPaintStyle.Fill;
                c.DrawRoundRect(cr, 10, 10, chip);
                chip.Color = GoldDim;
                chip.Style = SKPaintStyle.Stroke;
                chip.StrokeWidth = 4;
                c.DrawRoundRect(cr, 10, 10, chip);
                Label(c, F0(temps[i]) + "°", cr.MidX, cr.MidY + 20, 56, Heat(temps[i], 25, 50, 75), SKTextAlign.Center, bold: true);
            }
        }
        else
        {
            Label(c, "DIMM MAX", l, mc.Bottom - 50, 44, Dim);
            Value(c, F0(s.DimmMax), "°C", rr, mc.Bottom - 50, 72, Heat(s.DimmMax, 30, 55, 75), SKTextAlign.Right);
        }

        // Uncore: what the package draws beyond its cores (SoC, fabric, memory controller).
        float cores = CcdSum(s.CorePowers, 0) + CcdSum(s.CorePowers, 1);
        float uncore = s.CpuPower - cores;
        if (uncore < 0) uncore = float.NaN; // the sensors disagree; "--" rather than an invented number
        Label(c, "INFINITY FABRIC  ·  SOC", l, r.Top + 660, 44, Dim);
        Small(c, F0(uncore), "W", l, r.Top + 800, 120, Gold);
        Label(c, "PACKAGE − CORES", rr, r.Top + 800, 44, Dim, SKTextAlign.Right);

        float share = s.CpuPower > 0 ? uncore / s.CpuPower : float.NaN;
        Bar(c, new SKRect(l, r.Top + 840, rr, r.Top + 866), st.Ease("ryz.uncore", share), GoldDim);
    }
}
