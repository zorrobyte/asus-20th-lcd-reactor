using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Rog20Monitor;

/// <summary>
/// RGB lighting: renders the <see cref="RgbSettings"/> effects and drives every device through the OpenRGB service's
/// SDK server (<see cref="OpenRgbClient"/>), on its own thread, independent of the screens.
///
/// Each device is put in its per-LED "Direct" mode and gets UPDATELEDS frames: about 30 fps while an animated
/// effect runs, and for the still ones (static, off, custom, temperature) whenever the colours change and anyway
/// every 2 s, because the Razer mouse and dock drop volatile Direct colours when they sleep or redock. A device
/// with a hardware <see cref="RgbDevice.Mode"/> is set once and then left alone; <c>profile</c> loads the OpenRGB
/// profile once and sends nothing more. Both are redone after a reconnect or a device-list change. Disposing stops
/// sending and leaves the lights as they are.
/// </summary>
public sealed class RgbEngine : IDisposable
{
    /// <summary>
    /// Where each device (and motherboard header) sits on the rig, front to back, for the <c>wave</c> effect: the
    /// rainbow travels along this list, every entry getting an equal stretch, with its LEDs spread across it. Matched
    /// case-insensitively by substring against the OpenRGB device name and, when given, the zone name. A null label
    /// leaves that zone out of the wave (it lights nothing); zones not listed go after the last entry.
    /// </summary>
    private static readonly (string Device, string? Zone, string? Label)[] RigLayout =
    [
        ("Crosshair", "Header 3", "case"),
        ("Crosshair", "Header 5", "radiator fans"),
        ("Crosshair", "Header 4", "PSU"),
        ("Crosshair", "Aura Mainboard", null), // the board's own zone lights nothing on this board
        ("Crosshair", "Header 1", null), // nothing plugged into headers 1 and 2
        ("Crosshair", "Header 2", null),
        ("Fury", null, "RAM"),
        ("RTX 5090", null, "GPU"),
        ("BlackWidow", null, "keyboard"),
        ("Basilisk", null, "mouse"),
        ("Mouse Dock", null, "dock"),
        ("Kraken", null, "headset"),
    ];

    /// <summary>
    /// Fastest a device is sent frames, by type. The ACK pacing in <see cref="OpenRgbClient"/> already keeps a slow device
    /// from queueing up (measured on this rig: a frame takes the Fury RAM ~190 ms over SMBus, the BlackWidow ~190 ms,
    /// the Crosshair's ARGB headers ~10 ms per zone, the rest a few ms), but the RAM saturating the SMBus would crowd out
    /// LibreHardwareMonitor's DIMM temperature reads on the same bus, so it gets a bit over half the bus at most. (Per-LED
    /// RAM animation is steppy at that rate and flickers when flooded, which is why the RAM defaults to off.)
    /// The Aura USB controller (motherboard ARGB headers) is kept below the ~30 writes/s it saturates at, so it
    /// never runs back to back. (The radiator strobing seen in testing was the "Aura Mainboard" channel; see NeverWrite.)
    /// </summary>
    private static double MaxFps(OrgbDeviceType type) => type switch
    {
        OrgbDeviceType.Dram => 3,
        OrgbDeviceType.Motherboard => 20,
        _ => 30,
    };

    /// <summary>
    /// Zones never written, by device name fragment and zone name. On the Crosshair X870E Edition 20 the "Aura
    /// Mainboard" channel drives the same output as ARGB header 5 (the radiator fans): writing it lights the radiator's
    /// first LED and blanks the other 23, so every whole-device frame made the radiator strobe black (found channel by
    /// channel on 2026-10-26; SignalRGB did the same). It lights nothing else, so it's simply left alone. A device
    /// listed here gets its other zones as separate UPDATEZONELEDS packets instead of one UPDATELEDS.
    /// </summary>
    private static readonly (string Device, string Zone)[] NeverWrite = [("CROSSHAIR X870E EDITION 20", "Aura Mainboard")];

