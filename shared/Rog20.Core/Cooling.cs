namespace Rog20Monitor;

/// <summary>One point of a fan curve: at <see cref="T"/> °C, run at <see cref="P"/> percent.</summary>
public sealed class CurvePoint
{
    public double T { get; set; }
    public double P { get; set; }

    public CurvePoint() { }
    public CurvePoint(double t, double p) => (T, P) = (t, p);
}

/// <summary>
/// A temperature-to-duty curve on a LibreHardwareMonitor sensor (its identifier, as --list-sensors shows it), or on
/// the hottest of several (identifiers separated by commas).
/// Drives can be named by M.2 slot or by serial instead of LHM's index, which is the Windows disk number and shifts
/// whenever a drive is added or removed: <c>/nvme/slot:PCIROOT(0)#PCI(0102)#PCI(0000)/temperature/0</c> follows
/// whatever drive sits in that slot (right for a fan that blows over the slot), <c>/nvme/sn:0025_3849_41A0_F049/temperature/0</c>
/// follows the drive wherever it goes. --list-sensors prints both for every drive.
/// Hysteresis as FanControl does it: a rise is followed after <see cref="ResponseUp"/> seconds, a fall only once
/// the temperature has stayed <see cref="HysteresisDown"/> °C lower for <see cref="ResponseDown"/> seconds; a rise
/// that reaches 100 % is followed at once.
/// </summary>
public sealed class FanCurve
{
    public string Name { get; set; } = "";
    public string Sensor { get; set; } = "";
    public List<CurvePoint> Points { get; set; } = [];
    public double HysteresisDown { get; set; } = 3;
    public double ResponseUp { get; set; } = 2;
    public double ResponseDown { get; set; } = 15;
}

/// <summary>
/// One controllable fan header (or GPU fan): the highest of its <see cref="Curves"/>, never below
/// <see cref="MinPercent"/>. A stopped fan restarts at <see cref="StartPercent"/> at least; a target under
/// <see cref="StopPercent"/> stops it. Changes are limited to <see cref="StepUp"/>/<see cref="StepDown"/>
/// percent per second.
/// </summary>
public sealed class FanChannel
{
    public string Name { get; set; } = "";
    public string Control { get; set; } = "";
    public List<string> Curves { get; set; } = [];
    public double MinPercent { get; set; }
    public double StartPercent { get; set; }
    public double StopPercent { get; set; }
    public double StepUp { get; set; } = 100;
    public double StepDown { get; set; } = 100;
}

/// <summary>Fan control by the engine (replacing FanControl). Off until switched on.</summary>
public sealed class FanSettings
{
    public bool Enabled { get; set; }
    public List<FanCurve> Curves { get; set; } = [];
    public List<FanChannel> Channels { get; set; } = [];

