using SkiaSharp;
using static Rog20Monitor.Gfx;

namespace Rog20Monitor;

/// <summary>Game mode: shown while a game owns the foreground window (see <see cref="FrameStats"/>).</summary>
public static partial class Panels
{
    // ---------------------------------------------------------------- Astral RTX 5090 panel
    public static void GameGpu(SKCanvas c, DashboardState st, GameFrames g)
    {
        var s = st.Now;
        Background(c, W, H);
        string since = "GAME  ·  " + Elapsed(g.Since);
        float sinceW = Label(c, since, W - 60, 100, 56, Dim, SKTextAlign.Right);
        // Long store names ("Metal Gear Solid - Master Collection Version") shrink to the space left of it.
        string name = g.Name.ToUpperInvariant();
        float room = W - 60 - sinceW - 60 - 60, size = 68, w = TextWidth(name, size, bold: true);
        if (w > room) size = Math.Max(40, size * room / w);
        Label(c, name, 60, 100, size, Gold, bold: true);

        var fps = new SKRect(48, 140, 1100, 800);
        Card(c, fps, "FPS");
        Label(c, F0(g.Fps), 574, 560, 380, FpsColor(g.Fps), SKTextAlign.Center, bold: true);
        Label(c, "1% LOW", 120, 735, 50, Dim);
        Value(c, F0(g.Low1), "fps", 330, 735, 84, FpsColor(g.Low1));
        Label(c, "FRAME", 640, 735, 50, Dim);
        Value(c, F1(g.FrameTimeMs), "ms", 820, 735, 84, Text);

        var gpu = new SKRect(1132, 140, 2192, 800);
        Card(c, gpu, "RTX 5090");
        Row(c, 1190, 2140, 330, "TEMP", F0(s.GpuTemp), "°C");
        Row(c, 1190, 2140, 440, "POWER", F0(s.GpuPower), "W");
        Row(c, 1190, 2140, 550, "LOAD", F0(s.GpuLoad), "%");
        Row(c, 1190, 2140, 660, "GPU BUSY", F0(g.GpuBusyPct), "%");
        Bar(c, new SKRect(1190, 697, 2140, 733), st.Ease("gGpuBusy", g.GpuBusyPct / 100f), Gold);

        FrameTimeGraph(c, new SKRect(48, 832, 2192, 1048), g);
    }

    // ---------------------------------------------------------------- Ryujin AIO (one 2240x2160 canvas)
    public static void GameAio(SKCanvas c, DashboardState st, GameFrames g)
    {
        var s = st.Now;
        Background(c, W, H * 2);

        // Top screen: CPU, which is what limits a game when the GPU is not busy.
        Label(c, "RYZEN 9 9950X3D2", 60, 100, 68, Gold, bold: true);
        Label(c, BoundLabel(g), W - 60, 100, 56, g.GpuBusyPct >= 90 ? Cool : Hot, SKTextAlign.Right, bold: true);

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
        float maxThread = s.CoreLoads.Length > 0 ? s.CoreLoads.Max() : float.NaN;
        Stat(c, 1780, "BUSIEST THREAD", F0(maxThread), "%", st.Ease("cpuMax", maxThread / 100f), Heat(maxThread, 0, 60, 100));

        var hist = new SKRect(820, 552, 2192, 1040);
        Card(c, hist, "FPS  ·  LAST 2 MIN");
        float fpsMax = Math.Max(60, st.Fps.Max() * 1.15f);
        Spark(c, new SKRect(880, 640, 2132, 990), st.Fps.ToArray(), fpsMax, Gold);
        Label(c, F0(fpsMax), 2132, 690, 44, Dim, SKTextAlign.Right);

        // Bottom screen: latency, pacing and cooling.
        c.Save();
        c.Translate(0, H);
        var lat = new SKRect(48, 40, 788, 560);
        Card(c, lat, "LATENCY");
        Value(c, F1(g.LatencyMs), "ms", 110, 330, 170, Text);
        Label(c, "PRESENT TO DISPLAY", 110, 470, 48, Dim);

        var pace = new SKRect(820, 40, 2192, 560);
        Card(c, pace, "FRAME PACING");
        var (variation, level) = Pacing(g);
        var paceColor = level == 0 ? Cool : level == 1 ? Gold : Hot;
        Label(c, "VARIATION", 880, 260, 50, Dim);
        Value(c, F0(variation), "%", 880, 400, 140, paceColor);
        Label(c, level == 0 ? "SMOOTH" : level == 1 ? "SOME STUTTER" : "STUTTERING", 880, 500, 56, paceColor, bold: true);
        Spark(c, new SKRect(1420, 150, 2140, 500), g.RecentFrameTimes, Math.Max(20, g.RecentFrameTimes.DefaultIfEmpty(0).Max() * 1.2f), Gold);

        var cool = new SKRect(48, 592, 1500, 1040);
        Card(c, cool, "COOLING");
        Label(c, "PUMP", 110, 760, 50, Dim);
        Value(c, F0(s.PumpRpm), "RPM", 110, 900, 120, Cool);
        Label(c, "RADIATOR", 760, 760, 50, Dim);
        Label(c, string.Join("  ·  ", s.RadiatorFans.Select(F0)), 760, 880, 90, Text, bold: true);
        Label(c, "RPM", 760, 960, 48, Dim);

        var clock = new SKRect(1532, 592, 2192, 1040);
        Card(c, clock);
        Label(c, SceneClock.Now.ToString("HH:mm"), 1862, 850, 220, Text, SKTextAlign.Center, bold: true);
        Label(c, Elapsed(g.Since) + " PLAYED", 1862, 960, 56, Gold, SKTextAlign.Center);
        c.Restore();
    }

