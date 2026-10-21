using SkiaSharp;
using static Rog20Monitor.Gfx;

namespace Rog20Monitor;

/// <summary>
/// The four DDR5 DIMMs beside the Ryujin, drawn standing in their slots. Each module's light bar, halo and edge
/// take the colour of its own temperature (cool well under the SPD high limit of 55 °C, gold at it, red towards
/// the 85 °C critical limit); RAM in use fills the chips of every module to one shared level (memory is
/// interleaved across the channels, so they fill together). The bottom screen has the usage figures with a
/// five-minute history and the hottest DIMM with every module's headroom to the high limit. AIO only.
/// </summary>
public sealed class MemoryScene : IScene
{
    private const int W = Panels.W, H = Panels.H;

    /// <summary>SPD thermal sensor limits of the Kingston FURY modules, °C.</summary>
    private const float SpdHigh = 55, SpdCrit = 85;

    /// <summary>Left end of the temperature bars, °C.</summary>
    private const float ScaleLo = 20;

    /// <summary>Seconds of usage history (one sample a second).</summary>
    private const int HistLen = 300;

    private const int MaxDimms = 4;

    public string Id => "memory";
    public string Name => "Memory";
    public string Description => "The four DDR5 DIMMs standing in their slots, lit by their own temperatures and filled to the RAM in use, with a usage history and the hottest module called out.";
    public SceneTargets Targets => SceneTargets.Aio;
    public int Order => 77;

    // ---------------------------------------------------------------- state (AIO only, so one copy)

    private readonly AnimClock _clock = new();
    private readonly float[] _hist = Enumerable.Repeat(float.NaN, HistLen).ToArray();
    private readonly float[] _view = new float[HistLen];
    private int _head = -1;
    private float _nextAt;

    private static readonly SKColor BodyTop = new(0x1A, 0x19, 0x21);
    private static readonly SKColor BodyBottom = new(0x0B, 0x0B, 0x10);
    private static readonly SKColor Pcb = new(0x12, 0x14, 0x12);
    private static readonly SKColor SlotFill = new(0x16, 0x15, 0x1C);
    private static readonly SKColor ChipOff = new(0x1E, 0x1D, 0x25);
    private static readonly SKColor ChipOn = Lerp(GoldDim, Gold, 0.72f);
    private static readonly SKPathEffect Dash = SKPathEffect.CreateDash([18, 16], 0);

    private void Record(float used)
    {
        _clock.Tick();
        if (_head < 0)
        {
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ROG20_DEMO")))
                for (int k = HistLen - 1; k >= 1; k--) Add(DemoData.Snapshot(-k).RamUsedGb);
            Add(used);
            _nextAt = _clock.Time + 1;
        }
        while (_clock.Time >= _nextAt)
        {
            Add(used);
            _nextAt += 1;
            if (_clock.Time - _nextAt > 4) _nextAt = _clock.Time + 1; // resumed after a pause
        }
        for (int i = 0; i < HistLen; i++) _view[i] = _hist[(_head + 1 + i) % HistLen];
    }

    private void Add(float v)
    {
        _head = (_head + 1) % HistLen;
        _hist[_head] = v;
    }

    private static readonly SKColor Ice = Lerp(Cool, Text, 0.55f);

    /// <summary>
    /// Clean cyan at 30 °C brightening to ice by 50 °C (comfortable), gold at the SPD high limit, red at critical.
    /// Avoids the muddy green a straight cyan-to-gold blend gives in the 40s, where these modules live.
    /// </summary>
    private static SKColor TempColor(float t)
    {
        if (float.IsNaN(t)) return Dim;
        if (t <= 50) return Lerp(Cool, Ice, Math.Clamp((t - 30) / 20, 0, 1));
        if (t <= SpdHigh) return Lerp(Ice, Gold, (t - 50) / (SpdHigh - 50));
        return Lerp(Gold, Hot, Math.Clamp((t - SpdHigh) / (SpdCrit - SpdHigh), 0, 1));
    }

    // ---------------------------------------------------------------- layout

