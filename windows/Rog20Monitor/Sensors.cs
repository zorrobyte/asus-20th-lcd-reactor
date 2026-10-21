using LibreHardwareMonitor.Hardware;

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

/// <summary>
/// Reads sensors with LibreHardwareMonitor (through the PawnIO driver; needs admin).
/// The Crosshair X870E Edition 20's Nuvoton NCT6701D is not mapped by LHM yet, so its fans
/// appear as "Fan #n"; <see cref="PumpFan"/> and <see cref="RadiatorFanNames"/> map them.
/// </summary>
public sealed class Sensors : IDisposable
{
    // Board-specific Super I/O mapping (verify against BIOS/HWiNFO names: W_PUMP+, CPU_FAN, CPU_OPT).
    private const string PumpFan = "Fan #6";
    private static readonly string[] RadiatorFanNames = ["Fan #2", "Fan #3"];

    private readonly Computer _pc = new()
    {
        IsCpuEnabled = true,
        IsGpuEnabled = true,
        IsMotherboardEnabled = true,
        IsMemoryEnabled = true,
        IsStorageEnabled = true,
        IsNetworkEnabled = true,
    };

    // Drive temperatures come from SMART, which is slow to query and changes slowly.
    private static readonly TimeSpan StorageInterval = TimeSpan.FromSeconds(5);
    private DateTime _lastStorage = DateTime.MinValue;
    private List<DriveTemp> _drives = [];

    // DIMM temperatures come over SMBus (one PawnIO transaction per module) and move slowly.
    private static readonly TimeSpan DimmInterval = TimeSpan.FromSeconds(2);
    private DateTime _lastDimms = DateTime.MinValue;
    private float _dimmMax = float.NaN;

    public Sensors() => _pc.Open();

    public Snapshot Read()
    {
        var s = new Snapshot();
        bool readStorage = DateTime.UtcNow - _lastStorage >= StorageInterval;
        if (readStorage)
        {
            _lastStorage = DateTime.UtcNow;
            _drives = [];
        }
        float down = 0, up = 0;
        var dimms = new List<float>();
        var cores = new SortedDictionary<int, float>();

        bool readDimms = DateTime.UtcNow - _lastDimms >= DimmInterval;
        if (readDimms) _lastDimms = DateTime.UtcNow;

        foreach (var hw in _pc.Hardware)
        {
            if (hw.HardwareType == HardwareType.Storage && !readStorage) continue;
            // Not shown anywhere: the Radeon iGPU (~6 ms CPU per update) and virtual memory.
            if (hw.HardwareType is HardwareType.GpuAmd or HardwareType.GpuIntel) continue;
            if (hw.HardwareType == HardwareType.Memory && hw.Name == "Virtual Memory") continue;
            bool isDimm = hw.HardwareType == HardwareType.Memory && hw.Name != "Total Memory";
            if (isDimm && !readDimms) continue;
            using (Prof.Measure(isDimm ? "sensor.Memory (DIMM)" : $"sensor.{hw.HardwareType}")) Update(hw);
            switch (hw.HardwareType)
            {
                case HardwareType.GpuNvidia:
                    s.GpuTemp = Get(hw, SensorType.Temperature, "GPU Core");
                    s.GpuMemJunction = Get(hw, SensorType.Temperature, "GPU Memory Junction");
                    s.GpuPower = Get(hw, SensorType.Power, "GPU Package");
                    s.GpuLoad = Get(hw, SensorType.Load, "GPU Core");
                    s.GpuCoreClock = Get(hw, SensorType.Clock, "GPU Core");
                    s.GpuMemClock = Get(hw, SensorType.Clock, "GPU Memory");
                    s.VramUsedMb = Get(hw, SensorType.SmallData, "GPU Memory Used");
                    s.VramTotalMb = Get(hw, SensorType.SmallData, "GPU Memory Total");
                    s.GpuFans = hw.Sensors.Where(x => x.SensorType == SensorType.Fan && x.Value.HasValue)
                        .OrderBy(x => x.Name).Select(x => x.Value!.Value).ToArray();
                    break;

                case HardwareType.Cpu:
                    s.CpuTemp = Get(hw, SensorType.Temperature, "Core (Tctl/Tdie)");
                    s.Ccd1 = Get(hw, SensorType.Temperature, "CCD1 (Tdie)");
                    s.Ccd2 = Get(hw, SensorType.Temperature, "CCD2 (Tdie)");
                    s.CpuPower = Get(hw, SensorType.Power, "Package");
                    s.CpuLoad = Get(hw, SensorType.Load, "CPU Total");
                    s.CpuClock = Get(hw, SensorType.Clock, "Cores (Average)");
                    foreach (var x in hw.Sensors)
                    {
                        // "CPU Core #n" is the per-core load; thread-level sensors carry a suffix.
                        if (x.SensorType == SensorType.Load && x.Value.HasValue && x.Name.StartsWith("CPU Core #")
                            && int.TryParse(x.Name["CPU Core #".Length..], out int n))
                            cores[n] = x.Value.Value;
                    }
                    break;

                case HardwareType.Motherboard:
                    foreach (var sub in hw.SubHardware)
                    {
                        float pump = Get(sub, SensorType.Fan, PumpFan);
                        if (float.IsNaN(pump)) continue; // not the Super I/O chip
                        s.PumpRpm = pump;
                        s.RadiatorFans = RadiatorFanNames.Select(n => Get(sub, SensorType.Fan, n)).ToArray();
                    }
                    break;

                case HardwareType.Memory when hw.Name == "Total Memory":
                    float used = Get(hw, SensorType.Data, "Memory Used");
                    s.RamUsedGb = used;
                    s.RamTotalGb = used + Get(hw, SensorType.Data, "Memory Available");
                    break;

                case HardwareType.Memory:
                    foreach (var x in hw.Sensors)
                        if (x.SensorType == SensorType.Temperature && x.Name.StartsWith("DIMM #") && x.Value.HasValue)
                            dimms.Add(x.Value.Value);
                    break;

                case HardwareType.Storage:
                    float t = Get(hw, SensorType.Temperature, "Composite Temperature");
                    if (float.IsNaN(t)) t = Get(hw, SensorType.Temperature, "Temperature");
                    if (!float.IsNaN(t)) _drives.Add(new DriveTemp(hw.Name, t));
                    break;

                case HardwareType.Network:
                    down += Nz(Get(hw, SensorType.Throughput, "Download Speed"));
                    up += Nz(Get(hw, SensorType.Throughput, "Upload Speed"));
                    break;
            }
        }

        s.Drives = _drives;
        s.CoreLoads = cores.Values.ToArray();
        if (readDimms) _dimmMax = dimms.Count > 0 ? dimms.Max() : float.NaN;
        s.DimmMax = _dimmMax;
        s.NetDown = down;
        s.NetUp = up;
        return s;
    }

    private static void Update(IHardware hw)
    {
        hw.Update();
        foreach (var sub in hw.SubHardware) Update(sub);
    }

    private static float Get(IHardware hw, SensorType type, string name) =>
        hw.Sensors.FirstOrDefault(x => x.SensorType == type && x.Name == name)?.Value ?? float.NaN;

    private static float Nz(float v) => float.IsNaN(v) ? 0 : v;

    public void Dispose() => _pc.Close();
}
