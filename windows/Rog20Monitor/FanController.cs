using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using LibreHardwareMonitor.Hardware;

namespace Rog20Monitor;

/// <summary>
/// Fan control from the engine's own sensor loop (replacing FanControl): curves from settings.json
/// (<see cref="FanSettings"/>, Cooling.cs), written through LibreHardwareMonitor's controls on the same
/// <see cref="Computer"/> that <see cref="Sensors"/> reads, so there's one owner of the hardware.
///
/// Handing back: the Nuvoton chip has no watchdog. A channel switched to manual stays at its last duty when the
/// controlling process dies (measured on this board: force-killing FanControl left the radiator at 5 % for good,
/// while untouched headers kept following the BIOS). So:
///   - a clean exit or switching fan control off puts every channel back into the BIOS's own mode;
///   - the BIOS mode of each header is remembered in %ProgramData%\Rog20Monitor\fan-defaults.json, because a
///     channel found already in manual mode (after a crash, or taken from FanControl) can't tell us what it was;
///   - a watchdog process (<c>--fan-watchdog PID</c>, <see cref="RunWatchdog"/>) waits for the engine to exit and,
///     if it died still holding fans (fans-owned-PID.json left behind), hands them back the same way. It's started through WMI, outside the
///     scheduled task's job object, so ending the task doesn't take the watchdog with it.
/// GPU fans need no remembered state: NvAPI's "auto" policy restores the card's own curve.
///
/// EF_FAN (the Memory Q-Fan header) isn't on the Nuvoton chip but on the board's embedded controller
/// (<see cref="AsusEc"/>, control <c>/asus-ec/0/control/0</c>): it gets a flat EC curve at our duty, written only when
/// the duty byte changes and checked every 30 s (the BIOS may load its own curve again, after a resume say). Handing
/// back writes the curve that was there before (remembered in fan-defaults.json too), else the BIOS default.
/// </summary>
public sealed class FanController : IDisposable
{
    private static readonly string StateDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Rog20Monitor");
    private static readonly string DefaultsPath = Path.Combine(StateDir, "fan-defaults.json");
    // Per engine process, so a test instance (--fans-test) and the real engine never clear each other's.
    private static string OwnedPath(int pid) => Path.Combine(StateDir, $"fans-owned-{pid}.json");

    private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;

    private readonly Sensors _sensors;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Dictionary<string, CurveState> _curveStates = [];
    private readonly Dictionary<string, CurveSensors> _curveSensors = [];
    private readonly Dictionary<string, string> _loggedHealth = [];
    private readonly Dictionary<string, ChannelState> _channelStates = [];
    private readonly Dictionary<string, ISensor> _owned = []; // control identifier -> its sensor (sensor.Control is the IControl)
    private readonly Dictionary<string, int> _forced = [];
    private const string EcPrefix = "/asus-ec/";
    private AsusEc? _ec;
    private double _ecRetryAt;
    private readonly HashSet<string> _ecOwned = [];
    private readonly Dictionary<string, byte> _ecWritten = [];
    private readonly Dictionary<string, double> _ecChecked = [];
    private readonly object _statusGate = new();
    private FanSettings? _pending;
    private FanSettings _settings = new();
    private FanStatus _status = new();
    private double _lastTick = double.NaN;
    private Process? _watchdog;
    private bool _disposed;

    public FanController(Sensors sensors, FanSettings settings)
    {
        _sensors = sensors;
        _pending = settings;
    }

    /// <summary>New settings; picked up by the next <see cref="Tick"/> on the sensor loop's thread.</summary>
    public void Apply(FanSettings settings) => Volatile.Write(ref _pending, settings);

    public FanStatus Status()
    {
        lock (_statusGate) return _status;
    }