    public void DrawAio(SKCanvas c, DashboardState st)
    {
        var s = st.Now;
        Record(s.RamUsedGb);
        float time = _clock.Time;
        Background(c, W, H * 2);

        var temps = s.DimmTemps;
        int n = temps.Length is > 0 and < MaxDimms ? temps.Length : MaxDimms;
        int hot = -1;
        for (int i = 0; i < Math.Min(n, temps.Length); i++)
            if (!float.IsNaN(temps[i]) && (hot < 0 || temps[i] > temps[hot])) hot = i;
        float hotTemp = hot >= 0 ? temps[hot] : float.NaN;

        float used = s.RamUsedGb, total = s.RamTotalGb;
        bool haveUse = !float.IsNaN(used) && !float.IsNaN(total) && total > 0;
        float frac = haveUse ? Math.Clamp(used / total, 0, 1) : 0;
        float fill = st.Ease("mem.fill", frac);
        float perDimm = float.IsNaN(total) ? float.NaN : total / n;

        // ================= Top screen: the modules
        Label(c, "MEMORY", 60, 105, 68, Gold, bold: true);
        string spec = float.IsNaN(perDimm) ? "KINGSTON FURY  ·  DDR5" : $"KINGSTON FURY  ·  DDR5  ·  {n} × {MathF.Round(perDimm):0} GB";
        Label(c, spec, W - 60, 105, 46, Dim, SKTextAlign.Right);

        const float pitch = 430, modW = 280, top = 250, pinTip = 965;
        const float groupL = 90, groupR = 1660;
        float span = (n - 1) * pitch + modW;
        float left0 = groupL + (groupR - groupL - span) / 2;

        // Every module's chip window has the same geometry, so one level line runs through them all.
        var win0 = Window(new SKRect(left0, top, left0 + modW, pinTip));
        float chipTop = win0.Top + 14, chipBottom = win0.Bottom - 14;
        float levelY = chipBottom - fill * (chipBottom - chipTop);
        const float tagX = 1730;
        using (var dash = new SKPaint { Color = GoldDim, StrokeWidth = 4, IsAntialias = true, PathEffect = Dash })
            c.DrawLine(win0.Left, levelY, tagX - 30, levelY, dash);

        for (int i = 0; i < n; i++)
        {
            float x = left0 + i * pitch;
            float t = i < temps.Length ? temps[i] : float.NaN;
            Module(c, new SKRect(x, top, x + modW, pinTip), t, i == hot, fill, haveUse, time + i * 0.37f);
            Label(c, $"DIMM {i + 1}", x + modW / 2, 1046, 48, i == hot ? Gold : Dim, SKTextAlign.Center, bold: true);
        }

        LevelTag(c, tagX, levelY, haveUse ? frac * 100 : float.NaN, used);

        // ================= Bottom screen: usage and heat
        c.Save();
        c.Translate(0, H);
        UsageCard(c, new SKRect(40, 40, 1300, 1040), s, haveUse, frac, st);
        HeatCard(c, new SKRect(1340, 40, 2200, 1040), temps, n, hot, hotTemp, st);
        c.Restore();
    }

    // ---------------------------------------------------------------- the module

    private static SKRect Window(SKRect r) => new(r.Left + 44, r.Top + 215, r.Right - 44, r.Bottom - 165);

