using SkiaSharp;
using static Rog20Monitor.Gfx;

namespace Rog20Monitor;

/// <summary>
/// A live per-core power instrument for the Ryzen 9 9950X3D2: each of the 16 physical cores is a column whose
/// height is the power the SMU reports for it, flanked by its two SMT threads' loads, with the core's voltage ID
/// traced underneath so it is plain to see voltage rise with the work. Energy rises through the power columns at
/// a pace set by their watts. CCD1's eight cores fill the top AIO screen and CCD2's the bottom, each beside a card:
/// package power split into cores and SoC/IO on top, and the two CCDs' power and temperature below. Threads are
/// assumed numbered by core (2k and 2k+1 on core k, CCD1 first), as Windows does.
/// </summary>
public sealed class CorePowerScene : IScene
{
    private const int W = Panels.W, H = Panels.H;
    private const int Cores = 16, PerCcd = 8;

    /// <summary>Smallest VID span the trace shows, V (the range follows the cores' VIDs, so small steps read).</summary>
    private const float VSpan = 0.20f;

    public string Id => "core-power";
    public string Name => "Core Power";
    public string Description => "Each of the 16 cores as a live column of SMU power with its two threads' loads and voltage ID, CCD1 on the top AIO screen and CCD2 below, with package power and CCD temperatures.";
    public SceneTargets Targets => SceneTargets.Aio;
    public int Order => 71;

    /// <summary>Animation state (AIO only, so one).</summary>
    private sealed class Motion
    {
        public readonly AnimClock Clock = new();
        public readonly float[] Power = new float[Cores], Vid = new float[Cores], Phase = new float[Cores];
        public readonly float[] Load = new float[Cores * 2];
        public float Scale = 15, VLo = 1.0f, VHi = 1.2f;
        public bool Primed;
    }

    private readonly Motion _m = new();

    // Reused path for the VID trace.
    private readonly SKPathBuilder _trace = new();

    // ---------------------------------------------------------------- data

    private static float At(float[] a, int i) => i < a.Length ? a[i] : float.NaN;

    private void Advance(Snapshot s)
    {
        var m = _m;
        m.Clock.Tick();
        float k = m.Primed ? 1 - MathF.Exp(-m.Clock.Dt * 8) : 1;
        float peak = 0;
        for (int i = 0; i < Cores; i++)
        {
            Ease(ref m.Power[i], At(s.CorePowers, i), k);
            Ease(ref m.Vid[i], At(s.CoreVids, i), k);
            Ease(ref m.Load[2 * i], At(s.CoreLoads, 2 * i), k);
            Ease(ref m.Load[2 * i + 1], At(s.CoreLoads, 2 * i + 1), k);
            float p = float.IsNaN(m.Power[i]) ? 0 : m.Power[i];
            peak = Math.Max(peak, p);
            // Energy rises through the column: faster with more watts.
            m.Phase[i] = (m.Phase[i] + m.Clock.Dt * (0.15f + p * 0.07f)) % 1f;
        }
        // Full scale follows the busiest core in 5 W steps (never below 10 W), so light loads still read.
        float target = Math.Max(10, MathF.Ceiling(peak * 1.12f / 5) * 5);
        float slow = m.Primed ? 1 - MathF.Exp(-m.Clock.Dt * 1.5f) : 1;
        m.Scale += (target - m.Scale) * slow;

        // VID trace range: all 16 cores' spread plus a margin, at least VSpan wide, shared by both CCDs.
        float lo = float.NaN, hi = float.NaN;
        foreach (var v in m.Vid)
        {
            if (float.IsNaN(v)) continue;
            lo = float.IsNaN(lo) ? v : Math.Min(lo, v);
            hi = float.IsNaN(hi) ? v : Math.Max(hi, v);
        }
        if (!float.IsNaN(lo))
        {
            float mid = (lo + hi) / 2, half = Math.Max(VSpan, (hi - lo) * 1.3f) / 2;
            m.VLo += (mid - half - m.VLo) * slow;
            m.VHi += (mid + half - m.VHi) * slow;
        }
        m.Primed = true;

        static void Ease(ref float cur, float target, float k)
        {
            if (float.IsNaN(target)) { cur = float.NaN; return; }
            cur = float.IsNaN(cur) ? target : cur + (target - cur) * k;
        }
    }