    private static readonly string[] AnimatedEffects = ["breathing", "spectrum", "wave"];
    private static readonly string[] DirectModeNames = ["Direct", "Custom", "Static"];
    private static readonly TimeSpan KeepAlive = TimeSpan.FromSeconds(2);

    private readonly Thread _thread;
    private readonly CancellationTokenSource _cts = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Dictionary<string, DateTime> _faults = [];
    private volatile RgbSettings _settings = new(); // Enabled = false until Apply
    private float _temperature = float.NaN;

    // Loop-thread state.
    private OpenRgbClient? _client;
    private string _clientEndpoint = "";
    private int _connection; // counts successful connects, so a reconnect reloads the profile
    private DateTime _nextConnect = DateTime.MinValue;
    private int _connectFailures;
    private string? _profileLoadedFor;
    private double _shownTemp = double.NaN, _lastFrameT;
    private string _lastEffect = "";

    // Shared with the reader thread and Status().
    private volatile Dev[] _devs = [];
    private volatile bool _enumerate;
    private long _listUpdatedAt;
    private volatile bool _connected;
    private volatile string? _error;
    private volatile string[] _profiles = [];
    private volatile string _effect = "";
    private int _frames;

    /// <summary>--rgb-test: log every mode change and send decision of note.</summary>
    public bool Verbose { get; set; }

    public RgbEngine()
    {
        _thread = new Thread(Loop) { IsBackground = true, Name = "rgb" };
        _thread.Start();
    }

    /// <summary>The temperature for the <c>temperature</c> effect; set by the sensor loop (Sensors isn't thread-safe).</summary>
    public float Temperature
    {
        get => Volatile.Read(ref _temperature);
        set => Volatile.Write(ref _temperature, value);
    }

    /// <summary>The sensor the sensor loop should feed into <see cref="Temperature"/>, or null when no effect needs one.</summary>
    public string? TemperatureSensor => _settings is { Enabled: true, Effect: "temperature" } s ? s.TempSensor : null;

    /// <summary>New settings (at start and on every settings.json change); picked up within a frame.</summary>
    public void Apply(RgbSettings settings)
    {
        var old = _settings;
        _settings = settings;
        if (old.Enabled != settings.Enabled || old.Effect != settings.Effect)
            Log(settings.Enabled ? $"effect {settings.Effect}" : "off (lighting control disabled; lights left as they are)");
        _wake.Set();
    }

    public RgbStatus Status()
    {
        var s = _settings;
        var status = new RgbStatus
        {
            Connected = _connected,
            Error = _error,
            Effect = s.Enabled ? _effect : "disabled",
            Profiles = _profiles,
        };
        foreach (var d in _devs)
        {
            var last = d.Last;
            int n = Math.Min(6, last.Length);
            status.Devices.Add(new RgbDeviceStatus
            {
                Name = d.Info.Label,
                Type = d.Info.Type.ToString(),
                Leds = d.Info.Leds.Count,
                Zones = d.Info.Zones.Select(z => z.Name).ToArray(),
                ZoneSizes = d.Info.Zones.Select(z => (int)z.LedsCount).ToArray(),
                LedNames = d.Info.Leds.ToArray(),
                Modes = d.Info.Modes.Select(m => m.Name).ToArray(),
                Mode = d.ModeName,
                Sample = Enumerable.Range(0, n).Select(i => Hex(last[(int)((i + 0.5) * last.Length / n)])).ToArray(),
            });
        }
        return status;
    }