    /// <summary>
    /// This rig's tuning, ported from FanControl (2026-10-21): radiator = max(CPU, GPU), blower = max(GPU, the
    /// three 990 PRO slots it reaches), pump on CPU with a 35 % floor, the 5090's three fans on GPU core. The Memory
    /// Q-Fan (EF_FAN, on the board's EC) blows over the RAM and the WD SN850X's slot; it's tuned quiet, as the small
    /// fan whines up high, and the RAM has been stress tested stable up to 75 °C (DDR5 limit 85 °C).
    /// Drives are named by slot: index-based names broke on 2026-10-31, when taking a drive out renumbered the rest
    /// and the blower sat at 100 % on a sensor that no longer existed.
    /// </summary>
    public static FanSettings Rig()
    {
        static List<CurvePoint> P(params double[] xy) => Enumerable.Range(0, xy.Length / 2).Select(i => new CurvePoint(xy[2 * i], xy[2 * i + 1])).ToList();
        const string cpu = "/amdcpu/0/temperature/2", gpu = "/gpu-nvidia/0/temperature/0";
        const string bridge = "PCIROOT(0)#PCI(0201)#PCI(0000)";
        static string Slot(string path) => $"/nvme/slot:{path}/temperature/0";
        FanCurve Nvme(string name, string path) => new()
        {
            Name = $"Blower {name}", Sensor = Slot(path), Points = P(0, 0, 60, 0, 64, 15, 68, 35, 72, 65, 76, 100),
            ResponseUp = 5, ResponseDown = 40,
        };
        return new FanSettings
        {
            Curves =
            [
                new() { Name = "Pump CPU", Sensor = cpu, Points = P(0, 35, 60, 35, 70, 50, 80, 75, 88, 100) },
                new() { Name = "Rad CPU", Sensor = cpu, Points = P(0, 0, 60, 0, 66, 12, 72, 28, 78, 50, 83, 75, 88, 100) },
                new() { Name = "Rad GPU", Sensor = gpu, Points = P(0, 0, 68, 0, 74, 15, 80, 40, 85, 80, 90, 100), ResponseUp = 3, ResponseDown = 20 },
                new() { Name = "Blower GPU", Sensor = gpu, Points = P(0, 0, 58, 0, 64, 15, 70, 30, 76, 55, 82, 85, 86, 100), ResponseUp = 3, ResponseDown = 20 },
                Nvme("990 A", $"{bridge}#PCI(0000)#PCI(0000)#PCI(0400)#PCI(0000)"),
                Nvme("990 B", $"{bridge}#PCI(0800)#PCI(0000)#PCI(0800)#PCI(0000)#PCI(0400)#PCI(0000)"),
                Nvme("990 C", $"{bridge}#PCI(0800)#PCI(0000)#PCI(0800)#PCI(0000)#PCI(0C00)#PCI(0000)"),
                new() { Name = "Q-Fan RAM", Sensor = string.Join(", ", Enumerable.Range(0, 4).Select(i => $"/memory/dimm/{i}/temperature/0")),
                        Points = P(0, 15, 50, 15, 56, 30, 62, 50, 68, 75, 74, 100), ResponseUp = 5, ResponseDown = 30 },
                new() { Name = "Q-Fan NVMe", Sensor = Slot($"{bridge}#PCI(0000)#PCI(0000)#PCI(0C00)#PCI(0000)"),
                        Points = P(0, 0, 55, 0, 62, 25, 68, 50, 74, 80, 78, 100), ResponseUp = 5, ResponseDown = 40 },
                new() { Name = "GPU Core Fans", Sensor = gpu, Points = P(0, 0, 60, 0, 64, 22, 70, 40, 75, 60, 80, 85, 84, 100), ResponseUp = 3, ResponseDown = 20 },
            ],
            Channels =
            [
                new() { Name = "Radiator fans", Control = "/lpc/nct6701d/0/control/1", Curves = ["Rad CPU", "Rad GPU"], StepUp = 25, StepDown = 4 },
                new() { Name = "Blower", Control = "/lpc/nct6701d/0/control/2", Curves = ["Blower GPU", "Blower 990 A", "Blower 990 B", "Blower 990 C"],
                        StartPercent = 13, StopPercent = 7, StepUp = 30, StepDown = 5 },
                new() { Name = "Pump", Control = "/lpc/nct6701d/0/control/5", Curves = ["Pump CPU"], MinPercent = 35, StepUp = 20, StepDown = 2 },
                new() { Name = "Memory Q-Fan", Control = "/asus-ec/0/control/0", Curves = ["Q-Fan RAM", "Q-Fan NVMe"], StepUp = 10, StepDown = 2 },
                .. Enumerable.Range(1, 3).Select(i => new FanChannel
                {
                    Name = $"5090 fan {i}", Control = $"/gpu-nvidia/0/control/{i}", Curves = ["GPU Core Fans"],
                    StartPercent = 9, StopPercent = 6, StepUp = 50, StepDown = 8,
                }),
            ],
        };
    }