    private readonly record struct Ccd(float Watts, float AvgVid, float MaxVid, int TopCore, float TopWatts, float Load);

    private Ccd Sum(int first)
    {
        float w = 0, v = 0, vmax = float.NaN, top = float.NaN, ld = 0;
        int nw = 0, nv = 0, nl = 0, ti = -1;
        for (int i = first; i < first + PerCcd; i++)
        {
            float p = _m.Power[i], vid = _m.Vid[i];
            if (!float.IsNaN(p)) { w += p; nw++; if (ti < 0 || p > top) { top = p; ti = i; } }
            if (!float.IsNaN(vid)) { v += vid; nv++; vmax = float.IsNaN(vmax) ? vid : Math.Max(vmax, vid); }
            for (int t = 0; t < 2; t++)
            {
                float l = _m.Load[2 * i + t];
                if (!float.IsNaN(l)) { ld += l; nl++; }
            }
        }
        return new Ccd(nw > 0 ? w : float.NaN, nv > 0 ? v / nv : float.NaN, vmax, ti, top, nl > 0 ? ld / nl : float.NaN);
    }

    // ---------------------------------------------------------------- colour

    private static SKColor PowerColor(float f) =>
        f < 0.5f ? Lerp(GoldDim, Gold, f / 0.5f) : Lerp(Gold, Hot, Math.Clamp((f - 0.6f) / 0.4f, 0, 1));

    private static SKColor LoadColor(float v)
    {
        if (float.IsNaN(v)) return Track;
        float f = Math.Clamp(v / 100f, 0, 1);
        return f < 0.7f ? Lerp(GoldDim, Gold, f / 0.7f) : Lerp(Gold, Hot, (f - 0.7f) / 0.3f);
    }

    private static SKColor VidColor(float v) => Heat(v, 0.85f, 1.15f, 1.40f);

    private static SKColor TempColor(float t) => Heat(t, 40, 68, 90);

    private static string Watts(float w) => float.IsNaN(w) ? "--" : w < 10 ? w.ToString("0.0") : w.ToString("0");

    private static string Volts(float v) => float.IsNaN(v) ? "--" : v.ToString("0.00");

    // ---------------------------------------------------------------- layout

    public void DrawAio(SKCanvas c, DashboardState st)
    {
        var s = st.Now;
        Advance(s);
        var c1 = Sum(0);
        var c2 = Sum(PerCcd);
        int top = float.IsNaN(c2.TopWatts) || c1.TopWatts >= c2.TopWatts ? c1.TopCore : c2.TopCore;
        Background(c, W, H * 2);

        // Top screen: the package.
        PackageCard(c, st, s, c1, c2, top, new SKRect(40, 40, 640, 1040));
        CoresCard(c, "CCD 1", s.Ccd1, c1, 0, top, new SKRect(680, 40, 2200, 1040));

        // Bottom screen: the two CCDs side by side.
        const float b = H;
        CcdCard(c, st, s, c1, c2, new SKRect(40, b + 40, 640, b + 1040));
        CoresCard(c, "CCD 2", s.Ccd2, c2, PerCcd, top, new SKRect(680, b + 40, 2200, b + 1040));
    }

    private static void Divider(SKCanvas c, float l, float r, float y)
    {
        using var p = new SKPaint { Color = CardEdge, StrokeWidth = 4, IsAntialias = true };
        c.DrawLine(l, y, r, y, p);
    }

