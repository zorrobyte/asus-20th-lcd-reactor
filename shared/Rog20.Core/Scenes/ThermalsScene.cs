using System.Text.RegularExpressions;
using SkiaSharp;
using static Rog20Monitor.Gfx;

namespace Rog20Monitor;

/// <summary>
/// Every temperature in the system as a row of thermometers, grouped CPU / GPU / system. Each tube is coloured
/// along the shared heat scale for that sensor, marks its red limit and its two-minute peak, and the sensor
/// with the least headroom is lit up and shown large with its recent history.
/// </summary>
public sealed partial class ThermalsScene : IScene
{
    private const int W = Panels.W, H = Panels.H;
    private const int MaxDrives = 4, HistoryLen = DashboardState.HistorySeconds;
    private const float Floor = 20; // bottom of every tube, °C

    public string Id => "thermals";
    public string Name => "Thermals";
    public string Description => "Every temperature at a glance: CPU, CCDs, GPU core and memory, DIMMs and each NVMe drive as heat-coloured thermometers with limits, two-minute peaks and the hottest sensor called out.";
    public SceneTargets Targets => SceneTargets.Both;
    public int Order => 40;

    /// <summary>One sensor: its value and the heat scale it is judged on (lo = cool, mid = gold, hi = red/limit).</summary>
    private struct Sensor
    {
        public string Key, Name, EaseKey;
        public float T, Lo, Mid, Hi, Top;

        public readonly float Stress => float.IsNaN(T) ? float.NegativeInfinity : (T - Lo) / (Hi - Lo);
    }

    /// <summary>Fixed ring of one-per-second readings for one sensor.</summary>
    private sealed class Ring
    {
        private readonly float[] _buf = new float[HistoryLen];
        private int _next, _count;

        public void Add(float v)
        {
            if (float.IsNaN(v)) return;
            _buf[_next] = v;
            _next = (_next + 1) % HistoryLen;
            if (_count < HistoryLen) _count++;
        }

        public float Max()
        {
            float m = float.NaN;
            for (int i = 0; i < _count; i++) if (float.IsNaN(m) || _buf[i] > m) m = _buf[i];
            return m;
        }

        /// <summary>Oldest first into <paramref name="dst"/>; unfilled slots are NaN.</summary>
        public void CopyTo(float[] dst)
        {
            int empty = HistoryLen - _count;
            for (int i = 0; i < empty; i++) dst[i] = float.NaN;
            for (int i = 0; i < _count; i++) dst[empty + i] = _buf[(_next - _count + i + HistoryLen) % HistoryLen];
        }
    }

    /// <summary>Per-target state (the GPU panel and the AIO are drawn on different threads).</summary>
    private sealed class TargetState
    {
        public readonly AnimClock Clock = new();
        public required string EasePrefix;
        public readonly Sensor[] Sensors = new Sensor[6 + MaxDrives];
        public readonly Dictionary<string, Ring> History = [];
        public readonly float[] Spark = new float[HistoryLen];
        public int Count, CpuEnd, GpuEnd; // groups: [0, CpuEnd) CPU, [CpuEnd, GpuEnd) GPU, [GpuEnd, Count) system
        public string? HeroKey;
        public double LastSample = double.NegativeInfinity;
        public List<DriveTemp>? DrivesSeen;
        public string[] DriveNames = [], RawNames = [];
    }

    private readonly TargetState _gpu = new() { EasePrefix = "thermals.gpu." }, _aio = new() { EasePrefix = "thermals.aio." };

    // ---------------------------------------------------------------- GPU panel
    public void DrawGpu(SKCanvas c, DashboardState st)
    {
        var ts = _gpu;
        Update(ts, st);
        Background(c, W, H);
        Header(c, 100);

        float top = 140, bottom = 800;
        Groups(c, st, ts, 48, W - 48, top, bottom, compact: true);
        Hero(c, st, ts, new SKRect(48, 832, W - 48, 1048));
    }

