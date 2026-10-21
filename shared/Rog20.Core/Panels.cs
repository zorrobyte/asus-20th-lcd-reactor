using System.Text.RegularExpressions;
using SkiaSharp;
using static Rog20Monitor.Gfx;

namespace Rog20Monitor;

/// <summary>
/// Dashboard layouts. Every panel is 2240x1080 (full native resolution). Text is kept at 44 px or
/// larger: the screens are small and dense, so anything below ~32 px is unreadable at a glance.
/// </summary>
public static partial class Panels
{
    public const int W = 2240, H = 1080;
    private const float GpuPowerMax = 600, CpuPowerMax = 230;

    // ---------------------------------------------------------------- Astral RTX 5090 panel: GPU only
    public static void Gpu(SKCanvas c, DashboardState st)
    {
        var s = st.Now;
        Background(c, W, H);
        Label(c, "GEFORCE RTX 5090", 60, 100, 68, Gold, bold: true);
        Label(c, "ROG ASTRAL  ·  EDITION 20", 640, 100, 46, Dim);
        Label(c, SceneClock.Now.ToString("HH:mm"), W - 60, 100, 68, Text, SKTextAlign.Right, bold: true);

        // Temperature gauge
        var temp = new SKRect(48, 140, 788, 800);
        Card(c, temp, "TEMPERATURE");
        var tColor = Heat(s.GpuTemp, 35, 65, 85);
        Gauge(c, new SKPoint(418, 500), 225, 42, st.Ease("gpuT", s.GpuTemp / 95f), tColor);
        Value(c, F0(s.GpuTemp), "°C", 418, 560, 190, Text, SKTextAlign.Center);
        Label(c, "MEMORY", 120, 770, 50, Dim);
        Value(c, F0(s.GpuMemJunction), "°C", 720, 770, 76, Heat(s.GpuMemJunction, 40, 80, 100), SKTextAlign.Right);

        // Power and load
        var pw = new SKRect(820, 140, 1420, 800);
        Card(c, pw, "POWER");
        Value(c, F0(s.GpuPower), "W", 880, 410, 170, Text);
        Bar(c, new SKRect(880, 445, 1360, 481), st.Ease("gpuP", s.GpuPower / GpuPowerMax), Heat(s.GpuPower, 50, 350, 575));
        Label(c, "LOAD", 880, 590, 54, Gold);
        Value(c, F0(s.GpuLoad), "%", 880, 725, 140, Text);
        Bar(c, new SKRect(880, 752, 1360, 786), st.Ease("gpuL", s.GpuLoad / 100f), Gold);

        // Clocks, VRAM, fans
        var ck = new SKRect(1452, 140, 2192, 800);
        Card(c, ck, "CLOCKS & MEMORY");
        Row(c, 1510, 2140, 335, "CORE", F0(s.GpuCoreClock), "MHz");
        Row(c, 1510, 2140, 445, "MEMORY", F0(s.GpuMemClock), "MHz");
        float used = s.VramUsedMb / 1024f, total = s.VramTotalMb / 1024f;
        Row(c, 1510, 2140, 565, "VRAM", $"{F1(used)} / {F0(total)}", "GB");
        Bar(c, new SKRect(1510, 592, 2140, 628), st.Ease("vram", used / total), Cool);
        float fan = s.GpuFans.Length > 0 ? s.GpuFans.Max() : float.NaN;
        if (fan is 0)
        {
            Label(c, "FANS", 1510, 745, 50, Dim);
            Label(c, "0 dB  ·  STOPPED", 2140, 745, 64, Cool, SKTextAlign.Right, bold: true);
        }
        else Row(c, 1510, 2140, 745, "FANS", F0(fan), "RPM");

        // History
        var hist = new SKRect(48, 832, 2192, 1048);
        Card(c, hist);
        Label(c, "LAST 2 MIN", 90, 905, 46, Dim);
        Legend(c, 90, 975, Gold, "LOAD");
        Legend(c, 90, 1030, tColor, "TEMP");
        var graph = new SKRect(420, 860, 2160, 1025);
        Spark(c, graph, st.GpuLoad.ToArray(), 100, Gold);
        Spark(c, graph, st.GpuTemp.ToArray(), 100, tColor.WithAlpha(220));
    }

