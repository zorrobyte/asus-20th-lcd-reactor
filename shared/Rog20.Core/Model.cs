namespace Rog20Monitor;

public sealed record DriveTemp(string Name, float Temp);

/// <summary>One reading of everything the dashboards show. NaN = not available.</summary>
public sealed class Snapshot
{
    public float GpuTemp = float.NaN, GpuMemJunction = float.NaN, GpuPower = float.NaN, GpuLoad = float.NaN;
    public float GpuCoreClock = float.NaN, GpuMemClock = float.NaN, VramUsedMb = float.NaN, VramTotalMb = float.NaN;
    public float[] GpuFans = [];
    /// <summary>GPU fan duty, % (one per fan, same order as <see cref="GpuFans"/>).</summary>
    public float[] GpuFanDuty = [];
    /// <summary>Core voltage (V) and board power as % of the power limit.</summary>
    public float GpuVoltage = float.NaN, GpuPowerLimitPct = float.NaN;
    /// <summary>Engine loads, %: memory controller, PCIe bus, video engine, 3D, encode, decode, copy.</summary>
    public float GpuMemCtrlLoad = float.NaN, GpuBusLoad = float.NaN, GpuVideoLoad = float.NaN, Gpu3dLoad = float.NaN,
        GpuEncodeLoad = float.NaN, GpuDecodeLoad = float.NaN, GpuCopyLoad = float.NaN;
    /// <summary>PCIe traffic, bytes/s, as seen by the GPU (Rx = host to GPU).</summary>
    public float PcieRx = float.NaN, PcieTx = float.NaN;

    public float CpuTemp = float.NaN, Ccd1 = float.NaN, Ccd2 = float.NaN, CpuPower = float.NaN, CpuLoad = float.NaN, CpuClock = float.NaN;
    public float[] CoreLoads = [];
    /// <summary>Per physical core (16): power (W, from the SMU) and voltage ID (V).</summary>
    public float[] CorePowers = [], CoreVids = [];

    public float PumpRpm = float.NaN;
    public float[] RadiatorFans = [];
    /// <summary>Fan header duty, %: pump and radiator fans (same order as <see cref="RadiatorFans"/>).</summary>
    public float PumpDuty = float.NaN;
    public float[] RadiatorFanDuty = [];

    public float RamUsedGb = float.NaN, RamTotalGb = float.NaN, DimmMax = float.NaN;
    /// <summary>Each DIMM's temperature, by slot.</summary>
    public float[] DimmTemps = [];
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
    public float[] RecentDisplayTimes = [];                  // the same frames' on-screen durations (ms); empty if unknown
    public DateTime Since = DateTime.Now;
}
