namespace Rog20Monitor;

public sealed record DriveTemp(string Name, float Temp);

/// <summary>One reading of everything the dashboards show. NaN = not available.</summary>
public sealed class Snapshot
{
    public float GpuTemp = float.NaN, GpuMemJunction = float.NaN, GpuPower = float.NaN, GpuLoad = float.NaN;
    public float GpuCoreClock = float.NaN, GpuMemClock = float.NaN, VramUsedMb = float.NaN, VramTotalMb = float.NaN;
    public float[] GpuFans = [];

    public float CpuTemp = float.NaN, Ccd1 = float.NaN, Ccd2 = float.NaN, CpuPower = float.NaN, CpuLoad = float.NaN, CpuClock = float.NaN;
    public float[] CoreLoads = [];

    public float PumpRpm = float.NaN;
    public float[] RadiatorFans = [];

    public float RamUsedGb = float.NaN, RamTotalGb = float.NaN, DimmMax = float.NaN;
    public List<DriveTemp> Drives = [];
    public float NetDown = float.NaN, NetUp = float.NaN; // bytes/s
}

/// <summary>Frame timing of the game in the foreground, for the last second and recent history.</summary>
public sealed class GameFrames
{
    public string Name = "";
    public float Fps = float.NaN, Low1 = float.NaN;         // average and 1% low over the last second
    public float FrameTimeMs = float.NaN, LatencyMs = float.NaN, GpuBusyPct = float.NaN;
    public float[] RecentFrameTimes = [];                    // last ~240 frame times (ms)
    public DateTime Since = DateTime.Now;
}