    // ---------------------------------------------------------------- Ryujin AIO: one 2240x2160 canvas
    /// <summary>Draws both AIO screens on one tall canvas; the top half goes to the top screen.</summary>
    public static void Aio(SKCanvas c, DashboardState st)
    {
        Background(c, W, H * 2);
        CpuHalf(c, st);
        c.Save();
        c.Translate(0, H);
        SystemHalf(c, st);
        c.Restore();
    }

    private static void CpuHalf(SKCanvas c, DashboardState st)
    {
        var s = st.Now;
        Label(c, "RYZEN 9 9950X3D2", 60, 100, 68, Gold, bold: true);
        Label(c, "ROG RYUJIN 360  ·  EDITION 20", W - 60, 100, 46, Dim, SKTextAlign.Right);

        var temp = new SKRect(48, 140, 788, 1040);
        Card(c, temp, "CPU TEMP");
        var tColor = Heat(s.CpuTemp, 35, 70, 90);
        Gauge(c, new SKPoint(418, 560), 250, 44, st.Ease("cpuT", s.CpuTemp / 95f), tColor);
        Value(c, F0(s.CpuTemp), "°C", 418, 625, 200, Text, SKTextAlign.Center);
        Label(c, "CCD1", 110, 920, 50, Dim);
        Value(c, F0(s.Ccd1), "°", 230, 920, 76, Heat(s.Ccd1, 35, 70, 90));
        Label(c, "CCD2", 430, 920, 50, Dim);
        Value(c, F0(s.Ccd2), "°", 550, 920, 76, Heat(s.Ccd2, 35, 70, 90));

        var stats = new SKRect(820, 140, 2192, 520);
        Card(c, stats);
        Stat(c, 880, "POWER", F0(s.CpuPower), "W", st.Ease("cpuP", s.CpuPower / CpuPowerMax), Heat(s.CpuPower, 40, 150, 220));
        Stat(c, 1330, "LOAD", F0(s.CpuLoad), "%", st.Ease("cpuL", s.CpuLoad / 100f), Gold);
        Stat(c, 1780, "CLOCK", float.IsNaN(s.CpuClock) ? "--" : (s.CpuClock / 1000f).ToString("0.00"), "GHz",
            st.Ease("cpuC", s.CpuClock / 5800f), Cool);

        // "CPU Core #n" loads are per logical thread; Windows numbers CCD1's threads first.
        var threads = new SKRect(820, 552, 2192, 1040);
        Card(c, threads, "THREADS");
        int n = s.CoreLoads.Length, half = (n + 1) / 2;
        const float left = 880, right = 2132, top = 640, bottom = 945, groupGap = 60;
        float slot = (right - left - groupGap) / Math.Max(n, 1), bw = slot * 0.6f;
        using var track = new SKPaint { Color = Track, IsAntialias = true };
        for (int i = 0; i < n; i++)
        {
            float x = left + i * slot + (i >= half ? groupGap : 0) + (slot - bw) / 2;
            c.DrawRoundRect(new SKRect(x, top, x + bw, bottom), bw / 2, bw / 2, track);
            float f = st.Ease($"core{i}", s.CoreLoads[i] / 100f);
            if (f > 0.01f)
            {
                using var p = new SKPaint { Color = Heat(s.CoreLoads[i], 0, 50, 100), IsAntialias = true };
                c.DrawRoundRect(new SKRect(x, bottom - Math.Max(bw, f * (bottom - top)), x + bw, bottom), bw / 2, bw / 2, p);
            }
        }
        if (n > 0)
        {
            float groupW = half * slot;
            Label(c, "CCD1", left + groupW / 2, 1010, 48, Dim, SKTextAlign.Center);
            Label(c, "CCD2", left + groupW + groupGap + (n - half) * slot / 2, 1010, 48, Dim, SKTextAlign.Center);
        }
    }