    // ---------------------------------------------------------------- helpers
    private static void FrameTimeGraph(SKCanvas c, SKRect r, GameFrames g)
    {
        Card(c, r);
        Label(c, "FRAME TIME", r.Left + 42, r.Top + 73, 46, Dim);
        float max = Math.Max(20, g.RecentFrameTimes.DefaultIfEmpty(0).Max() * 1.2f);
        Label(c, $"{max:0} ms", r.Left + 42, r.Top + 140, 44, Dim);
        Spark(c, new SKRect(r.Left + 372, r.Top + 28, r.Right - 32, r.Bottom - 23), g.RecentFrameTimes, max, Gold);
    }

    private static SKColor FpsColor(float fps) =>
        float.IsNaN(fps) ? Dim : fps >= 100 ? Cool : fps >= 60 ? Gold : Hot;

    private static string BoundLabel(GameFrames g) =>
        float.IsNaN(g.GpuBusyPct) ? "" : g.GpuBusyPct >= 90 ? "GPU BOUND" : "CPU / ENGINE BOUND";

    /// <summary>
    /// How evenly frames reach the screen: the typical change between consecutive frames as a percentage of the
    /// typical frame time, and a verdict (0 smooth, 1 some stutter, 2 stuttering). Uses how long each frame was
    /// on screen (what you see; the CPU's present-to-present time is noisier than the picture), the median so one
    /// loading hitch doesn't condemn the whole window, and a relative scale so 60 and 240 fps are judged alike.
    /// Several outright hitches (a frame over 2.5x the median) push the verdict up a level.
    /// </summary>
    private static (float Variation, int Level) Pacing(GameFrames g)
    {
        var ft = g.RecentDisplayTimes.Length >= 30 ? g.RecentDisplayTimes : g.RecentFrameTimes;
        if (ft.Length < 2) return (float.NaN, 0);
        float typical = Median(ft);
        if (typical <= 0) return (float.NaN, 0);
        var steps = new float[ft.Length - 1];
        for (int i = 1; i < ft.Length; i++) steps[i - 1] = Math.Abs(ft[i] - ft[i - 1]);
        float variation = Median(steps) / typical * 100f;
        int level = variation < 10 ? 0 : variation < 25 ? 1 : 2;
        if (level < 2 && ft.Count(v => v > typical * 2.5f) >= 3) level++;
        return (variation, level);
    }

    private static float Median(float[] v)
    {
        var s = (float[])v.Clone();
        Array.Sort(s);
        return s[s.Length / 2];
    }

    private static string Elapsed(DateTime since)
    {
        var t = SceneClock.Now - since;
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }
}