    /// <summary>Called from the sensor loop after every read; does its work once a second.</summary>
    public void Tick()
    {
        if (_disposed) return;
        double now = _clock.Elapsed.TotalSeconds;
        if (Interlocked.Exchange(ref _pending, null) is { } next)
        {
            _settings = next;
            // Channels no longer listed (or everything, when switched off) go back to the BIOS.
            foreach (var id in _owned.Keys.Concat(_ecOwned).Where(id => !next.Enabled || next.Channels.All(c => c.Control != id)).ToList()) Release(id);
            if (!next.Enabled) _channelStates.Clear();
            Console.WriteLine($"{DateTime.Now:HH:mm:ss} fans: " + (next.Enabled ? $"controlling {next.Channels.Count} channels" : "off (BIOS/driver control)"));
        }
        if (!double.IsNaN(_lastTick) && now - _lastTick < 0.95) return;
        double dt = double.IsNaN(_lastTick) ? 1 : Math.Min(now - _lastTick, 5);
        _lastTick = now;

        var s = _settings;
        var status = new FanStatus { Active = s.Enabled && _sensors.Computer != null };
        if (_sensors.Computer == null) status.Error = "no hardware access (demo mode)";
        var outputs = new Dictionary<string, double?>();
        var warnings = new List<string>();
        foreach (var c in s.Curves)
        {
            if (!_curveStates.TryGetValue(c.Name, out var cs)) _curveStates[c.Name] = cs = new CurveState();
            // Keyed by name and sensor text, so editing a curve's sensor starts its "seen" bookkeeping afresh.
            string key = c.Name + "\n" + c.Sensor;
            if (!_curveSensors.TryGetValue(key, out var sens)) _curveSensors[key] = sens = new CurveSensors();
            var readings = CurveSensors.Ids(c.Sensor).Select(id => _sensors.TryValue(id, out var v) ? new SensorReading(id, true, v) : new SensorReading(id, false, float.NaN)).ToList();
            float temp = sens.Temp(readings, now);
            var cstat = new FanCurveStatus { Name = c.Name, Sensor = c.Sensor, Temp = temp, Health = sens.Health.ToString().ToLowerInvariant() };
            if (sens.Health == SensorHealth.Missing)
            {
                outputs[c.Name] = null;
                warnings.Add($"curve \"{c.Name}\" left out: no sensor {string.Join(", ", sens.Missing)}");
            }
            else
            {
                double output = cs.Eval(c, temp, now);
                outputs[c.Name] = output;
                (cstat.Used, cstat.Output) = ((float)cs.UsedTemp, (float)output);
                if (sens.Health == SensorHealth.Failed) warnings.Add($"curve \"{c.Name}\": sensor stopped reading, full speed");
                else if (sens.Missing.Count > 0) warnings.Add($"curve \"{c.Name}\": no sensor {string.Join(", ", sens.Missing)} (using the rest of its list)");
            }
            LogHealth(c.Name, sens);
            status.Curves.Add(cstat);
        }
        foreach (var key in _curveSensors.Keys.Where(k => s.Curves.All(c => c.Name + "\n" + c.Sensor != k)).ToList()) _curveSensors.Remove(key);
        var errors = new List<string>();
        foreach (var ch in s.Channels)
        {
            double target = FanMath.ChannelTarget(ch, outputs, out bool blind);
            if (blind) warnings.Add($"{ch.Name}: none of its curves has a sensor, full speed");
            var cst = new FanChannelStatus { Name = ch.Name, Control = ch.Control, Target = (float)target };
            if (ch.Control.StartsWith(EcPrefix))
            {
                TickEc(ch, target, dt, now, s.Enabled, cst, errors);
                status.Channels.Add(cst);
                continue;
            }
            var sensor = FindControl(ch.Control);
            cst.Rpm = _sensors.Value(ch.Control.Replace("/control/", "/fan/"));
            if (sensor?.Control is not { } control)
            {
                if (s.Enabled) errors.Add($"{ch.Name}: no control {ch.Control}");
            }
            else
            {
                cst.Reported = sensor.Value ?? float.NaN;
                if (s.Enabled)
                {
                    if (!_channelStates.TryGetValue(ch.Control, out var state)) _channelStates[ch.Control] = state = new ChannelState();
                    double duty = state.Step(ch, target, dt);
                    cst.Duty = (float)duty;
                    try { Write(ch.Control, sensor, control, (float)duty); }
                    catch (Exception e) { errors.Add($"{ch.Name}: {e.Message}"); }
                }
            }
            status.Channels.Add(cst);
        }
        if (errors.Count > 0) status.Error = string.Join("; ", errors);
        if (warnings.Count > 0 && s.Enabled) status.Warning = string.Join("; ", warnings);
        lock (_statusGate) _status = status;
    }