    private static void SystemHalf(SKCanvas c, DashboardState st)
    {
        var s = st.Now;

        var cool = new SKRect(48, 40, 788, 560);
        Card(c, cool, "COOLING");
        Label(c, "PUMP", 110, 220, 50, Dim);
        Value(c, F0(s.PumpRpm), "RPM", 110, 380, 150, Cool);
        Label(c, "RADIATOR FANS", 110, 470, 50, Dim);
        Label(c, string.Join("  ·  ", s.RadiatorFans.Select(F0)) + "  RPM", 110, 530, 56, Text);

        var mem = new SKRect(820, 40, 1500, 560);
        Card(c, mem, "MEMORY");
        Value(c, $"{F1(s.RamUsedGb)}", $"/ {F0(s.RamTotalGb)} GB", 880, 300, 130, Text);
        Bar(c, new SKRect(880, 340, 1440, 380), st.Ease("ram", s.RamUsedGb / s.RamTotalGb), Gold);
        Label(c, "DIMM MAX", 880, 500, 50, Dim);
        Value(c, F0(s.DimmMax), "°C", 1440, 500, 80, Heat(s.DimmMax, 35, 50, 65), SKTextAlign.Right);

        var net = new SKRect(1532, 40, 2192, 560);
        Card(c, net, "NETWORK");
        var (dv, du) = Rate(s.NetDown);
        var (uv, uu) = Rate(s.NetUp);
        Label(c, "DOWN", 1590, 230, 48, Dim);
        Value(c, dv, du, 2140, 230, 86, Cool, SKTextAlign.Right);
        Label(c, "UP", 1590, 340, 48, Dim);
        Value(c, uv, uu, 2140, 340, 86, Gold, SKTextAlign.Right);
        Spark(c, new SKRect(1590, 390, 2140, 525), st.NetDown.ToArray(), Math.Max(st.NetDown.Max(), 1e5f), Cool);

        var drives = new SKRect(48, 592, 1500, 1040);
        Card(c, drives, "NVME TEMPS");
        var names = ShortNames(s.Drives.Select(d => d.Name).ToList());
        for (int i = 0; i < s.Drives.Count && i < 6; i++)
        {
            float x = 110 + (i % 3) * 460, y = 735 + (i / 3) * 170;
            Label(c, names[i], x, y, 46, Dim);
            Value(c, F0(s.Drives[i].Temp), "°C", x, y + 92, 90, Heat(s.Drives[i].Temp, 30, 55, 75));
        }

        var clock = new SKRect(1532, 592, 2192, 1040);
        Card(c, clock);
        Label(c, SceneClock.Now.ToString("HH:mm"), 1862, 850, 220, Text, SKTextAlign.Center, bold: true);
        Label(c, SceneClock.Now.ToString("ddd d MMM").ToUpperInvariant(), 1862, 960, 60, Gold, SKTextAlign.Center);
    }

    // ---------------------------------------------------------------- small building blocks
    private static void Row(SKCanvas c, float left, float right, float y, string label, string value, string unit)
    {
        Label(c, label, left, y, 50, Dim);
        Value(c, value, unit, right, y, 90, Text, SKTextAlign.Right);
    }

    private static void Stat(SKCanvas c, float x, string label, string value, string unit, float frac, SKColor color)
    {
        Label(c, label, x, 220, 50, Dim);
        Value(c, value, unit, x, 380, 140, Text);
        Bar(c, new SKRect(x, 425, x + 360, 460), frac, color);
    }

    private static void Legend(SKCanvas c, float x, float y, SKColor color, string text)
    {
        using var p = new SKPaint { Color = color, IsAntialias = true };
        c.DrawRoundRect(new SKRect(x, y - 30, x + 44, y - 18), 6, 6, p);
        Label(c, text, x + 60, y, 44, Text);
    }

    /// <summary>"Samsung SSD 990 PRO 4TB" -> "990 PRO"; duplicates get a counter.</summary>
    private static List<string> ShortNames(List<string> names)
    {
        var shortNames = names.Select(n =>
        {
            var t = Vendor().Replace(n, "");
            t = Capacity().Replace(t, "").Trim();
            return t.Length == 0 ? n : t.ToUpperInvariant();
        }).ToList();
        var seen = new Dictionary<string, int>();
        for (int i = 0; i < shortNames.Count; i++)
        {
            seen[shortNames[i]] = seen.TryGetValue(shortNames[i], out var k) ? k + 1 : 1;
            if (seen[shortNames[i]] > 1) shortNames[i] += $" #{seen[shortNames[i]]}";
        }
        return shortNames;
    }

    [GeneratedRegex(@"^(Samsung SSD|WD_BLACK|WDC|Crucial|Kingston|Sabrent|Corsair)\s+", RegexOptions.IgnoreCase)]
    private static partial Regex Vendor();

    [GeneratedRegex(@"\s*\d+\s*(TB|GB)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Capacity();
}