    public FanSettings Normalize()
    {
        Curves ??= [];
        Channels ??= [];
        Curves.RemoveAll(c => c == null || string.IsNullOrWhiteSpace(c.Name));
        Channels.RemoveAll(c => c == null || string.IsNullOrWhiteSpace(c.Control));
        foreach (var c in Curves)
        {
            c.Points ??= [];
            c.Points.RemoveAll(p => p == null);
            foreach (var p in c.Points) p.P = Math.Clamp(p.P, 0, 100);
            c.Points.Sort((a, b) => a.T.CompareTo(b.T));
            c.HysteresisDown = Math.Max(0, c.HysteresisDown);
            c.ResponseUp = Math.Max(0, c.ResponseUp);
            c.ResponseDown = Math.Max(0, c.ResponseDown);
        }
        foreach (var ch in Channels)
        {
            ch.Curves ??= [];
            ch.MinPercent = Math.Clamp(ch.MinPercent, 0, 100);
            ch.StartPercent = Math.Clamp(ch.StartPercent, 0, 100);
            ch.StopPercent = Math.Clamp(ch.StopPercent, 0, 100);
            ch.StepUp = Math.Clamp(ch.StepUp, 1, 100);
            ch.StepDown = Math.Clamp(ch.StepDown, 1, 100);
        }
        return this;
    }
}

/// <summary>The curve math, free of hardware so it can be tested on its own.</summary>
public static class FanMath
{
    /// <summary>Linear between points, flat beyond the ends; 100 % for a curve without points.</summary>
    public static double Interp(IReadOnlyList<CurvePoint> pts, double t)
    {
        if (pts.Count == 0) return 100;
        if (t <= pts[0].T) return pts[0].P;
        for (int i = 1; i < pts.Count; i++)
            if (t <= pts[i].T)
            {
                var (a, b) = (pts[i - 1], pts[i]);
                return b.T == a.T ? b.P : a.P + (b.P - a.P) * (t - a.T) / (b.T - a.T);
            }
        return pts[^1].P;
    }

    /// <summary>
    /// What a channel asks for: the highest output of its curves. <paramref name="outputs"/> maps curve names to
    /// their output, or null for a curve left out (<see cref="SensorHealth.Missing"/>). A name with no curve at all
    /// counts as 100 % (a typo must not mean "off"), and so does a channel with no curves, or with every curve left
    /// out (<paramref name="blind"/>): with nothing to go on, run full speed.
    /// </summary>
    public static double ChannelTarget(FanChannel ch, IReadOnlyDictionary<string, double?> outputs, out bool blind)
    {
        blind = false;
        if (ch.Curves.Count == 0) return 100;
        double? best = null;
        foreach (var name in ch.Curves)
        {
            if (!outputs.TryGetValue(name, out var o)) return 100;
            if (o is { } v && !(v <= best)) best = v;
        }
        if (best is { } b) return b;
        blind = true;
        return 100;
    }
}

/// <summary>How a curve's sensor(s) are doing.</summary>
public enum SensorHealth
{
    /// <summary>At least one sensor reads.</summary>
    Ok,
    /// <summary>A sensor stopped reading moments ago: the last reading stands in (a SMART or SMBus hiccup).</summary>
    Held,
    /// <summary>A sensor that was there stopped reading for longer than the hold: the curve asks for full speed.</summary>
    Failed,
    /// <summary>
    /// None of the sensors has existed since the engine started: hardware that's gone (a drive taken out or renumbered)
    /// or a typo. The curve is left out of its channels (a warning says so) rather than pinning them at full speed.
    /// </summary>
    Missing,
}

/// <summary>One sensor of a curve as the hardware has it right now.</summary>
public readonly record struct SensorReading(string Id, bool Exists, float Value);

/// <summary>
/// Turns a curve's sensor readings into one temperature, telling a sensor that has gone away mid-run (fail safe:
/// full speed) from one that was never there (leave the curve out). Free of hardware so it can be tested on its own.
/// </summary>
public sealed class CurveSensors
{
    /// <summary>How long the last good reading stands in for a sensor that stopped reading.</summary>
    public const double HoldSeconds = 10;

    private readonly HashSet<string> _seen = [];
    private float _lastGood = float.NaN;
    private double _lastGoodAt = double.NegativeInfinity;

    public SensorHealth Health { get; private set; } = SensorHealth.Ok;