    /// <summary>One DIMM standing in its slot; <paramref name="r"/> runs from the light bar to the pin tips.</summary>
    private static void Module(SKCanvas c, SKRect r, float temp, bool hottest, float fill, bool haveUse, float time)
    {
        bool known = !float.IsNaN(temp);
        var heat = known ? TempColor(temp) : Dim;
        float bodyBottom = r.Bottom - 85, mid = r.MidX;
        using var p = new SKPaint { IsAntialias = true };

        // Halo above the light bar, its strength following the temperature (none when unknown).
        if (known)
        {
            float glow = 50 + 60 * Math.Clamp((temp - 30) / (SpdCrit - 30), 0, 1);
            var hc = new SKPoint(mid, r.Top + 14);
            p.Shader = SKShader.CreateRadialGradient(hc, 230, [heat.WithAlpha((byte)glow), heat.WithAlpha(0)], SKShaderTileMode.Clamp);
            c.DrawCircle(hc, 230, p);
            p.Shader = null;
        }

        // PCB and gold contact fingers, with the DDR5 key notch just off centre.
        var pcb = new SKRect(r.Left + 8, bodyBottom - 20, r.Right - 8, r.Bottom);
        p.Color = Pcb;
        c.DrawRoundRect(pcb, 6, 6, p);
        float notch = r.Left + r.Width * 0.46f;
        p.Color = GoldDim;
        for (float x = r.Left + 20; x < r.Right - 18; x += 12)
        {
            if (Math.Abs(x + 2 - notch) < 12) continue;
            c.DrawRect(new SKRect(x, bodyBottom + 10, x + 5, r.Bottom - 4), p);
        }

        // Slot: rail and latches; the pins sink into it.
        float slotTop = r.Bottom - 40;
        p.Color = SlotFill;
        c.DrawRoundRect(new SKRect(r.Left - 34, slotTop, r.Right + 34, slotTop + 64), 10, 10, p);
        using var edge = new SKPaint { Color = CardEdge, IsStroke = true, StrokeWidth = 4, IsAntialias = true };
        c.DrawRoundRect(new SKRect(r.Left - 34, slotTop, r.Right + 34, slotTop + 64), 10, 10, edge);
        p.Color = new SKColor(0x2C, 0x2A, 0x34);
        c.DrawRoundRect(new SKRect(r.Left - 30, slotTop - 46, r.Left - 10, slotTop + 20), 6, 6, p);
        c.DrawRoundRect(new SKRect(r.Right + 10, slotTop - 46, r.Right + 30, slotTop + 20), 6, 6, p);

        // Heat spreader, faintly tinted by the temperature.
        var body = new SKRect(r.Left, r.Top + 18, r.Right, bodyBottom);
        p.Shader = SKShader.CreateLinearGradient(new SKPoint(0, body.Top), new SKPoint(0, body.Bottom),
            [Lerp(BodyTop, heat, known ? 0.14f : 0.04f), BodyBottom], SKShaderTileMode.Clamp);
        c.DrawRoundRect(body, 18, 18, p);
        p.Shader = null;

        // Angular facets, after the FURY spreader's cut lines.
        using (var facet = new SKPathBuilder())
        {
            facet.MoveTo(body.Left, body.Top + 150);
            facet.LineTo(body.Right, body.Top + 92);
            facet.LineTo(body.Right, body.Top + 120);
            facet.LineTo(body.Left, body.Top + 178);
            facet.Close();
            facet.MoveTo(body.Left, body.Bottom - 70);
            facet.LineTo(body.Right, body.Bottom - 118);
            facet.LineTo(body.Right, body.Bottom - 104);
            facet.LineTo(body.Left, body.Bottom - 56);
            facet.Close();
            using var path = facet.Detach();
            p.Color = SKColors.White.WithAlpha(12);
            c.DrawPath(path, p);
        }

        edge.Color = hottest ? Gold : heat.WithAlpha(known ? (byte)120 : (byte)60);
        edge.StrokeWidth = hottest ? 6 : 4;
        c.DrawRoundRect(body, 18, 18, edge);

        // Light bar, with a slow sheen running along it.
        var bar = new SKRect(r.Left + 6, r.Top, r.Right - 6, r.Top + 34);
        p.Color = known ? heat : Track;
        c.DrawRoundRect(bar, 14, 14, p);
        if (known)
        {
            float sx = bar.Left - 120 + ((time * 0.35f) % 1.6f) * (bar.Width + 240) / 1.6f;
            p.Shader = SKShader.CreateLinearGradient(new SKPoint(sx - 90, 0), new SKPoint(sx + 90, 0),
                [SKColors.White.WithAlpha(0), SKColors.White.WithAlpha(120), SKColors.White.WithAlpha(0)], SKShaderTileMode.Clamp);
            c.Save();
            c.ClipRoundRect(new SKRoundRect(bar, 14, 14), antialias: true);
            c.DrawRect(bar, p);
            c.Restore();
            p.Shader = null;
        }

        // Temperature.
        Value(c, F0(temp), "°C", mid, r.Top + 172, 100, known ? heat : Dim, SKTextAlign.Center);

        // Chip window: two columns of eight packages, lit up to the shared usage level.
        var win = Window(r);
        p.Color = new SKColor(0x08, 0x08, 0x0C);
        c.DrawRoundRect(win, 12, 12, p);
        edge.Color = CardEdge;
        edge.StrokeWidth = 4;
        c.DrawRoundRect(win, 12, 12, edge);

        float cTop = win.Top + 14, cBottom = win.Bottom - 14, cl = win.Left + 14, cr = win.Right - 14;
        const int rows = 8;
        float rowP = (cBottom - cTop + 8) / rows, colW = (cr - cl - 12) / 2;
        p.Color = ChipOff;
        for (int row = 0; row < rows; row++)
            for (int col = 0; col < 2; col++)
                c.DrawRoundRect(Chip(cl, cTop, rowP, colW, row, col), 5, 5, p);

        if (haveUse && fill > 0.002f)
        {
            float level = cBottom - fill * (cBottom - cTop);
            c.Save();
            c.ClipRect(new SKRect(win.Left, level, win.Right, win.Bottom));
            p.Color = ChipOn;
            for (int row = 0; row < rows; row++)
                for (int col = 0; col < 2; col++)
                    c.DrawRoundRect(Chip(cl, cTop, rowP, colW, row, col), 5, 5, p);
            // A pulse rising through the filled chips, like data streaming in.
            float h = cBottom - level, py = cBottom - ((time * 0.45f) % 1f) * (h + 120);
            p.Shader = SKShader.CreateLinearGradient(new SKPoint(0, py - 60), new SKPoint(0, py + 60),
                [SKColors.White.WithAlpha(0), SKColors.White.WithAlpha(70), SKColors.White.WithAlpha(0)], SKShaderTileMode.Clamp);
            c.DrawRect(new SKRect(win.Left, py - 60, win.Right, py + 60), p);
            p.Shader = null;
            c.Restore();

            p.Shader = SKShader.CreateLinearGradient(new SKPoint(0, level - 44), new SKPoint(0, level),
                [Gold.WithAlpha(0), Gold.WithAlpha(70)], SKShaderTileMode.Clamp);
            c.DrawRect(new SKRect(win.Left + 4, level - 44, win.Right - 4, level), p);
            p.Shader = null;
            using var line = new SKPaint { Color = Gold, StrokeWidth = 5, IsAntialias = true, StrokeCap = SKStrokeCap.Round };
            c.DrawLine(win.Left + 6, level, win.Right - 6, level, line);
        }

        Label(c, "FURY", mid, bodyBottom - 26, 50, GoldDim, SKTextAlign.Center, bold: true);

        if (hottest)
        {
            Label(c, "HOTTEST", mid, r.Top - 44, 44, Gold, SKTextAlign.Center, bold: true);
        }
    }

