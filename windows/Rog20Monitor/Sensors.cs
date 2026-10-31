using System.Diagnostics;
using LibreHardwareMonitor.Hardware;

namespace Rog20Monitor;

/// <summary>
/// Reads sensors with LibreHardwareMonitor (through the PawnIO driver; needs admin).
/// The Crosshair X870E Edition 20's Nuvoton NCT6701D is not mapped by LHM yet, so its fans
/// appear as "Fan #n"; <see cref="PumpFan"/> and <see cref="RadiatorFanNames"/> map them.
/// </summary>
public sealed class Sensors : IDisposable
{
    // Board-specific Super I/O mapping, from ASUS's fan table for this board (FanInfo.data): Fan #1 CHA_FAN1,
    // #2 CPU_FAN (the radiator fans, with CPU_OPT and AIO_POGO), #3 CHA_FAN2 (the blower), #4/#5 RAD_FAN1/2,
    // #6 W_PUMP+1 (the pump), #7 W_PUMP+2.
    private const string PumpFan = "Fan #6";
    private static readonly string[] RadiatorFanNames = ["Fan #2"];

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
    private float[] _dimmTemps = [];

    // ROG20_DEMO: synthetic readings; LibreHardwareMonitor and its driver are never opened.
    private readonly Stopwatch? _demo = EngineHost.DemoMode != null ? Stopwatch.StartNew() : null;

    private readonly DriveIds _driveIds;

    public Sensors()
    {
        _driveIds = new DriveIds(id => _pc.Hardware.FirstOrDefault(h => h.Identifier.ToString() == id)?.Name);
        if (_demo == null) _pc.Open();
    }

    /// <summary>
    /// Every sensor LibreHardwareMonitor sees, one line each (--list-sensors), for finding names to map; drives also
    /// get their slot and serial aliases (DriveIds.cs), which stay right when drives are added or removed.
    /// </summary>
    public IEnumerable<string> ListAll()
    {
        foreach (var hw in _pc.Hardware.SelectMany(h => new[] { h }.Concat(h.SubHardware)))
        {
            hw.Update();
            foreach (var x in hw.Sensors.OrderBy(x => x.SensorType).ThenBy(x => x.Name))
                yield return $"{hw.HardwareType,-12} {hw.Name,-40} {x.SensorType,-12} {x.Name,-36} {x.Value,-12} {x.Identifier}";
            if (hw.HardwareType == HardwareType.Storage)
                foreach (var alias in _driveIds.AliasesOf(hw.Identifier.ToString()))
                    yield return $"{hw.HardwareType,-12} {hw.Name,-40} {"Alias",-12} {"(stable name; append /temperature/0)",-36} {"",-12} {alias}";
        }
    }

    /// <summary>The LibreHardwareMonitor tree, for fan control (FanController.cs); null in demo mode.</summary>
    public Computer? Computer => _demo == null ? _pc : null;

    private Dictionary<string, ISensor>? _byId;
    private DateTime _byIdBuilt;

    /// <summary>
    /// The value <see cref="Read"/> last left in a sensor, by identifier as --list-sensors prints it
    /// ("/amdcpu/0/temperature/2"); NaN if there's no such sensor or it has no value. Not thread-safe against
    /// <see cref="Read"/>: call it from the sensor loop.
    /// </summary>
    public float Value(string identifier) => TryValue(identifier, out var v) ? v : float.NaN;

    /// <summary>
    /// Like <see cref="Value"/>, but says whether the sensor exists at all: true with NaN is a sensor that's there
    /// but has no reading, false is no such sensor (or a drive alias that matches no drive). Fan control tells the
    /// two apart (Cooling.cs, <see cref="CurveSensors"/>).
    /// </summary>
    public bool TryValue(string identifier, out float value)
    {
        value = float.NaN;
        if (_demo != null) return false;
        if (_driveIds.Resolve(identifier.Trim()) is not { } id) return false;
        // Rebuilt when an unknown id is asked for (hardware appeared late), at most every 10 s.
        if (_byId == null || !_byId.ContainsKey(id) && DateTime.UtcNow - _byIdBuilt > TimeSpan.FromSeconds(10))
        {
            _byIdBuilt = DateTime.UtcNow;
            _byId = _pc.Hardware.SelectMany(h => new[] { h }.Concat(h.SubHardware)).SelectMany(h => h.Sensors)
                .GroupBy(x => x.Identifier.ToString()).ToDictionary(g => g.Key, g => g.First());
        }
        if (!_byId.TryGetValue(id, out var sensor)) return false;
        if (sensor.Value is { } v) value = v;
        return true;
    }