    // ---------------------------------------------------------------- AIO pair
    public void DrawAio(SKCanvas c, DashboardState st)
    {
        var ts = _aio;
        Update(ts, st);
        Background(c, W, H * 2);
        Header(c, 100);

        // Top screen: CPU and GPU. Bottom screen: memory and drives, then the hottest sensor.
        float gap = 32, left = 48, right = W - 48;
        int nCpu = ts.CpuEnd, nGpu = ts.GpuEnd - ts.CpuEnd;
        float unit = (right - left - gap) / Math.Max(1, nCpu + nGpu);
        float split = left + unit * nCpu;
        Group(c, st, ts, "PROCESSOR", 0, ts.CpuEnd, new SKRect(left, 140, split, 1040), compact: false);
        Group(c, st, ts, "GRAPHICS", ts.CpuEnd, ts.GpuEnd, new SKRect(split + gap, 140, right, 1040), compact: false);

        Group(c, st, ts, "MEMORY & STORAGE", ts.GpuEnd, ts.Count, new SKRect(left, H + 40, right, H + 660), compact: true);
        Hero(c, st, ts, new SKRect(left, H + 692, right, H * 2 - 40));
    }

    // ---------------------------------------------------------------- data
    private static void Update(TargetState ts, DashboardState st)
    {
        ts.Clock.Tick();
        var s = st.Now;
        string prefix = ts.EasePrefix;
        int n = 0;
        ts.Sensors[n++] = Make("cpu", "PACKAGE", s.CpuTemp, 35, 70, 90, 100);
        if (!float.IsNaN(s.Ccd1)) ts.Sensors[n++] = Make("ccd1", "CCD 1", s.Ccd1, 35, 70, 90, 100);
        if (!float.IsNaN(s.Ccd2)) ts.Sensors[n++] = Make("ccd2", "CCD 2", s.Ccd2, 35, 70, 90, 100);
        ts.CpuEnd = n;
        ts.Sensors[n++] = Make("gpu", "CORE", s.GpuTemp, 35, 65, 85, 95);
        ts.Sensors[n++] = Make("gpumem", "MEMORY", s.GpuMemJunction, 40, 80, 100, 110);
        ts.GpuEnd = n;
        ts.Sensors[n++] = Make("dimm", "DIMM", s.DimmMax, DimmCool, DimmWarm, DimmLimit, DimmExtended);

        var drives = s.Drives;
        if (!ReferenceEquals(drives, ts.DrivesSeen))
        {
            ts.DrivesSeen = drives;
            bool same = ts.RawNames.Length == drives.Count;
            for (int i = 0; same && i < drives.Count; i++) same = ts.RawNames[i] == drives[i].Name;
            if (!same)
            {
                ts.RawNames = drives.Select(d => d.Name).ToArray();
                ts.DriveNames = ShortNames(drives);
            }
        }
        for (int i = 0; i < drives.Count && i < MaxDrives; i++)
            ts.Sensors[n++] = Make("nvme" + i, i < ts.DriveNames.Length ? ts.DriveNames[i] : "NVME", drives[i].Temp, 30, 55, 75, 85);
        ts.Count = n;

        // History: one sample a second, while the scene is on screen.
        if (ts.Clock.Time - ts.LastSample >= 1)
        {
            ts.LastSample = ts.Clock.Time;
            for (int i = 0; i < n; i++)
            {
                ref var sn = ref ts.Sensors[i];
                if (!ts.History.TryGetValue(sn.Key, out var ring)) ts.History[sn.Key] = ring = new Ring();
                ring.Add(sn.T);
            }
        }

        // The hero is the sensor with the least headroom; it only changes hands on a clear margin.
        int best = -1, cur = -1;
        for (int i = 0; i < n; i++)
        {
            if (best < 0 || ts.Sensors[i].Stress > ts.Sensors[best].Stress) best = i;
            if (ts.Sensors[i].Key == ts.HeroKey) cur = i;
        }
        if (best >= 0 && (cur < 0 || ts.Sensors[best].Stress > ts.Sensors[cur].Stress + 0.04f)) ts.HeroKey = ts.Sensors[best].Key;

        Sensor Make(string key, string name, float t, float lo, float mid, float hi, float top) =>
            new() { Key = key, EaseKey = prefix + key, Name = name, T = t, Lo = lo, Mid = mid, Hi = hi, Top = top };
    }