    /// <summary>Logs a curve's sensor health when it changes (not every second).</summary>
    private void LogHealth(string curve, CurveSensors sens)
    {
        string now = sens.Health + (sens.Missing.Count > 0 ? " missing " + string.Join(", ", sens.Missing) : "");
        if (_loggedHealth.TryGetValue(curve, out var was) ? was == now : now == nameof(SensorHealth.Ok)) return;
        _loggedHealth[curve] = now;
        string what = sens.Health switch
        {
            SensorHealth.Ok when sens.Missing.Count > 0 => $"reading, but no sensor {string.Join(", ", sens.Missing)} (left out of its list)",
            SensorHealth.Ok => "sensor reading again",
            SensorHealth.Held => $"sensor stopped reading; holding the last reading for {CurveSensors.HoldSeconds:0} s",
            SensorHealth.Failed => "sensor stopped reading; full speed until it's back",
            _ => $"no sensor {string.Join(", ", sens.Missing)} (gone, renumbered or a typo; see --list-sensors); curve left out of its channels",
        };
        Console.WriteLine($"{DateTime.Now:HH:mm:ss} fans: curve \"{curve}\": {what}");
    }

    // ---------------------------------------------------------------- the embedded controller (EF_FAN)

    /// <summary>The EC fan index behind a control identifier; only EF_FAN so far.</summary>
    private static byte? EcFan(string id) => id == EcPrefix + "0/control/0" ? AsusEc.EfFan : null;

    private void TickEc(FanChannel ch, double target, double dt, double now, bool enabled, FanChannelStatus cst, List<string> errors)
    {
        if (EcFan(ch.Control) is not { } fan) { errors.Add($"{ch.Name}: no EC fan {ch.Control}"); return; }
        if (_ec == null && now >= _ecRetryAt)
        {
            try { _ec = new AsusEc(); }
            catch (Exception e) { _ecRetryAt = now + 30; errors.Add($"{ch.Name}: EC: {e.Message}"); return; }
        }
        if (_ec == null) return;
        string id = ch.Control;
        try
        {
            cst.Rpm = _ec.Rpm();
            if (!enabled) return;
            if (!_channelStates.TryGetValue(id, out var state)) _channelStates[id] = state = new ChannelState();
            double duty = state.Step(ch, target, dt);
            cst.Duty = (float)duty;
            byte d = (byte)Math.Round(duty * 255 / 100);
            if (_ecOwned.Add(id))
            {
                var before = _ec.ReadCurve(fan);
                if (!AsusEc.IsFlat(before))
                {
                    var known = LoadDefaults();
                    known[id] = before.SelectMany(p => new[] { p.T, p.Duty }).ToArray();
                    SaveDefaults(known);
                }
                SaveOwned();
                EnsureWatchdog();
                Console.WriteLine($"{DateTime.Now:HH:mm:ss} fans: took {id} at {duty:0} % (EC curve was {string.Join(" ", before.Select(p => $"{p.T}:{p.Duty}"))})");
            }
            if (_ecWritten.TryGetValue(id, out var written) && written == d)
            {
                cst.Reported = written * 100 / 255f;
                if (now - _ecChecked.GetValueOrDefault(id) < 30) return;
                _ecChecked[id] = now;
                if (_ec.ReadCurve(fan).SequenceEqual(AsusEc.Flat(d))) return;
                Console.WriteLine($"{DateTime.Now:HH:mm:ss} fans: {id}: the EC curve was changed (the BIOS, after a resume?); writing it again");
            }
            _ecWritten.Remove(id);
            if (!_ec.WriteCurve(fan, AsusEc.Flat(d))) { errors.Add($"{ch.Name}: EC curve didn't read back as written"); return; }
            _ecWritten[id] = d;
            _ecChecked[id] = now;
            cst.Reported = d * 100 / 255f;
        }
        catch (Exception e)
        {
            errors.Add($"{ch.Name}: EC: {e.Message}");
            _ecWritten.Remove(id); // unknown now: write again next time
        }
    }

    /// <summary>The curve to give an EC fan back: what was there before we took it, else the BIOS default.</summary>
    private static (byte T, byte Duty)[] EcOriginal(string id, Dictionary<string, byte[]> known) =>
        known.TryGetValue(id, out var b) && b.Length == 8 ? Enumerable.Range(0, 4).Select(i => (b[2 * i], b[2 * i + 1])).ToArray() : AsusEc.BiosCurve;

    private ISensor? FindControl(string identifier)
    {
        var pc = _sensors.Computer;
        if (pc == null) return null;
        if (_owned.TryGetValue(identifier, out var owned)) return owned;
        return pc.Hardware.SelectMany(h => new[] { h }.Concat(h.SubHardware)).SelectMany(h => h.Sensors)
            .FirstOrDefault(x => x.SensorType == SensorType.Control && x.Identifier.ToString() == identifier);
    }