    /// <summary>A status report for --rgb-test: connection, frame rate, and per device the send rate and ACK round trip
    /// (how long the service took to take the frame, which includes waiting out the device's previous write).</summary>
    public string Describe()
    {
        var sb = new StringBuilder();
        double secs = Math.Max(0.001, (_clock.Elapsed.TotalSeconds - _describedAt));
        _describedAt = _clock.Elapsed.TotalSeconds;
        sb.Append($"{DateTime.Now:HH:mm:ss} rgb: {(_connected ? "connected" : "not connected")}, effect {_effect}, " +
                  $"{Interlocked.Exchange(ref _frames, 0) / secs:0.0} frames/s" + (_error != null ? $", error: {_error}" : ""));
        foreach (var d in _devs)
        {
            int sends = Interlocked.Exchange(ref d.Sends, 0), acks = Interlocked.Exchange(ref d.Acks, 0);
            int busy = Interlocked.Exchange(ref d.BusySkips, 0), bad = Interlocked.Exchange(ref d.BadAcks, 0);
            double ackMs, maxMs;
            lock (d) { (ackMs, maxMs) = (d.AckMsSum, d.AckMsMax); d.AckMsSum = d.AckMsMax = 0; }
            sb.Append($"\n    {d.Info.Label,-44} {d.ModeName,-16} {sends / secs,5:0.0} sends/s");
            if (acks > 0) sb.Append($", ack {ackMs / acks,6:0.0} ms avg {maxMs,6:0.0} max");
            if (busy > 0) sb.Append($", {busy} frames skipped waiting for an ack");
            if (bad > 0) sb.Append($", {bad} rejected");
            sb.Append($"  [{string.Join(" ", d.Last.Take(1).Concat(d.Last.Skip(d.Last.Length / 2).Take(1)).Select(Hex))}]");
        }
        return sb.ToString();
    }

    private double _describedAt;

    // ------------------------------------------------------------------ the loop

    private void Loop()
    {
        // Frames are scheduled against deadlines, not "sleep 33 ms": waits round up to the 15.6 ms Windows timer tick,
        // which made a plain sleep run at ~21 fps; a late frame now shortens the next wait instead.
        var next = TimeSpan.Zero;
        while (!_cts.IsCancellationRequested)
        {
            TimeSpan wait;
            try
            {
                var interval = Step();
                next += interval;
                var now = _clock.Elapsed;
                if (next < now - interval) next = now; // fell far behind (a slow enumeration): don't race to catch up
                wait = next - now;
            }
            catch (Exception e) when (!_cts.IsCancellationRequested)
            {
                // Never let one bad frame, packet or device end the lighting for good: drop the connection, start over.
                Fault(e.GetType().Name, $"{e.GetType().Name}: {e.Message}; reconnecting");
                _error = e.Message;
                DropClient();
                wait = TimeSpan.FromSeconds(1);
                next = _clock.Elapsed + wait;
            }
            if (wait > TimeSpan.Zero) _wake.WaitOne(wait);
        }
        DropClient();
    }