    private static SKRect Chip(float cl, float cTop, float rowP, float colW, int row, int col)
    {
        float x = cl + col * (colW + 12), y = cTop + row * rowP;
        return new SKRect(x, y, x + colW, y + rowP - 8);
    }

    /// <summary>The usage level, pointed at from the right of the modules.</summary>
    private static void LevelTag(SKCanvas c, float x, float levelY, float pct, float used)
    {
        using var p = new SKPaint { Color = Gold, IsAntialias = true };
        using (var tri = new SKPathBuilder())
        {
            tri.MoveTo(x - 24, levelY);
            tri.LineTo(x + 6, levelY - 22);
            tri.LineTo(x + 6, levelY + 22);
            tri.Close();
            using var path = tri.Detach();
            c.DrawPath(path, p);
        }
        float y = Math.Clamp(levelY, 330, 880);
        Label(c, "IN USE", x + 40, y - 72, 44, Dim, bold: true);
        Value(c, F0(pct), "%", x + 40, y + 40, 116, Gold);
        Value(c, F1(used), "GB", x + 40, y + 120, 64, Text);
    }

    // ---------------------------------------------------------------- bottom screen

    private void UsageCard(SKCanvas c, SKRect r, Snapshot s, bool haveUse, float frac, DashboardState st)
    {
        Card(c, r, "USAGE");
        float l = r.Left + 60, rr = r.Right - 60;
        float w = Value(c, F1(s.RamUsedGb), "GB", l, 330, 200, Text);
        Label(c, "OF " + F0(s.RamTotalGb) + " GB", l + w + 32, 330, 56, Dim, bold: true);
        Value(c, haveUse ? F0(frac * 100) : "--", "%", rr, 330, 140, Gold, SKTextAlign.Right);
        Bar(c, new SKRect(l, 374, rr, 404), st.Ease("mem.bar", frac), Gold);

        float peak = float.NaN;
        foreach (var v in _view) if (!float.IsNaN(v) && (float.IsNaN(peak) || v > peak)) peak = v;
        float free = haveUse ? s.RamTotalGb - s.RamUsedGb : float.NaN;
        Label(c, "FREE", l, 486, 44, Dim, bold: true);
        Value(c, F1(free), "GB", l + 112, 486, 60, Text);
        Value(c, F1(peak), "GB", rr, 486, 60, Text, SKTextAlign.Right);
        Label(c, "5 MIN PEAK", rr - 250, 486, 44, Dim, SKTextAlign.Right, bold: true);

        // History, scaled to a round number of GB above the recent peak.
        var chart = new SKRect(l, 560, rr - 150, 930);
        float step = 16;
        float hi = float.IsNaN(peak) ? 64 : MathF.Ceiling(Math.Max(peak * 1.2f, step) / step) * step;
        if (!float.IsNaN(s.RamTotalGb)) hi = Math.Min(hi, MathF.Ceiling(s.RamTotalGb / step) * step);
        if (hi / step > 4) step = hi / 4 > 32 ? 64 : 32;
        using var grid = new SKPaint { Color = CardEdge, StrokeWidth = 4, IsAntialias = true };
        for (float g = 0; g <= hi + 0.1f; g += step)
        {
            float y = chart.Bottom - g / hi * chart.Height;
            c.DrawLine(chart.Left, y, chart.Right, y, grid);
            Label(c, $"{g:0} GB", rr, y + 16, 44, Dim, SKTextAlign.Right);
        }
        Spark(c, chart, _view, hi, Gold);
        float last = _view[^1];
        if (!float.IsNaN(last))
        {
            var pt = new SKPoint(chart.Right, chart.Bottom - Math.Clamp(last / hi, 0, 1) * chart.Height);
            float pulse = 0.5f + 0.5f * MathF.Sin(_clock.Time * 3);
            using var dot = new SKPaint { Color = Gold.WithAlpha((byte)(50 + 60 * pulse)), IsAntialias = true };
            c.DrawCircle(pt, 22 + 8 * pulse, dot);
            dot.Color = Gold;
            c.DrawCircle(pt, 11, dot);
        }
        Label(c, "5 MIN AGO", chart.Left, 996, 44, Dim);
        Label(c, "NOW", chart.Right, 996, 44, Dim, SKTextAlign.Right);
    }