    /// <summary>Package power, split into the cores' share and everything else (SoC, IO die, fabric).</summary>
    private void PackageCard(SKCanvas c, DashboardState st, Snapshot s, Ccd c1, Ccd c2, int top, SKRect r)
    {
        Card(c, r, "PACKAGE");
        float l = r.Left + 60, rr = r.Right - 60;
        Value(c, F0(s.CpuPower), "W", l, r.Top + 340, 230, Text);

        float cores = float.IsNaN(c1.Watts) ? c2.Watts : float.IsNaN(c2.Watts) ? c1.Watts : c1.Watts + c2.Watts;
        // If the core sum exceeds the package reading the sensors disagree; show "--" rather than a false 0.
        float other = float.IsNaN(s.CpuPower) || float.IsNaN(cores) || cores > s.CpuPower ? float.NaN : s.CpuPower - cores;

        // Split bar: cores in gold, the rest dim; the whole bar is the package.
        var bar = new SKRect(l, r.Top + 386, rr, r.Top + 418);
        float pkgF = st.Ease("cp.pkg", s.CpuPower / 230f);
        Bar(c, bar, pkgF, GoldDim);
        if (!float.IsNaN(cores) && s.CpuPower > 0)
        {
            float coreF = st.Ease("cp.cores", Math.Clamp(cores / s.CpuPower, 0, 1)) * Math.Clamp(pkgF, 0, 1);
            float rad = bar.Height / 2;
            using var p = new SKPaint { Color = Gold, IsAntialias = true };
            if (coreF > 0) c.DrawRoundRect(new SKRect(bar.Left, bar.Top, bar.Left + Math.Max(bar.Height, bar.Width * coreF), bar.Bottom), rad, rad, p);
        }

        Label(c, "CORES", l, r.Top + 500, 44, Gold, bold: true);
        Value(c, F0(cores), "W", l, r.Top + 590, 96, Text);
        Label(c, "SOC + IO", rr, r.Top + 500, 44, Dim, SKTextAlign.Right, bold: true);
        Value(c, F0(other), "W", rr, r.Top + 590, 96, Dim, SKTextAlign.Right);

        Divider(c, l, rr, r.Top + 650);

        Label(c, "HUNGRIEST CORE", l, r.Top + 730, 44, Dim);
        var m = _m;
        if (top < 0)
        {
            Label(c, "--", l, r.Top + 830, 84, Text, bold: true);
        }
        else
        {
            Label(c, $"C{top}", l, r.Top + 830, 84, Gold, bold: true);
            Value(c, Watts(m.Power[top]), "W", rr, r.Top + 830, 84, Text, SKTextAlign.Right);
            float t0 = m.Load[2 * top], t1 = m.Load[2 * top + 1];
            Label(c, $"{Volts(m.Vid[top])} V", l, r.Top + 920, 48, VidColor(m.Vid[top]), bold: true);
            Value(c, F0(float.IsNaN(t0) ? t1 : float.IsNaN(t1) ? t0 : Math.Max(t0, t1)), "% THREAD", rr, r.Top + 920, 48, Text, SKTextAlign.Right);
        }
    }

    /// <summary>The two CCDs compared: power share bars and temperatures, plus the package temperature.</summary>
    private static void CcdCard(SKCanvas c, DashboardState st, Snapshot s, Ccd c1, Ccd c2, SKRect r)
    {
        Card(c, r, "CCDs");
        float l = r.Left + 60, rr = r.Right - 60;
        float max = Math.Max(Math.Max(c1.Watts, c2.Watts), 1);
        if (float.IsNaN(max)) max = 1;
        for (int k = 0; k < 2; k++)
        {
            var d = k == 0 ? c1 : c2;
            float temp = k == 0 ? s.Ccd1 : s.Ccd2, y = r.Top + 230 + k * 300;
            bool lead = !float.IsNaN(d.Watts) && d.Watts >= max - 0.05f;
            Label(c, k == 0 ? "CCD 1" : "CCD 2", l, y, 60, lead ? Gold : Text, bold: true);
            Value(c, F0(temp), "°C", rr, y, 60, TempColor(temp), SKTextAlign.Right);
            Value(c, Watts(d.Watts), "W", l, y + 120, 110, Text);
            Value(c, Volts(d.AvgVid), "V AVG", rr, y + 120, 56, VidColor(d.AvgVid), SKTextAlign.Right);
            Bar(c, new SKRect(l, y + 156, rr, y + 184), st.Ease($"cp.ccd{k}", d.Watts / 120f), lead ? Gold : GoldDim);
        }
        Divider(c, l, rr, r.Top + 810);
        Label(c, "PACKAGE", l, r.Top + 920, 48, Dim, bold: true);
        Value(c, F0(s.CpuTemp), "°C", rr, r.Top + 925, 96, TempColor(s.CpuTemp), SKTextAlign.Right);
    }