    /// <summary>One pass: keep connected and enumerated, put devices in their modes, render and send a frame. Returns how long to wait.</summary>
    private TimeSpan Step()
    {
        var s = _settings;
        if (!s.Enabled)
        {
            // Disabled: stop talking to the service; the lights stay as they were last set.
            DropClient();
            _error = null;
            _effect = "";
            return TimeSpan.FromMilliseconds(500);
        }
        _effect = s.Effect;

        if (!EnsureConnected(s)) return TimeSpan.FromMilliseconds(500);
        var client = _client!;

        if (_enumerate)
        {
            // Hotplug sends a burst of list updates; let it settle before asking for everything again.
            if (Stopwatch.GetElapsedTime(Interlocked.Read(ref _listUpdatedAt)) < TimeSpan.FromMilliseconds(500)) return TimeSpan.FromMilliseconds(100);
            Enumerate(client);
        }
        var devs = _devs;

        if (s.Effect == "profile")
        {
            // Load once per connection and device set (a profile load may itself make the service re-list devices,
            // which must not turn into a reload loop, hence the name set rather than every list update).
            string key = $"{s.Profile}|{_connection}|{string.Join("|", devs.Select(d => d.Info.Label).Order())}";
            if (_profileLoadedFor != key)
            {
                var (profiles, error) = OpenRgbClient.ProfileOp(s.Host, s.Port, s.Profile);
                if (profiles.Length > 0) _profiles = profiles;
                _error = error;
                _profileLoadedFor = key;
                Log(error ?? $"loaded profile \"{s.Profile}\"");
                foreach (var d in devs) d.Set("profile", "profile", -1); // Direct and hardware modes are redone when needed
            }
        }
        else _profileLoadedFor = null;
        if (s.Effect != _lastEffect && _lastEffect != "")
            foreach (var d in devs) d.Last = new uint[d.Last.Length]; // new effect: send at once, don't wait for a change
        _lastEffect = s.Effect;

        // Modes: a hardware mode where one is configured, else Direct (unless the profile owns the devices).
        foreach (var d in devs)
        {
            var cfg = s.For(d.Info.Label);
            if (!cfg.Enabled) continue;
            if (cfg.Mode != null)
            {
                string key = $"hw:{cfg.Mode}|{cfg.ModeColor}|{cfg.ModeSpeed}|{cfg.ModeBrightness}";
                if (d.ModeKey != key) ApplyHardwareMode(client, d, cfg, key);
            }
            else if (s.Effect != "profile" && d.ModeKey != "direct") ApplyDirect(client, d);
        }
        if (s.Effect == "profile") return TimeSpan.FromMilliseconds(250);

        // Render and send.
        double t = _clock.Elapsed.TotalSeconds;
        double dt = Math.Clamp(t - _lastFrameT, 0, 1);
        _lastFrameT = t;
        var effect = new Frame(s, t, SmoothedTemperature(s, dt));
        foreach (var d in devs)
        {
            var cfg = s.For(d.Info.Label);
            if (!cfg.Enabled || cfg.Mode != null || d.ModeKey != "direct") continue;
            var colors = new uint[d.Info.Leds.Count];
            double k = s.Brightness / 100.0 * cfg.Brightness / 100.0;
            for (int i = 0; i < colors.Length; i++) colors[i] = Pack(Scale(effect.Color(d, i, cfg), k));
            var since = Stopwatch.GetElapsedTime(d.LastSent);
            bool changed = !colors.AsSpan().SequenceEqual(d.Last);
            if (!changed && since < KeepAlive) continue;
            // 0.8: frames jitter by a timer tick, and one landing a hair early mustn't halve a 30 fps device's rate.
            if (since < TimeSpan.FromSeconds(0.8 / MaxFps(d.Info.Type))) continue;
            if (client.Busy(d.Info.Id))
            {
                Interlocked.Increment(ref d.BusySkips);
                continue; // its previous frame is still being written; the next pass sends the latest colours
            }
            SendLeds(client, d.Info, colors);
            d.Last = colors;
            d.LastSent = Stopwatch.GetTimestamp();
            Interlocked.Increment(ref d.Sends);
        }
        Interlocked.Increment(ref _frames);
        if (_error is { } err && err.StartsWith("lost:")) _error = null;
        return TimeSpan.FromMilliseconds(AnimatedEffects.Contains(s.Effect) ? 1000.0 / 30 : 100);
    }

    private bool EnsureConnected(RgbSettings s)
    {
        string endpoint = $"{s.Host}:{s.Port}";
        if (_client != null && (!_client.Connected || _clientEndpoint != endpoint))
        {
            if (!_client.Connected)
            {
                Log($"OpenRGB connection lost ({_client.CloseReason}); reconnecting");
                _error = $"lost: {_client.CloseReason}";
            }
            DropClient();
        }
        if (_client != null) return true;
        if (DateTime.UtcNow < _nextConnect) return false;
        try
        {
            var c = OpenRgbClient.Connect(s.Host, s.Port, "Rog20Monitor");
            c.DeviceListUpdated += () =>
            {
                Interlocked.Exchange(ref _listUpdatedAt, Stopwatch.GetTimestamp());
                _enumerate = true;
                _wake.Set();
            };
            c.ProfileListUpdated += list => _profiles = list;
            c.LedsAcked += OnLedsAcked;
            c.DeviceChanged += OnDeviceChanged;
            (_client, _clientEndpoint) = (c, endpoint);
            _connection++;
            _connectFailures = 0;
            _connected = true;
            _error = null;
            _enumerate = true;
            Interlocked.Exchange(ref _listUpdatedAt, 0);
            Log($"connected to OpenRGB {c.ServerName} at {endpoint} (protocol {c.Protocol})");
            var (profiles, _) = OpenRgbClient.ProfileOp(s.Host, s.Port, null);
            _profiles = profiles;
            return true;
        }
        catch (Exception e) when (e is IOException or System.Net.Sockets.SocketException or TimeoutException)
        {
            // The service restarting (or not installed): retry every 2 s at first, backing off to 10 s.
            _connectFailures++;
            _nextConnect = DateTime.UtcNow.AddSeconds(Math.Min(10, 2 * _connectFailures));
            _error = $"OpenRGB service not reachable at {endpoint}: {e.Message}";
            if (_connectFailures == 1) Log(_error + "; retrying");
            return false;
        }
    }

