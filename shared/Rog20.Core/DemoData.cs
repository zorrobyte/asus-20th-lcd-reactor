namespace Rog20Monitor;

/// <summary>
/// Plausible, slowly drifting readings for when there are no real ones: the control app's gallery while the
/// engine is offline, and the engine itself under <c>ROG20_DEMO</c> (tests without sensors or PresentMon).
/// </summary>
public static class DemoData
{
    /// <summary>A reading at <paramref name="t"/> seconds; smooth in t, so successive calls look live.</summary>
    public static Snapshot Snapshot(double t)
    {
        float W(double period, double phase = 0) => (float)(0.5 + 0.5 * Math.Sin(t * Math.Tau / period + phase));
        float gpuLoad = 25 + 60 * W(47), cpuLoad = 12 + 40 * W(31, 1);
        return new Snapshot
        {
            GpuTemp = 44 + 22 * W(53), GpuMemJunction = 56 + 20 * W(61), GpuPower = 90 + 380 * gpuLoad / 100,
            GpuLoad = gpuLoad, GpuCoreClock = 2310 + 400 * W(23), GpuMemClock = 14001,
            VramUsedMb = 6200 + 9000 * W(97), VramTotalMb = 32607, GpuFans = gpuLoad > 45 ? [1180 + 600 * W(29), 1190 + 600 * W(29)] : [0, 0],
            CpuTemp = 48 + 24 * W(37, 1), Ccd1 = 46 + 24 * W(37, 1.2), Ccd2 = 42 + 20 * W(37, 1.5),
            CpuPower = 45 + 140 * cpuLoad / 100, CpuLoad = cpuLoad, CpuClock = 4700 + 700 * W(19),
            CoreLoads = Enumerable.Range(0, 32).Select(i => Math.Clamp(cpuLoad * (0.3f + 1.4f * W(7 + i % 11, i)), 0, 100)).ToArray(),
            PumpRpm = 2780 + 60 * W(17), RadiatorFans = [980 + 300 * W(41), 990 + 300 * W(41, 0.2), 975 + 300 * W(41, 0.4)],
            RamUsedGb = 27 + 9 * W(83), RamTotalGb = 95.6f, DimmMax = 41 + 5 * W(91),
            Drives = [new("Samsung SSD 9100 PRO 4TB", 38 + 6 * W(71)), new("Samsung SSD 990 PRO 2TB", 41 + 5 * W(67)),
                      new("WD_BLACK SN8100 4TB", 36 + 6 * W(73))],
            NetDown = 2e6f * W(13) * W(5, 2), NetUp = 2e5f * W(11, 1),
        };
    }

    /// <summary>Frame stats of an imaginary game running at around 140 fps.</summary>
    public static GameFrames Game(double t, string name = "Demo Game")
    {
        var frames = Enumerable.Range(0, 240)
            .Select(i => (float)(7.1 + 0.6 * Math.Sin((t * 60 + i) * 0.37) + (i % 37 == 0 ? 3.5 : 0))).ToArray();
        float avg = frames.Average();
        return new GameFrames
        {
            Name = name, Fps = 1000 / avg, Low1 = 1000 / frames.Max(), FrameTimeMs = avg,
            LatencyMs = 18.5f + (float)Math.Sin(t * 0.3), GpuBusyPct = 93 + 4 * (float)Math.Sin(t * 0.2),
            RecentFrameTimes = frames, Since = DateTime.Now.Date.AddHours(DateTime.Now.Hour),
        };
    }
}