    private void Write(string id, ISensor sensor, IControl control, float duty)
    {
        // NVIDIA clamps a manual 0 % to its minimum (30 %, ~500 rpm here); only the driver's own policy stops the
        // fans. So 0 % on a GPU fan means "auto", which idles at zero RPM, and anything above takes it back.
        bool park = duty <= 0 && sensor.Hardware.HardwareType == HardwareType.GpuNvidia;
        if (park)
        {
            if (control.ControlMode != ControlMode.Default) control.SetDefault();
            if (_owned.TryAdd(id, sensor)) { SaveOwned(); EnsureWatchdog(); }
            return;
        }
        if (!_owned.ContainsKey(id) || control.ControlMode != ControlMode.Software)
        {
            bool first = !_owned.ContainsKey(id);
            control.SetSoftware(duty);
            if (!first) return; // back from parked

            _owned[id] = sensor;
            if (sensor.Hardware.HardwareType == HardwareType.SuperIO) SettleDefaults(id, sensor);
            SaveOwned();
            EnsureWatchdog();
            Console.WriteLine($"{DateTime.Now:HH:mm:ss} fans: took {id} at {duty:0} %");
            return;
        }
        // LHM writes only when the value changes, and silently skips a write when the ISA bus mutex is busy for
        // 10 ms; it also can't see anything else (the BIOS, another tool) overwriting the channel. So whenever the
        // hardware disagrees with what we want for a few seconds, write again: nudging the value by a hair forces
        // the write without changing the byte that reaches the chip.
        bool off = sensor.Value is not { } reported || Math.Abs(reported - duty) > 2;
        _forced[id] = off ? _forced.GetValueOrDefault(id) + 1 : 0;
        if (control.SoftwareValue != duty) control.SetSoftware(duty);
        else if (_forced[id] >= 3)
        {
            _forced[id] = 0;
            control.SetSoftware(duty + 0.001f);
            control.SetSoftware(duty);
        }
    }

    /// <summary>Gives a channel back to the BIOS (Super I/O) or the driver (GPU).</summary>
    private void Release(string id)
    {
        if (_ecOwned.Remove(id))
        {
            try
            {
                var curve = EcOriginal(id, LoadDefaults());
                if (_ec == null || EcFan(id) is not { } fan || !_ec.WriteCurve(fan, curve)) throw new IOException("the curve didn't read back");
                Console.WriteLine($"{DateTime.Now:HH:mm:ss} fans: released {id} (EC curve {string.Join(" ", curve.Select(p => $"{p.T}:{p.Duty}"))})");
            }
            catch (Exception e) { Console.WriteLine($"{DateTime.Now:HH:mm:ss} fans: releasing {id} failed: {e.Message}"); }
            _channelStates.Remove(id);
            _ecWritten.Remove(id);
            SaveOwned();
            return;
        }
        if (!_owned.Remove(id, out var sensor)) return;
        try
        {
            sensor.Control?.SetDefault();
            Console.WriteLine($"{DateTime.Now:HH:mm:ss} fans: released {id}");
        }
        catch (Exception e) { Console.WriteLine($"{DateTime.Now:HH:mm:ss} fans: releasing {id} failed: {e.Message}"); }
        _channelStates.Remove(id);
        SaveOwned();
    }

    // ---------------------------------------------------------------- BIOS defaults (Nuvoton)

    /// <summary>
    /// LHM remembers a channel's mode and duty registers the first time it writes one, and writes them back on
    /// SetDefault. That snapshot is only right if the channel was still in the BIOS's mode. Mode 0 is manual:
    /// left over from a crash or another tool. Then the remembered good value (fan-defaults.json) goes in instead,
    /// or failing that the mode of a header nobody touched on the same chip, or failing that full speed.
    /// </summary>
    private static void SettleDefaults(string id, ISensor sensor)
    {
        try
        {
            var chip = sensor.Hardware.GetType().GetField("_superIO", Private)?.GetValue(sensor.Hardware);
            var modes = chip?.GetType().GetField("_initialFanControlMode", Private)?.GetValue(chip) as byte[];
            var pwms = chip?.GetType().GetField("_initialFanPwmCommand", Private)?.GetValue(chip) as byte[];
            if (modes == null || pwms == null) { Console.WriteLine($"fans: {id}: can't see LHM's saved defaults; exit restores whatever it saved"); return; }
            int i = sensor.Index;
            var known = LoadDefaults();
            if (modes[i] != 0)
            {
                if (!known.TryGetValue(id, out var k) || k[0] != modes[i])
                {
                    known[id] = [modes[i], pwms[i]];
                    SaveDefaults(known);
                    Console.WriteLine($"fans: {id}: BIOS mode 0x{modes[i]:X2} remembered");
                }
                return;
            }
            string how;
            if (known.TryGetValue(id, out var saved)) { (modes[i], pwms[i]) = (saved[0], saved[1]); how = $"remembered BIOS mode 0x{saved[0]:X2}"; }
            else if (SiblingMode(chip!) is { } m) { (modes[i], pwms[i]) = (m, 0xFF); how = $"mode 0x{m:X2} of an untouched header"; }
            else { (modes[i], pwms[i]) = (0, 0xFF); how = "full speed (BIOS mode unknown)"; }
            Console.WriteLine($"fans: {id} was already in manual mode (a crash, or another fan tool); handing back will use {how}");
        }
        catch (Exception e) { Console.WriteLine($"fans: {id}: reading defaults failed: {e.Message}"); }
    }