    /// <summary>Sensors of the list that have never existed this run (for the warning).</summary>
    public IReadOnlyList<string> Missing { get; private set; } = [];

    /// <summary>
    /// The hottest reading, or the held one; NaN when the curve should go to full speed (<see cref="SensorHealth.Failed"/>)
    /// or be left out (<see cref="SensorHealth.Missing"/>). In a list, members that don't read are skipped as long as
    /// another one reads (one DIMM's SMBus read failing must not spin the fan up).
    /// </summary>
    public float Temp(IReadOnlyList<SensorReading> readings, double now)
    {
        float max = float.NaN;
        foreach (var r in readings)
        {
            if (r.Exists) _seen.Add(r.Id);
            if (r.Exists && !float.IsNaN(r.Value) && !(r.Value <= max)) max = r.Value;
        }
        Missing = readings.Where(r => !r.Exists && !_seen.Contains(r.Id)).Select(r => r.Id).ToList();
        if (!float.IsNaN(max))
        {
            (_lastGood, _lastGoodAt, Health) = (max, now, SensorHealth.Ok);
            return max;
        }
        if (readings.Count == 0 || readings.All(r => !_seen.Contains(r.Id)))
        {
            Health = SensorHealth.Missing;
            return float.NaN;
        }
        if (!float.IsNaN(_lastGood) && now - _lastGoodAt <= HoldSeconds)
        {
            Health = SensorHealth.Held;
            return _lastGood;
        }
        Health = SensorHealth.Failed;
        return float.NaN;
    }

    /// <summary>The sensor identifiers of a curve: one, or a comma-separated list.</summary>
    public static string[] Ids(string sensor) => sensor.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
}

/// <summary>A curve's hysteresis state: which temperature it currently follows.</summary>
public sealed class CurveState
{
    private double? _used;
    private int _pendingDir;
    private double _pendingSince;

    public double UsedTemp => _used ?? double.NaN;

    /// <summary>The curve's output in percent at time <paramref name="now"/> (seconds); NaN temperature gives 100.</summary>
    public double Eval(FanCurve c, double temp, double now)
    {
        if (double.IsNaN(temp)) { _used = null; return 100; }
        if (_used is not { } used) { _used = temp; return FanMath.Interp(c.Points, temp); }
        int dir = temp > used ? 1 : temp <= used - c.HysteresisDown ? -1 : 0;
        if (dir > 0 && FanMath.Interp(c.Points, temp) >= 100) { _used = temp; _pendingDir = 0; } // full speed: no waiting
        else if (dir == 0) _pendingDir = 0;
        else
        {
            if (_pendingDir != dir) { _pendingDir = dir; _pendingSince = now; }
            if (now - _pendingSince >= (dir > 0 ? c.ResponseUp : c.ResponseDown)) { _used = temp; _pendingDir = 0; }
        }
        return FanMath.Interp(c.Points, _used.Value);
    }
}

/// <summary>A channel's output state: start/stop thresholds, floor and step limits.</summary>
public sealed class ChannelState
{
    public double Duty { get; private set; } = double.NaN;

    /// <summary>
    /// Steps toward <paramref name="target"/> (the highest curve output) over <paramref name="dt"/> seconds.
    /// The first call jumps straight to the target.
    /// </summary>
    public double Step(FanChannel ch, double target, double dt)
    {
        target = Math.Clamp(double.IsNaN(target) ? 100 : target, 0, 100);
        if (target < ch.StopPercent) target = 0;
        target = Math.Max(target, ch.MinPercent);
        if (double.IsNaN(Duty)) return Duty = target;
        double next;
        if (Duty <= 0 && target > 0) next = Math.Max(target, ch.StartPercent); // spin-up: no ramp, at least the start duty
        else if (target > Duty) next = Math.Min(target, Duty + ch.StepUp * dt);
        else next = Math.Max(target, Duty - ch.StepDown * dt);
        if (next > 0 && next < ch.StopPercent && target == 0) next = 0; // ramping down past the stop point: stop
        return Duty = next;
    }
}