    private static void HeatCard(SKCanvas c, SKRect r, float[] temps, int n, int hot, float hotTemp, DashboardState st)
    {
        Card(c, r, "HOTTEST");
        float l = r.Left + 60, rr = r.Right - 60;
        bool known = !float.IsNaN(hotTemp);
        var hc = known ? TempColor(hotTemp) : Dim;

        Value(c, F0(hotTemp), "°C", l, 330, 200, hc);
        Label(c, hot >= 0 ? $"DIMM {hot + 1}" : "--", rr, 250, 84, Gold, SKTextAlign.Right, bold: true);
        Label(c, "OF " + n, rr, 330, 48, Dim, SKTextAlign.Right, bold: true);

        string head; SKColor headColor;
        if (!known) { head = "NO TEMPERATURE READING"; headColor = Dim; }
        else if (hotTemp >= SpdCrit) { head = "AT CRITICAL LIMIT"; headColor = Hot; }
        else if (hotTemp >= SpdHigh) { head = $"{F0(hotTemp - SpdHigh)}° OVER HIGH LIMIT"; headColor = TempColor(hotTemp); }
        else { head = $"{F0(SpdHigh - hotTemp)}° HEADROOM TO HIGH LIMIT"; headColor = Text; }
        Label(c, head, l, 412, 52, headColor, bold: true);

        // Every module against the SPD limits.
        float bl = l + 190, br = rr - 170;
        float X(float t) => bl + Math.Clamp((t - ScaleLo) / (SpdCrit - ScaleLo), 0, 1) * (br - bl);
        float xHigh = X(SpdHigh);
        Label(c, "HIGH 55°", xHigh, 520, 44, GoldDim, SKTextAlign.Center, bold: true);
        Label(c, "85°", br, 520, 44, Hot.WithAlpha(170), SKTextAlign.Center, bold: true);

        float rowTop = 580, rowP = n > 1 ? Math.Min(100, 300f / (n - 1)) : 0;
        if (n == 1) rowTop = 700;
        using var tick = new SKPaint { Color = GoldDim, StrokeWidth = 4, IsAntialias = true, StrokeCap = SKStrokeCap.Round };
        for (int i = 0; i < n; i++)
        {
            float y = rowTop + i * rowP;
            float t = i < temps.Length ? temps[i] : float.NaN;
            bool isHot = i == hot;
            Label(c, $"DIMM {i + 1}", l, y + 16, 48, isHot ? Gold : Dim, bold: true);
            var track = new SKRect(bl, y - 14, br, y + 14);
            float f = float.IsNaN(t) ? 0 : (t - ScaleLo) / (SpdCrit - ScaleLo);
            Bar(c, track, st.Ease($"mem.t{i}", f), float.IsNaN(t) ? Dim : TempColor(t));
            c.DrawLine(xHigh, y - 26, xHigh, y + 26, tick);
            Value(c, F0(t), "°C", rr, y + 22, 64, float.IsNaN(t) ? Dim : isHot ? TempColor(t) : Text, SKTextAlign.Right);
        }

        Label(c, "SPD LIMITS  ·  HIGH 55°C  ·  CRITICAL 85°C", r.MidX, 996, 44, Dim, SKTextAlign.Center);
    }
}