    /// <summary>The most common non-manual mode among the chip's channels right now, if any.</summary>
    private static byte? SiblingMode(object chip)
    {
        var regs = chip.GetType().GetField("FAN_CONTROL_MODE_REG", Private)?.GetValue(chip) as ushort[];
        var read = chip.GetType().GetMethod("ReadByte", Private);
        if (regs == null || read == null) return null;
        var found = regs.Select(r => (byte)read.Invoke(chip, [r])!).Where(m => m != 0).ToList();
        return found.Count == 0 ? null : found.GroupBy(m => m).OrderByDescending(g => g.Count()).First().Key;
    }

    private static Dictionary<string, byte[]> LoadDefaults()
    {
        try { return File.Exists(DefaultsPath) ? JsonSerializer.Deserialize<Dictionary<string, byte[]>>(File.ReadAllText(DefaultsPath)) ?? [] : []; }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return []; }
    }

    private static void SaveDefaults(Dictionary<string, byte[]> d) => WriteAtomic(DefaultsPath, JsonSerializer.Serialize(d));

    private void SaveOwned()
    {
        try
        {
            if (_owned.Count + _ecOwned.Count == 0) File.Delete(OwnedPath(Environment.ProcessId));
            else WriteAtomic(OwnedPath(Environment.ProcessId), JsonSerializer.Serialize(_owned.Keys.Concat(_ecOwned).ToArray()));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Console.WriteLine($"fans: {OwnedPath(Environment.ProcessId)}: {e.Message}"); }
    }

    private static void WriteAtomic(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path + ".tmp", text);
        File.Move(path + ".tmp", path, overwrite: true);
    }

    // ---------------------------------------------------------------- watchdog

    private void EnsureWatchdog()
    {
        if (_watchdog is { HasExited: false } || Environment.ProcessPath is not { } exe) return;
        try
        {
            _watchdog = StartDetached(exe, $"--fan-watchdog {Environment.ProcessId}");
            Console.WriteLine($"fans: watchdog pid {_watchdog.Id}");
        }
        catch (Exception e) { Console.WriteLine($"fans: no watchdog ({e.Message}); a crash would leave the fans at their last speed"); }
    }

    /// <summary>
    /// Starts <paramref name="exe"/> hidden and outside our job object: Task Scheduler runs the engine in a job
    /// that refuses breakaway and is killed whole when the task ends. A process WMI creates is a child of
    /// WmiPrvSE, in no job, with our (elevated) token. Failing that, try breakaway, then a plain child.
    /// </summary>
    private static Process StartDetached(string exe, string args)
    {
        try
        {
            using var cls = new System.Management.ManagementClass("Win32_Process");
            using var startup = new System.Management.ManagementClass("Win32_ProcessStartup").CreateInstance();
            startup["ShowWindow"] = 0; // SW_HIDE
            object?[] call = [$"\"{exe}\" {args}", null, startup, 0u]; // CommandLine, CurrentDirectory, ProcessStartupInformation, out ProcessId
            if (Convert.ToUInt32(cls.InvokeMethod("Create", call)) == 0) return Process.GetProcessById(Convert.ToInt32(call[3]));
        }
        catch (Exception) { } // fall through
        const uint CreateBreakawayFromJob = 0x01000000, CreateNoWindow = 0x08000000;
        var si = new StartupInfo { cb = Marshal.SizeOf<StartupInfo>() };
        string cmd = $"\"{exe}\" {args}";
        if (!CreateProcess(null, cmd, 0, 0, false, CreateBreakawayFromJob | CreateNoWindow, 0, null, ref si, out var pi)
            && !CreateProcess(null, cmd, 0, 0, false, CreateNoWindow, 0, null, ref si, out pi))
            throw new Win32Exception();
        CloseHandle(pi.hThread);
        CloseHandle(pi.hProcess);
        return Process.GetProcessById(pi.dwProcessId);
    }

    /// <summary>
    /// <c>--fan-watchdog PID</c>: waits for the engine to exit; if it left fans-owned-PID.json behind (it didn't get
    /// to hand them back), hands every listed channel back to the BIOS/driver. Returns the exit code.
    /// </summary>
    public static int RunWatchdog(int pid)
    {
        try
        {
            using var engine = Process.GetProcessById(pid);
            engine.WaitForExit();
        }
        catch (ArgumentException) { } // already gone
        string owned = OwnedPath(pid);
        if (!File.Exists(owned)) return 0;
        string[] ids;
        try { ids = JsonSerializer.Deserialize<string[]>(File.ReadAllText(owned)) ?? []; }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { ids = []; }
        var log = Path.Combine(StateDir, "fan-watchdog.log");
        void Log(string line) { try { File.AppendAllText(log, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {line}\n"); } catch { } }
        Log($"engine {pid} exited holding {ids.Length} fan channel(s); handing them back");
        foreach (var id in ids.Where(i => i.StartsWith(EcPrefix)))
        {
            try
            {
                using var ec = new AsusEc();
                var curve = EcOriginal(id, LoadDefaults());
                bool ok = ec.WriteCurve(EcFan(id) ?? AsusEc.EfFan, curve);
                Log($"{id}: EC curve {string.Join(" ", curve.Select(p => $"{p.T}:{p.Duty}"))}" + (ok ? "" : " (didn't read back)"));
            }
            catch (Exception e) { Log($"{id}: {e.Message}"); }
        }
        ids = ids.Where(i => !i.StartsWith(EcPrefix)).ToArray();
        var pc = new Computer { IsMotherboardEnabled = true, IsGpuEnabled = true };
        pc.Open();
        try
        {
            var known = LoadDefaults();
            var controls = pc.Hardware.SelectMany(h => new[] { h }.Concat(h.SubHardware)).SelectMany(h => h.Sensors)
                .Where(x => x.SensorType == SensorType.Control && x.Control != null).ToDictionary(x => x.Identifier.ToString());
            foreach (var id in ids)
            {
                if (!controls.TryGetValue(id, out var sensor)) { Log($"{id}: not found"); continue; }
                if (sensor.Hardware.HardwareType == HardwareType.SuperIO)
                {
                    // A fresh LHM has no saved defaults: plant the remembered BIOS mode where SetDefault restores from.
                    var chip = sensor.Hardware.GetType().GetField("_superIO", Private)!.GetValue(sensor.Hardware)!;
                    var modes = (byte[])chip.GetType().GetField("_initialFanControlMode", Private)!.GetValue(chip)!;
                    var pwms = (byte[])chip.GetType().GetField("_initialFanPwmCommand", Private)!.GetValue(chip)!;
                    var required = (bool[])chip.GetType().GetField("_restoreDefaultFanControlRequired", Private)!.GetValue(chip)!;
                    int i = sensor.Index;
                    (modes[i], pwms[i]) = known.TryGetValue(id, out var d) ? (d[0], d[1])
                        : SiblingMode(chip) is { } m ? (m, (byte)0xFF) : ((byte)0, (byte)0xFF);
                    required[i] = true;
                    Log($"{id}: mode 0x{modes[i]:X2}" + (known.ContainsKey(id) ? " (remembered)" : " (guessed)"));
                }
                sensor.Control!.SetDefault();
            }
            File.Delete(owned);
        }
        catch (Exception e) { Log($"failed: {e}"); return 1; }
        finally { pc.Close(); }
        return 0;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int cb;
        public string? lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public nint lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public nint hProcess, hThread;
        public int dwProcessId, dwThreadId;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcess(string? app, string cmd, nint pa, nint ta, bool inherit, uint flags, nint env, string? dir,
        ref StartupInfo si, out ProcessInformation pi);

    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint h);

    /// <summary>Hands every channel back and stops the watchdog (nothing left for it to do).</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var id in _owned.Keys.Concat(_ecOwned).ToList()) Release(id);
        try { if (_watchdog is { HasExited: false }) _watchdog.Kill(); } catch { }
        _ec?.Dispose();
    }
}