    public Snapshot Read()
    {
        if (_demo != null) return DemoData.Snapshot(_demo.Elapsed.TotalSeconds);
        var s = new Snapshot();
        bool readStorage = DateTime.UtcNow - _lastStorage >= StorageInterval;
        if (readStorage)
        {
            _lastStorage = DateTime.UtcNow;
            _drives = [];
        }
        float down = 0, up = 0;
        var dimms = new SortedDictionary<int, float>();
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
                    s.GpuFanDuty = hw.Sensors.Where(x => x.SensorType == SensorType.Control && x.Name.StartsWith("GPU Fan") && x.Value.HasValue)
                        .OrderBy(x => x.Name).Select(x => x.Value!.Value).ToArray();
                    s.GpuVoltage = Get(hw, SensorType.Voltage, "GPU Core Voltage");
                    s.GpuPowerLimitPct = Get(hw, SensorType.Load, "GPU Power");
                    s.GpuMemCtrlLoad = Get(hw, SensorType.Load, "GPU Memory Controller");
                    s.GpuBusLoad = Get(hw, SensorType.Load, "GPU Bus");
                    s.GpuVideoLoad = Get(hw, SensorType.Load, "GPU Video Engine");
                    s.Gpu3dLoad = Get(hw, SensorType.Load, "D3D 3D");
                    // Several engines share these names (one sensor per engine instance): take the busiest.
                    s.GpuEncodeLoad = Max(hw, SensorType.Load, "D3D Video Encode");
                    s.GpuDecodeLoad = Max(hw, SensorType.Load, "D3D Video Decode");
                    s.GpuCopyLoad = Max(hw, SensorType.Load, "D3D Copy");
                    s.PcieRx = Get(hw, SensorType.Throughput, "GPU PCIe Rx");
                    s.PcieTx = Get(hw, SensorType.Throughput, "GPU PCIe Tx");
                    break;

                case HardwareType.Cpu:
                    s.CpuTemp = Get(hw, SensorType.Temperature, "Core (Tctl/Tdie)");
                    s.Ccd1 = Get(hw, SensorType.Temperature, "CCD1 (Tdie)");
                    s.Ccd2 = Get(hw, SensorType.Temperature, "CCD2 (Tdie)");
                    s.CpuPower = Get(hw, SensorType.Power, "Package");
                    s.CpuLoad = Get(hw, SensorType.Load, "CPU Total");
                    s.CpuClock = Get(hw, SensorType.Clock, "Cores (Average)");
                    var corePower = new SortedDictionary<int, float>();
                    var coreVid = new SortedDictionary<int, float>();
                    foreach (var x in hw.Sensors)
                    {
                        // Per physical core: "Core #n (SMU)" power and "Core #n VID" voltage.
                        if (x.Value.HasValue && x.Name.StartsWith("Core #"))
                        {
                            string rest = x.Name["Core #".Length..];
                            int space = rest.IndexOf(' ');
                            if (space > 0 && int.TryParse(rest[..space], out int c))
                            {
                                if (x.SensorType == SensorType.Power && rest.EndsWith("(SMU)")) corePower[c] = x.Value.Value;
                                else if (x.SensorType == SensorType.Voltage && rest.EndsWith("VID")) coreVid[c] = x.Value.Value;
                            }
                        }
                        // "CPU Core #n" is the per-core load; thread-level sensors carry a suffix.
                        if (x.SensorType == SensorType.Load && x.Value.HasValue && x.Name.StartsWith("CPU Core #")
                            && int.TryParse(x.Name["CPU Core #".Length..], out int n))
                            cores[n] = x.Value.Value;
                    }
                    s.CorePowers = corePower.Values.ToArray();
                    s.CoreVids = coreVid.Values.ToArray();
                    break;

                case HardwareType.Motherboard:
                    foreach (var sub in hw.SubHardware)
                    {
                        float pump = Get(sub, SensorType.Fan, PumpFan);
                        if (float.IsNaN(pump)) continue; // not the Super I/O chip
                        s.PumpRpm = pump;
                        s.RadiatorFans = RadiatorFanNames.Select(n => Get(sub, SensorType.Fan, n)).ToArray();
                        s.PumpDuty = Get(sub, SensorType.Control, PumpFan);
                        s.RadiatorFanDuty = RadiatorFanNames.Select(n => Get(sub, SensorType.Control, n)).ToArray();
                    }
                    break;

                case HardwareType.Memory when hw.Name == "Total Memory":
                    float used = Get(hw, SensorType.Data, "Memory Used");
                    s.RamUsedGb = used;
                    s.RamTotalGb = used + Get(hw, SensorType.Data, "Memory Available");
                    break;

                case HardwareType.Memory:
                    foreach (var x in hw.Sensors)
                        if (x.SensorType == SensorType.Temperature && x.Name.StartsWith("DIMM #") && x.Value.HasValue
                            && int.TryParse(x.Name["DIMM #".Length..], out int slot))
                            dimms[slot] = x.Value.Value;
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
        if (readDimms)
        {
            _dimmTemps = dimms.Values.ToArray();
            _dimmMax = dimms.Count > 0 ? dimms.Values.Max() : float.NaN;
        }
        s.DimmMax = _dimmMax;
        s.DimmTemps = _dimmTemps;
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

    private static float Max(IHardware hw, SensorType type, string name) =>
        hw.Sensors.Where(x => x.SensorType == type && x.Name == name && x.Value.HasValue)
            .Select(x => x.Value!.Value).DefaultIfEmpty(float.NaN).Max();

    private static float Nz(float v) => float.IsNaN(v) ? 0 : v;

    public void Dispose()
    {
        if (_demo == null) _pc.Close();
    }
}