    /// <summary>Eight cores of one CCD: power columns with thread bars, then the VID trace and values.</summary>
    private void CoresCard(SKCanvas c, string name, float temp, Ccd d, int first, int top, SKRect r)
    {
        var m = _m;
        Card(c, r);

        // Header: CCD name, its power, temperature and load; full scale at the right.
        float hx = r.Left + 50, hy = r.Top + 90;
        using (var accent = new SKPaint { Color = Gold, IsAntialias = true })
            c.DrawRoundRect(new SKRect(hx, hy - 44, hx + 10, hy + 4), 4, 4, accent);
        float x = hx + 30;
        x += Label(c, name, x, hy, 60, Gold, bold: true) + 56;
        x += Value(c, Watts(d.Watts), "W", x, hy, 60, Text) + 56;
        x += Value(c, F0(temp), "°C", x, hy, 60, TempColor(temp)) + 56;
        Value(c, F0(d.Load), "% LOAD", x, hy, 60, Text);
        Label(c, $"{MathF.Round(m.Scale):0} W FULL SCALE", r.Right - 50, hy, 44, Dim, SKTextAlign.Right);

        // Geometry.
        float colW = (r.Width - 80) / PerCcd, x0 = r.Left + 40;
        float barTop = r.Top + 284, barBot = r.Top + 730;
        float vTop = r.Top + 780, vBot = r.Top + 870;

        using var fill = new SKPaint { IsAntialias = true };
        using var track = new SKPaint { Color = Track, IsAntialias = true };
        using var grid = new SKPaint { Color = CardEdge, StrokeWidth = 4, IsAntialias = true, PathEffect = SKPathEffect.CreateDash([4, 14], 0) };

        // Gridlines at a quarter, half and three quarters of full scale.
        for (int g = 1; g <= 3; g++)
        {
            float gy = barBot - (barBot - barTop) * g / 4f;
            c.DrawLine(x0 + 10, gy, r.Right - 50, gy, grid);
        }

        var pts = new SKPoint[PerCcd];
        for (int j = 0; j < PerCcd; j++)
        {
            int i = first + j;
            float cx = x0 + colW * (j + 0.5f);
            float p = m.Power[i], f = float.IsNaN(p) ? 0 : Math.Clamp(p / m.Scale, 0, 1);
            bool hot = i == top;

            // Core name and power above the column.
            Label(c, $"C{i}", cx, r.Top + 172, 46, hot ? Gold : Dim, SKTextAlign.Center, bold: true);
            Value(c, Watts(p), "W", cx, r.Top + 246, 64, hot ? Gold : Text, SKTextAlign.Center);

            // Power column (center), thread bars either side.
            const float pw = 64, tw = 18, tg = 12;
            var col = new SKRect(cx - pw / 2, barTop, cx + pw / 2, barBot);
            c.DrawRoundRect(col, 12, 12, track);
            if (f > 0.002f)
            {
                float h = Math.Max(24, col.Height * f);
                var lit = new SKRect(col.Left, col.Bottom - h, col.Right, col.Bottom);
                var color = PowerColor(f);
                fill.Shader = SKShader.CreateLinearGradient(new SKPoint(0, lit.Bottom), new SKPoint(0, lit.Top),
                    [color.WithAlpha(90), color], SKShaderTileMode.Clamp);
                c.DrawRoundRect(lit, 12, 12, fill);
                fill.Shader = null;

                // Rising energy bands, clipped to the lit part.
                c.Save();
                c.ClipRoundRect(new SKRoundRect(lit, 12, 12), antialias: true);
                fill.Color = SKColors.Black.WithAlpha(55);
                const float period = 60;
                float off = m.Phase[i] * period;
                for (float yy = col.Bottom - off; yy > lit.Top - period; yy -= period)
                    c.DrawRect(new SKRect(lit.Left, yy - 14, lit.Right, yy), fill);
                c.Restore();

                // A bright cap at the top of the column.
                fill.Color = hot ? Text : Lerp(color, Text, 0.4f);
                c.DrawRoundRect(new SKRect(lit.Left, lit.Top, lit.Right, lit.Top + 8), 4, 4, fill);
            }
            if (hot)
            {
                using var ring = new SKPaint { Color = Gold, IsStroke = true, StrokeWidth = 4, IsAntialias = true };
                c.DrawRoundRect(new SKRect(col.Left - 8, col.Top - 8, col.Right + 8, col.Bottom + 8), 18, 18, ring);
            }

            for (int t = 0; t < 2; t++)
            {
                float tx = t == 0 ? col.Left - tg - tw : col.Right + tg;
                var tr = new SKRect(tx, barTop, tx + tw, barBot);
                c.DrawRoundRect(tr, tw / 2, tw / 2, track);
                float v = m.Load[2 * i + t];
                if (!float.IsNaN(v) && v > 0.5f)
                {
                    float h = Math.Max(tw, tr.Height * Math.Clamp(v / 100f, 0, 1));
                    fill.Color = LoadColor(v);
                    c.DrawRoundRect(new SKRect(tr.Left, tr.Bottom - h, tr.Right, tr.Bottom), tw / 2, tw / 2, fill);
                }
            }

            float vid = m.Vid[i];
            float vf = float.IsNaN(vid) ? float.NaN : Math.Clamp((vid - m.VLo) / (m.VHi - m.VLo), 0, 1);
            pts[j] = new SKPoint(cx, float.IsNaN(vf) ? float.NaN : vBot - vf * (vBot - vTop));
        }

        VidTrace(c, pts, r, x0, colW, vTop, vBot, first, top);
    }