    private void DropClient()
    {
        _client?.Dispose();
        _client = null;
        _connected = false;
        _devs = [];
    }

    private void Enumerate(OpenRgbClient client)
    {
        _enumerate = false;
        var list = new List<Dev>();
        foreach (uint id in client.ControllerIds())
            if (client.ControllerData(id) is { } info) list.Add(new Dev(info) { Last = info.Colors.Length == info.Leds.Count ? info.Colors : new uint[info.Leds.Count] });
        Layout(list);
        _devs = list.ToArray();
        // _profileLoadedFor stays: it's keyed by the device set, so only a real change reloads the profile (a profile
        // load can itself make the service re-list devices, which must not become a reload loop).
        Log($"{list.Count} devices: {string.Join(", ", list.Select(d => $"{d.Info.Label} ({d.Info.Leds.Count})"))}");
    }

    /// <summary>Gives every LED its place along <see cref="RigLayout"/> (0..1) for the wave.</summary>
    private static void Layout(List<Dev> devs)
    {
        // Every zone with LEDs: (device, zone index, first LED, LED count). The zones split the LED list in order.
        var zones = new List<(Dev Dev, int Zone, int Start, int Count)>();
        foreach (var d in devs)
        {
            int start = 0;
            for (int z = 0; z < d.Info.Zones.Count; z++)
            {
                int count = (int)Math.Min(d.Info.Zones[z].LedsCount, (uint)Math.Max(0, d.Info.Leds.Count - start));
                if (count > 0) zones.Add((d, z, start, count));
                start += (int)d.Info.Zones[z].LedsCount;
            }
        }
        // Entries in rig order, each a run of zones laid end to end; then whatever the table doesn't name.
        var entries = new List<List<(Dev Dev, int Zone, int Start, int Count)>>();
        var placed = new HashSet<(Dev, int)>();
        foreach (var (device, zone, label) in RigLayout)
        {
            var match = zones.Where(z => !placed.Contains((z.Dev, z.Zone))
                                         && z.Dev.Info.Label.Contains(device, StringComparison.OrdinalIgnoreCase)
                                         && (zone == null || z.Dev.Info.Zones[z.Zone].Name.Contains(zone, StringComparison.OrdinalIgnoreCase))).ToList();
            foreach (var z in match) placed.Add((z.Dev, z.Zone));
            if (match.Count > 0 && label != null) entries.Add(match);
        }
        entries.AddRange(zones.Where(z => !placed.Contains((z.Dev, z.Zone))).Select(z => new List<(Dev, int, int, int)> { z }));
        for (int e = 0; e < entries.Count; e++)
        {
            int total = entries[e].Sum(z => z.Count), offset = 0;
            foreach (var (dev, _, start, count) in entries[e])
                for (int i = 0; i < count; i++, offset++)
                    dev.Pos[start + i] = (e + (offset + 0.5) / total) / entries.Count;
        }
    }