    private static string[] ShortNames(List<DriveTemp> drives)
    {
        var names = drives.Select(d =>
        {
            var t = Capacity().Replace(Vendor().Replace(d.Name, ""), "").Trim();
            return t.Length == 0 ? d.Name.ToUpperInvariant() : t.ToUpperInvariant();
        }).ToArray();
        var seen = new Dictionary<string, int>();
        for (int i = 0; i < names.Length; i++)
        {
            seen[names[i]] = seen.TryGetValue(names[i], out var k) ? k + 1 : 1;
            if (seen[names[i]] > 1) names[i] += $" #{seen[names[i]]}";
        }
        return names;
    }

    [GeneratedRegex(@"^(Samsung SSD|Samsung|WD_BLACK|WDC|WD|Crucial|Kingston|Sabrent|Corsair|Seagate|SK hynix|Micron)\s+", RegexOptions.IgnoreCase)]
    private static partial Regex Vendor();

    [GeneratedRegex(@"\s*\d+(\.\d+)?\s*(TB|GB)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Capacity();

    private static float Peak(DashboardState st, TargetState ts, Sensor sn)
    {
        if (sn.Key == "gpu") { float m = st.GpuTemp.Max(); return m > 0 ? m : float.NaN; }
        return ts.History.TryGetValue(sn.Key, out var r) ? r.Max() : float.NaN;
    }

    // ---------------------------------------------------------------- drawing
    private static void Header(SKCanvas c, float y)
    {
        Label(c, "THERMALS", 60, y, 68, Gold, bold: true);
        // Legend for the two tube markers.
        float x = W - 60;
        x -= Label(c, "2-MIN PEAK", x, y, 46, Dim, SKTextAlign.Right) + 22;
        using var p = new SKPaint { Color = Text, IsAntialias = true };
        c.DrawRoundRect(new SKRect(x - 48, y - 24, x, y - 14), 5, 5, p);
        x -= 48 + 60;
        x -= Label(c, "LIMIT", x, y, 46, Dim, SKTextAlign.Right) + 22;
        p.Color = Hot;
        c.DrawRoundRect(new SKRect(x - 48, y - 24, x, y - 14), 5, 5, p);
    }

    /// <summary>CPU, GPU and system cards side by side, widths proportional to their sensor counts.</summary>
    private static void Groups(SKCanvas c, DashboardState st, TargetState ts, float left, float right, float top, float bottom, bool compact)
    {
        const float gap = 32;
        int nCpu = ts.CpuEnd, nGpu = ts.GpuEnd - ts.CpuEnd, nSys = ts.Count - ts.GpuEnd;
        float unit = (right - left - 2 * gap) / Math.Max(1, nCpu + nGpu + nSys);
        float x1 = left + unit * nCpu, x2 = x1 + gap + unit * nGpu;
        Group(c, st, ts, "CPU", 0, ts.CpuEnd, new SKRect(left, top, x1, bottom), compact);
        Group(c, st, ts, "GPU", ts.CpuEnd, ts.GpuEnd, new SKRect(x1 + gap, top, x2, bottom), compact);
        Group(c, st, ts, "SYSTEM", ts.GpuEnd, ts.Count, new SKRect(x2 + gap, top, right, bottom), compact);
    }

    private static void Group(SKCanvas c, DashboardState st, TargetState ts, string title, int from, int to, SKRect r, bool compact)
    {
        Card(c, r, title);
        int n = to - from;
        if (n <= 0) return;
        float pad = 16, colW = (r.Width - 2 * pad) / n;
        for (int i = 0; i < n; i++)
        {
            var col = new SKRect(r.Left + pad + i * colW, r.Top + 116, r.Left + pad + (i + 1) * colW, r.Bottom - 28);
            Column(c, st, ts, ts.Sensors[from + i], col, compact);
        }
    }

    /// <summary>One thermometer: value on top, tube with bulb, name underneath.</summary>
    private static void Column(SKCanvas c, DashboardState st, TargetState ts, Sensor sn, SKRect r, bool compact)
    {
        bool hero = sn.Key == ts.HeroKey;
        var color = Heat(sn.T, sn.Lo, sn.Mid, sn.Hi);
        float cx = r.MidX;

        if (hero)
        {
            // Lit backdrop with a slow breathing edge.
            float pulse = 0.5f + 0.5f * MathF.Sin(ts.Clock.Time * 2.4f);
            var box = new SKRect(r.Left + 8, r.Top - 8, r.Right - 8, r.Bottom + 12);
            using var fill = new SKPaint
            {
                IsAntialias = true,
                Shader = SKShader.CreateLinearGradient(new SKPoint(0, box.Top), new SKPoint(0, box.Bottom),
                    [color.WithAlpha(10), color.WithAlpha(46)], SKShaderTileMode.Clamp),
            };
            using var edge = new SKPaint { Color = color.WithAlpha((byte)(90 + 110 * pulse)), IsStroke = true, StrokeWidth = 5, IsAntialias = true };
            c.DrawRoundRect(box, 24, 24, fill);
            c.DrawRoundRect(box, 24, 24, edge);
        }

        float valSize = compact ? 92 : 124;
        float nameSize = compact ? 46 : 54;
        float valBase = r.Top + valSize * 0.78f;
        Label(c, float.IsNaN(sn.T) ? "--" : F0(sn.T) + "°", float.IsNaN(sn.T) ? cx : cx + valSize * 0.12f, valBase, valSize, float.IsNaN(sn.T) ? Dim : color, SKTextAlign.Center, bold: true);
        float nameBase = r.Bottom - 6;
        Label(c, sn.Name, cx, nameBase, nameSize, hero ? Text : Dim, SKTextAlign.Center, bold: hero);

        float tubeW = compact ? 40 : 52, bulbR = tubeW * 0.95f;
        float tubeTop = valBase + 44, bulbCy = nameBase - nameSize - 22 - bulbR;
        float tubeBottom = bulbCy; // the tube runs into the bulb
        Tube(c, st, ts, sn, cx, tubeTop, tubeBottom, tubeW, bulbR, color);
    }

    private static void Tube(SKCanvas c, DashboardState st, TargetState ts, Sensor sn, float cx, float top, float bottom,
        float w, float bulbR, SKColor color)
    {
        float span = sn.Top - Floor;
        float Y(float t) => bottom - (Math.Clamp(t, Floor, sn.Top) - Floor) / span * (bottom - top);

        using var p = new SKPaint { IsAntialias = true, Color = Track };
        var tube = new SKRect(cx - w / 2, top, cx + w / 2, bottom);
        c.DrawRoundRect(tube, w / 2, w / 2, p);
        c.DrawCircle(cx, bottom, bulbR, p);

        // Scale ticks every 10 °C on the left.
        p.Color = CardEdge;
        for (float t = 30; t < sn.Top; t += 10)
        {
            float y = Y(t);
            float len = t % 20 == 0 ? 22 : 12;
            c.DrawRect(new SKRect(cx - w / 2 - 12 - len, y - 2, cx - w / 2 - 12, y + 2), p);
        }

        // Mercury in the reading's heat colour, deepening toward the bulb.
        float frac = st.Ease(sn.EaseKey, float.IsNaN(sn.T) ? 0 : (Math.Clamp(sn.T, Floor, sn.Top) - Floor) / span);
        float level = bottom - frac * (bottom - top);
        if (!float.IsNaN(sn.T))
        {
            using var merc = new SKPaint
            {
                IsAntialias = true,
                Shader = SKShader.CreateLinearGradient(new SKPoint(0, bottom), new SKPoint(0, level),
                    [Lerp(Bg, color, 0.55f), color], SKShaderTileMode.Clamp),
            };
            float inset = 8;
            var fill = new SKRect(cx - w / 2 + inset, Math.Min(level, bottom - w / 2), cx + w / 2 - inset, bottom);
            c.DrawRoundRect(fill, w / 2 - inset, w / 2 - inset, merc);
            if (sn.Key == ts.HeroKey && fill.Height > 60)
            {
                // A glint that keeps rising through the hottest column.
                float ph = ts.Clock.Time * 0.55f % 1f;
                float gy = fill.Bottom - ph * fill.Height;
                var band = new SKRect(fill.Left, Math.Max(fill.Top, gy - 36), fill.Right, Math.Min(fill.Bottom, gy + 36));
                p.Shader = SKShader.CreateLinearGradient(new SKPoint(0, gy - 36), new SKPoint(0, gy + 36),
                    [SKColors.Transparent, SKColors.White.WithAlpha((byte)(110 * MathF.Sin(ph * MathF.PI))), SKColors.Transparent], SKShaderTileMode.Clamp);
                c.DrawRect(band, p);
                p.Shader.Dispose();
                p.Shader = null;
            }
            p.Color = color;
            c.DrawCircle(cx, bottom, bulbR - inset, p);
            // Glass highlight.
            p.Color = SKColors.White.WithAlpha(40);
            c.DrawRoundRect(new SKRect(cx - bulbR * 0.45f - 5, bottom - bulbR * 0.45f - 5, cx - bulbR * 0.45f + 5, bottom - bulbR * 0.1f), 5, 5, p);
        }

        // Limit (red) on the right.
        float yl = Y(sn.Hi);
        p.Color = Hot;
        c.DrawRoundRect(new SKRect(cx + w / 2 + 10, yl - 4, cx + w / 2 + 40, yl + 4), 4, 4, p);

        // Two-minute peak: a white bar across the tube.
        float peak = Peak(st, ts, sn);
        if (!float.IsNaN(peak))
        {
            float yp = Y(peak);
            p.Color = Text;
            c.DrawRoundRect(new SKRect(cx - w / 2 - 8, yp - 5, cx + w / 2 + 8, yp + 5), 5, 5, p);
        }
    }

    /// <summary>The sensor with the least headroom: name, big value, headroom and its last two minutes.</summary>
    private static void Hero(SKCanvas c, DashboardState st, TargetState ts, SKRect r)
    {
        Card(c, r);
        int idx = -1;
        for (int i = 0; i < ts.Count; i++) if (ts.Sensors[i].Key == ts.HeroKey) idx = i;
        if (idx < 0) return;
        var sn = ts.Sensors[idx];
        var color = Heat(sn.T, sn.Lo, sn.Mid, sn.Hi);
        bool big = r.Height > 300;

        string group = idx < ts.CpuEnd ? "CPU" : idx < ts.GpuEnd ? "GPU" : sn.Key == "dimm" ? "MEMORY" : "NVME";
        string name = sn.Key switch { "dimm" => "DIMM MAX", "cpu" => "PACKAGE", _ => sn.Name };
        float midY = r.MidY;

        using var accent = new SKPaint { Color = color, IsAntialias = true };
        c.DrawRoundRect(new SKRect(r.Left + 36, r.Top + 36, r.Left + 46, r.Bottom - 36), 4, 4, accent);
        float lx = r.Left + 80;
        Label(c, "HOTTEST  ·  " + group, lx, big ? midY - 40 : midY - 16, big ? 54 : 46, Gold, bold: true);
        Label(c, name, lx, big ? midY + 70 : midY + 64, big ? 92 : 72, Text, bold: true);

        float vx = r.Left + (big ? 1000 : 860);
        Label(c, float.IsNaN(sn.T) ? "--" : F0(sn.T) + "°", vx, midY + (big ? 80 : 56), big ? 230 : 160, color, SKTextAlign.Right, bold: true);

        float hx = vx + 60;
        float headroom = sn.Hi - sn.T;
        Label(c, "HEADROOM", hx, big ? midY - 30 : midY - 22, big ? 50 : 44, Dim);
        Label(c, float.IsNaN(headroom) ? "--" : F0(Math.Max(0, headroom)) + "°", hx, big ? midY + 80 : midY + 62,
            big ? 110 : 84, headroom < 5 ? Hot : Text, bold: true);

        // History.
        var sr = new SKRect(r.Left + (big ? 1420 : 1340), r.Top + (big ? 56 : 36), r.Right - 48, r.Bottom - (big ? 104 : 36));
        if (sn.Key == "gpu") st.GpuTemp.ToArray().CopyTo(ts.Spark, 0);
        else if (ts.History.TryGetValue(sn.Key, out var ring)) ring.CopyTo(ts.Spark);
        else Array.Fill(ts.Spark, float.NaN);
        History(c, sr, ts.Spark, sn);
        if (big)
        {
            Label(c, "2 MIN AGO", sr.Left, r.Bottom - 44, 44, Dim);
            Label(c, "NOW", sr.Right, r.Bottom - 44, 44, Dim, SKTextAlign.Right);
        }
    }

    /// <summary>Line of <paramref name="v"/> on an auto range, the line coloured by temperature.</summary>
    private static void History(SKCanvas c, SKRect r, float[] v, Sensor sn)
    {
        using var p = new SKPaint { Color = Track, IsAntialias = true, IsStroke = true, StrokeWidth = 4 };
        c.DrawLine(r.Left, r.Bottom, r.Right, r.Bottom, p);

        int first = Array.FindIndex(v, x => !float.IsNaN(x));
        if (first < 0) return;
        float lo = float.MaxValue, hi = float.MinValue;
        for (int i = first; i < v.Length; i++)
        {
            if (float.IsNaN(v[i])) continue;
            lo = Math.Min(lo, v[i]);
            hi = Math.Max(hi, v[i]);
        }
        float mid = (lo + hi) / 2, half = Math.Max((hi - lo) / 2 + 2, 8);
        lo = mid - half;
        hi = mid + half;
        float dx = r.Width / (v.Length - 1);
        float Y(float t) => r.Bottom - (t - lo) / (hi - lo) * r.Height;

        var line = new SKPathBuilder();
        var area = new SKPathBuilder();
        int count = 0;
        for (int i = first; i < v.Length; i++)
        {
            if (float.IsNaN(v[i])) continue;
            var pt = new SKPoint(r.Left + i * dx, Y(v[i]));
            if (count++ == 0) { line.MoveTo(pt); area.MoveTo(pt.X, r.Bottom); area.LineTo(pt); }
            else { line.LineTo(pt); area.LineTo(pt); }
        }
        float lastX = r.Left + (v.Length - 1) * dx;
        area.LineTo(lastX, r.Bottom);
        area.Close();

        var shader = SKShader.CreateLinearGradient(new SKPoint(0, Y(sn.Lo)), new SKPoint(0, Y(sn.Hi)),
            [Cool, Gold, Hot], [0, (sn.Mid - sn.Lo) / (sn.Hi - sn.Lo), 1], SKShaderTileMode.Clamp);
        using var linePath = line.Detach();
        using var areaPath = area.Detach();
        if (count >= 2)
        {
            using var fill = new SKPaint
            {
                IsAntialias = true,
                Shader = SKShader.CreateLinearGradient(new SKPoint(0, r.Top), new SKPoint(0, r.Bottom),
                    [Heat(v[^1], sn.Lo, sn.Mid, sn.Hi).WithAlpha(70), SKColors.Transparent], SKShaderTileMode.Clamp),
            };
            c.DrawPath(areaPath, fill);
            using var stroke = new SKPaint { Shader = shader, IsStroke = true, StrokeWidth = 7, IsAntialias = true, StrokeJoin = SKStrokeJoin.Round, StrokeCap = SKStrokeCap.Round };
            c.DrawPath(linePath, stroke);
        }
        shader.Dispose();
        // The live end.
        float last = v[^1];
        if (!float.IsNaN(last))
        {
            p.IsStroke = false;
            p.Color = Heat(last, sn.Lo, sn.Mid, sn.Hi);
            c.DrawCircle(lastX, Y(last), 12, p);
        }
    }
}