    /// <summary>The VID of each core as a connected trace in a band below the columns, with its value.</summary>
    private void VidTrace(SKCanvas c, SKPoint[] pts, SKRect r, float x0, float colW, float vTop, float vBot, int first, int top)
    {
        using var rail = new SKPaint { Color = Track, StrokeWidth = 4, IsAntialias = true };
        c.DrawLine(x0 + 10, vBot, r.Right - 50, vBot, rail);
        Label(c, "VID", x0 + 10, vTop + 4, 44, Dim, bold: true);

        _trace.Reset();
        bool started = false;
        foreach (var p in pts)
        {
            if (float.IsNaN(p.Y)) { started = false; continue; }
            if (!started) { _trace.MoveTo(p); started = true; } else _trace.LineTo(p);
        }
        using (var path = _trace.Detach())
        using (var line = new SKPaint { Color = GoldDim, IsStroke = true, StrokeWidth = 5, IsAntialias = true, StrokeJoin = SKStrokeJoin.Round })
            c.DrawPath(path, line);

        using var dot = new SKPaint { IsAntialias = true };
        for (int j = 0; j < pts.Length; j++)
        {
            int i = first + j;
            float vid = _m.Vid[i];
            var p = pts[j];
            if (!float.IsNaN(p.Y))
            {
                dot.Color = Bg;
                c.DrawCircle(p, 15, dot);
                dot.Color = VidColor(vid);
                c.DrawCircle(p, 10, dot);
            }
            Value(c, Volts(vid), "V", p.X, r.Bottom - 50, 52, i == top ? Gold : Text, SKTextAlign.Center);
        }
    }
}