    private void ApplyDirect(OpenRgbClient client, Dev d)
    {
        // The per-LED mode by name, as OpenRGB's own SetCustomMode picks it, but chosen here so we know which it was.
        int index = -1;
        foreach (var name in DirectModeNames)
        {
            index = d.Info.Modes.FindIndex(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && (m.Flags & OrgbMode.FlagPerLed) != 0);
            if (index >= 0) break;
        }
        if (index < 0)
        {
            uint st = client.SetCustomMode(d.Info.Id);
            Log($"{d.Info.Label}: no per-LED Direct/Custom/Static mode; asked the service to pick one (status {st})");
            d.Set("direct", "custom (service)", -1);
            return;
        }
        var mode = d.Info.Modes[index].Clone();
        mode.ColorMode = OrgbMode.ColorsPerLed;
        uint status = client.UpdateMode(d.Info.Id, index, mode);
        if (status != 0) Log($"{d.Info.Label}: mode {mode.Name} rejected (status {status})");
        else if (Verbose) Log($"{d.Info.Label}: mode {mode.Name}");
        d.Set("direct", mode.Name, index);
        d.Last = new uint[d.Info.Leds.Count];
        d.LastSent = 0; // send colours straight away
    }

    private void ApplyHardwareMode(OpenRgbClient client, Dev d, RgbDevice cfg, string key)
    {
        int index = d.Info.Modes.FindIndex(m => m.Name.Equals(cfg.Mode, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            Log($"{d.Info.Label}: no mode \"{cfg.Mode}\" (it has {string.Join(", ", d.Info.Modes.Select(m => m.Name))})");
            d.Set(key, "", -1); // don't retry every frame; a settings change or re-list tries again
            return;
        }
        var mode = d.Info.Modes[index].Clone();
        uint? color = cfg.ModeColor is { } hex && TryParseColor(hex, out var rgb) ? Pack(rgb) : null;
        bool perLedColor = false;
        if (color is { } c && (mode.Flags & OrgbMode.FlagModeSpecific) != 0)
        {
            int n = mode.Colors.Length >= mode.ColorsMin && mode.Colors.Length <= mode.ColorsMax && mode.Colors.Length > 0
                ? mode.Colors.Length : (int)Math.Clamp(Math.Max(1, mode.ColorsMin), 1, Math.Max(1, mode.ColorsMax));
            mode.Colors = Enumerable.Repeat(c, n).ToArray();
            mode.ColorMode = OrgbMode.ColorsModeSpecific;
        }
        else if (color != null && (mode.Flags & OrgbMode.FlagPerLed) != 0)
        {
            mode.ColorMode = OrgbMode.ColorsPerLed;
            perLedColor = true;
        }
        // Percentages onto the mode's own range. OpenRGB's SpeedMin is always the slow end, even where it's the larger
        // number (the Fury RAM's Rainbow runs 60 slowest to 0 fastest), so the same formula covers both directions.
        if (cfg.ModeSpeed is { } speed && (mode.Flags & OrgbMode.FlagHasSpeed) != 0)
            mode.Speed = OfRange(mode.SpeedMin, mode.SpeedMax, speed);
        if (cfg.ModeBrightness is { } bright && (mode.Flags & OrgbMode.FlagHasBrightness) != 0)
            mode.Brightness = OfRange(mode.BrightnessMin, mode.BrightnessMax, bright);
        uint status = client.UpdateMode(d.Info.Id, index, mode);
        Log(status == 0 ? $"{d.Info.Label}: hardware mode {mode.Name}" : $"{d.Info.Label}: hardware mode {mode.Name} rejected (status {status})");
        if (perLedColor)
        {
            // A mode whose colours are per LED (rather than mode-specific) takes the colour as one LED frame, once.
            var colors = Enumerable.Repeat(color!.Value, d.Info.Leds.Count).ToArray();
            SendLeds(client, d.Info, colors);
            d.Last = colors;
        }
        d.Set(key, mode.Name, index);
    }

    private static uint OfRange(uint from, uint to, int percent) =>
        (uint)Math.Round(from + ((double)to - from) * Math.Clamp(percent, 0, 100) / 100);

    /// <summary>All of a device's colours: one UPDATELEDS, or per zone around <see cref="NeverWrite"/> zones.</summary>
    private static void SendLeds(OpenRgbClient client, OrgbDevice info, uint[] colors)
    {
        var skip = NeverWrite.Where(n => info.Name.Contains(n.Device, StringComparison.OrdinalIgnoreCase)).Select(n => n.Zone).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (skip.Count == 0 || !info.Zones.Any(z => skip.Contains(z.Name))) { client.UpdateLeds(info.Id, colors); return; }
        var zones = new List<(int, uint[])>();
        int start = 0;
        for (int z = 0; z < info.Zones.Count; z++)
        {
            int count = (int)info.Zones[z].LedsCount;
            if (!skip.Contains(info.Zones[z].Name) && count > 0 && start + count <= colors.Length) zones.Add((z, colors[start..(start + count)]));
            start += count;
        }
        client.UpdateZoneLeds(info.Id, zones);
    }

    private void OnLedsAcked(uint id, double ms, uint status)
    {
        var d = _devs.FirstOrDefault(x => x.Info.Id == id);
        if (d == null) return;
        Interlocked.Increment(ref d.Acks);
        if (status != 0) Interlocked.Increment(ref d.BadAcks);
        lock (d)
        {
            d.AckMsSum += ms;
            d.AckMsMax = Math.Max(d.AckMsMax, ms);
        }
    }

    private void OnDeviceChanged(uint id, OrgbDevice now)
    {
        // Someone else (OpenRGB's GUI, a plugin, a profile) changed a device's mode under us: put ours back. Our own
        // UPDATEMODE comes back here too, with the index we set, and changes nothing.
        var d = _devs.FirstOrDefault(x => x.Info.Id == id);
        // Devices the engine doesn't drive frame by frame (profile, hardware mode): keep their colours for the status swatch.
        if (d != null && d.ModeKey != "direct" && now.Colors.Length == d.Info.Leds.Count) d.Last = now.Colors;
        if (d is { ModeIndex: >= 0 } && now.ActiveMode != d.ModeIndex && d.ModeKey != "")
        {
            if (Verbose) Log($"{d.Info.Label}: mode changed to {now.ActiveMode} elsewhere; restoring {d.ModeName}");
            d.ModeKey = "";
            _wake.Set();
        }
    }

    private double SmoothedTemperature(RgbSettings s, double dt)
    {
        if (s.Effect != "temperature") return double.NaN;
        float now = Temperature;
        if (float.IsNaN(now))
        {
            if (double.IsNaN(_shownTemp)) _error = $"no reading from temperature sensor {s.TempSensor}";
            return _shownTemp;
        }
        if (_error?.StartsWith("no reading") == true) _error = null;
        // Follow the sensor over about a second, so a 250 ms sensor step doesn't show as a colour step.
        _shownTemp = double.IsNaN(_shownTemp) ? now : _shownTemp + (now - _shownTemp) * (1 - Math.Exp(-dt / 1.0));
        return _shownTemp;
    }

    // ------------------------------------------------------------------ effects

    /// <summary>One frame's colours: what every LED should be (before brightness).</summary>
    private readonly struct Frame
    {
        private readonly string _effect;
        private readonly (byte R, byte G, byte B) _color, _color2, _uniform;
        private readonly double _phase;

        public Frame(RgbSettings s, double t, double temp)
        {
            _effect = s.Effect;
            _color = TryParseColor(s.Color, out var c1) ? c1 : ((byte)0, (byte)255, (byte)0);
            _color2 = TryParseColor(s.Color2, out var c2) ? c2 : ((byte)0, (byte)64, (byte)255);
            _phase = t * s.Speed / 10; // cycles: speed 1 = one cycle in about 10 s
            _uniform = _effect switch
            {
                "off" => (0, 0, 0),
                "breathing" => Scale(_color, Breath(_phase)),
                "spectrum" => Hsv(_phase, 1, 1),
                "temperature" => Lerp(_color2, _color, double.IsNaN(temp) ? 0 : Math.Clamp((temp - s.TempLow) / Math.Max(0.1, s.TempHigh - s.TempLow), 0, 1)),
                _ => _color,
            };
        }

        public (byte R, byte G, byte B) Color(Dev d, int led, RgbDevice cfg) => _effect switch
        {
            // Hue falls with position, so the colours move toward the far end of the rig as the phase grows.
            "wave" => Hsv(d.Pos[led] - _phase, 1, 1),
            "custom" => led < cfg.Leds.Count && TryParseColor(cfg.Leds[led], out var c) ? c : _color,
            _ => _uniform,
        };

        // Smooth in and out, and squared so the dim half of the cycle doesn't look like it's lingering.
        private static double Breath(double phase)
        {
            double x = (1 - Math.Cos(2 * Math.PI * phase)) / 2;
            return x * x;
        }
    }

    private static (byte, byte, byte) Hsv(double h, double s, double v)
    {
        h = (h % 1 + 1) % 1 * 6;
        int i = (int)h;
        double f = h - i, p = v * (1 - s), q = v * (1 - s * f), u = v * (1 - s * (1 - f));
        var (r, g, b) = i switch { 0 => (v, u, p), 1 => (q, v, p), 2 => (p, v, u), 3 => (p, q, v), 4 => (u, p, v), _ => (v, p, q) };
        return ((byte)Math.Round(r * 255), (byte)Math.Round(g * 255), (byte)Math.Round(b * 255));
    }

    private static (byte, byte, byte) Lerp((byte R, byte G, byte B) a, (byte R, byte G, byte B) b, double f) =>
        ((byte)Math.Round(a.R + (b.R - a.R) * f), (byte)Math.Round(a.G + (b.G - a.G) * f), (byte)Math.Round(a.B + (b.B - a.B) * f));

    private static (byte, byte, byte) Scale((byte R, byte G, byte B) c, double k) =>
        ((byte)Math.Round(c.R * k), (byte)Math.Round(c.G * k), (byte)Math.Round(c.B * k));

    /// <summary>OpenRGB's RGBColor: 0x00BBGGRR.</summary>
    private static uint Pack((byte R, byte G, byte B) c) => c.R | (uint)c.G << 8 | (uint)c.B << 16;

    private static string Hex(uint c) => $"#{c & 0xFF:X2}{(c >> 8) & 0xFF:X2}{(c >> 16) & 0xFF:X2}";

    private static bool TryParseColor(string? hex, out (byte R, byte G, byte B) c)
    {
        c = default;
        var h = hex?.Trim().TrimStart('#');
        if (h is not { Length: 6 } || !uint.TryParse(h, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint v)) return false;
        c = ((byte)(v >> 16), (byte)(v >> 8), (byte)v);
        return true;
    }

    // ------------------------------------------------------------------ bits

    private void Log(string message) => Console.WriteLine($"{DateTime.Now:HH:mm:ss} rgb: {message}");

    // At most once every 10 s per kind of fault, like Program's LoopFault.
    private void Fault(string kind, string message)
    {
        if (_faults.TryGetValue(kind, out var last) && DateTime.UtcNow - last < TimeSpan.FromSeconds(10)) return;
        _faults[kind] = DateTime.UtcNow;
        Console.Error.WriteLine($"{DateTime.Now:HH:mm:ss} [rgb] {message}");
    }

    /// <summary>A device as enumerated, with what the engine has done to it.</summary>
    private sealed class Dev(OrgbDevice info)
    {
        public readonly OrgbDevice Info = info;
        /// <summary>Position along the rig (0..1) per LED, for the wave.</summary>
        public readonly double[] Pos = new double[info.Leds.Count];
        /// <summary>"direct", "hw:..." (what was applied), "profile" or "" (nothing yet / redo).</summary>
        public volatile string ModeKey = "";
        public volatile string ModeName = "";
        public volatile int ModeIndex = -1;
        /// <summary>The colours last sent.</summary>
        public volatile uint[] Last = new uint[info.Leds.Count];
        public long LastSent;
        public int Sends, Acks, BusySkips, BadAcks;
        public double AckMsSum, AckMsMax;

        public void Set(string key, string name, int index) => (ModeKey, ModeName, ModeIndex) = (key, name, index);
    }

    public void Dispose()
    {
        _cts.Cancel();
        _wake.Set();
        // Stop sending and close the connection; the devices keep whatever they show.
        if (!_thread.Join(3000)) Console.Error.WriteLine($"{DateTime.Now:HH:mm:ss} [rgb] lighting thread didn't stop within 3 s");
        _cts.Dispose();
    }
}
