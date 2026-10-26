using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace Rog20Monitor;

/// <summary>
/// Everything the control app (Rog20Control) needs from the engine, kept out of Program.cs: settings.json
/// (hot-reloaded; flags given on the command line win), the scene for each target (temporary override, then
/// game, then playlist; black while the screens are dark), status, a tee of the console log, and the control
/// channel (<see cref="ControlServer"/>).
/// </summary>
public sealed class EngineHost : IDisposable
{
    /// <summary>ROG20_DEMO=1: synthetic sensors and no PresentMon (for tests); ROG20_DEMO=game also fakes a game.</summary>
    public static string? DemoMode => Environment.GetEnvironmentVariable("ROG20_DEMO") is { Length: > 0 } d ? d : null;

    private static string? _settingsArg;
    private static bool _background;

    /// <summary>Flags handled here (Program's argument loop passes on the ones it doesn't know):</summary>
    ///   --settings PATH   settings file (default %AppData%\Rog20Monitor\settings.json)
    ///   --background      detach from the console; the log goes to %LocalAppData%\Rog20Monitor\engine.log and the app
    public static bool TakeArg(string[] args, ref int i)
    {
        if (args[i] == "--settings" && i + 1 < args.Length) _settingsArg = args[++i];
        else if (args[i] == "--background") _background = true;
        else return false;
        return true;
    }

    // Flags that override settings.json, and how each one applies.
    private static readonly (string Flag, string Name, Action<EngineSettings, EngineSettings> Apply)[] CliFlags =
    [
        ("--brightness-day", "brightnessDay", (s, c) => s.BrightnessDay = c.BrightnessDay),
        ("--brightness-night", "brightnessNight", (s, c) => s.BrightnessNight = c.BrightnessNight),
        ("--off-after", "offAfterMinutes", (s, c) => s.OffAfterMinutes = c.OffAfterMinutes),
        ("--fps", "fps", (s, c) => s.Fps = c.Fps),
        ("--scale", "scale", (s, c) => s.Scale = c.Scale),
        ("--native", "native", (s, c) => s.Native = c.Native),
        ("--idle", "playlists", (s, c) => { s.Gpu.Playlist = c.Gpu.Playlist; s.Aio.Playlist = c.Aio.Playlist; }),
    ];

    private readonly EngineSettings _cli;
    private readonly (string Flag, string Name, Action<EngineSettings, EngineSettings> Apply)[] _overrides;
    private readonly float _startScale;
    private readonly bool _startNative;
    private readonly FileSystemWatcher? _watcher;
    private readonly Timer _reloadTimer, _statusTimer;
    private readonly ControlServer _control = new();
    private readonly object _gate = new();
    private readonly object _reloadGate = new(); // one Reload at a time: the watcher timer and "reload" commands race
    private readonly object _pinsGate = new(); // pins.json writes in command order, one at a time
    private readonly object _statusGate = new(); // Status() samples CPU and frame counters: timer and greeting both call it
    private int _readRetries;
    private bool _missingSeen;
    private readonly Dictionary<string, (string Scene, DateTime? Until)> _shown = [];
    private readonly Dictionary<string, TimeSpan> _offsets = [];
    private readonly string _pinsPath; // pins.json next to settings.json: owned by the engine, so the app's saves of settings.json can't clobber it
    private readonly Dictionary<string, TargetStatus> _targets = ControlProtocol.Targets.ToDictionary(t => t, _ => new TargetStatus());
    private readonly int[] _frames = new int[ControlProtocol.Targets.Length];
    private readonly Queue<string> _log = new();
    private readonly StreamWriter? _logFile;
    private readonly DateTime _started = DateTime.UtcNow;
    private TimeSpan _lastCpu;
    private DateTime _lastStatus = DateTime.UtcNow;
    private string? _game, _lastText;

    public string SettingsPath { get; }

    /// <summary>settings.json with the command-line overrides applied. Replaced (never mutated) on reload.</summary>
    public EngineSettings Settings { get; private set; }

    public string? SettingsError { get; private set; }

    /// <summary>Raised on the watcher's thread after settings.json changed and was read successfully.</summary>
    public event Action<EngineSettings>? Changed;

    /// <summary>The app asked the engine to exit (to restart it with new settings, or to stop it).</summary>
    public event Action? QuitRequested;

    // Filled in by Program for the status report.
    public string Renderer { get; set; } = "";
    public bool Bench { get; set; }
    public Func<bool> ScreensOn { get; set; } = () => true;
    public Func<IEnumerable<string>> Screens { get; set; } = () => [];
    public Func<IEnumerable<string>> NativeScreens { get; set; } = () => [];
    public int Brightness { get; set; } = -1;
    public Func<FanStatus?> FanStatus { get; set; } = () => null; // Fans: FanController.Status
    public Func<RgbStatus?> Rgb { get; set; } = () => null; // RGB: lighting status (RgbEngine.Status)

    /// <param name="cli">The values Program parsed; only those whose flag appears in <paramref name="args"/> are used.</param>
    /// <param name="idle">--idle: monitor, theme or cycle.</param>
    public EngineHost(string[] args, EngineSettings cli, string idle)
    {
        if (_background)
        {
            // Started hidden (scheduled task, or the app's "Start engine"): no console, log to a file instead.
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Rog20Monitor");
            Directory.CreateDirectory(dir);
            _logFile = new StreamWriter(Path.Combine(dir, "engine.log"), append: false) { AutoFlush = true };
            FreeConsole();
        }
        Console.SetOut(new LogTee(Console.Out, OnLogLine));
        Console.SetError(new LogTee(Console.Error, OnLogLine));

        _cli = cli;
        _cli.Gpu.Playlist = IdlePlaylist(idle, "warp");
        _cli.Aio.Playlist = IdlePlaylist(idle, "dial");
        _overrides = CliFlags.Where(f => args.Contains(f.Flag)).ToArray();
        SettingsPath = Path.GetFullPath(_settingsArg ?? EngineSettings.DefaultPath);
        Settings = Load();
        _pinsPath = Path.Combine(Path.GetDirectoryName(SettingsPath)!, "pins.json");
        LoadPins();
        (_startScale, _startNative) = (Settings.Scale, Settings.Native);
        Console.WriteLine($"settings: {SettingsPath}" + (File.Exists(SettingsPath) ? "" : " (not found; using defaults)") +
                          (_overrides.Length > 0 ? $"; command line overrides {string.Join(", ", _overrides.Select(o => o.Name))}" : ""));

        // Timer callbacks run on the thread pool, where an escaping exception ends the engine.
        _reloadTimer = new Timer(_ => { try { Reload(); } catch (Exception e) { Console.WriteLine($"{DateTime.Now:HH:mm:ss} settings: reload failed: {e.Message}"); } });
        _statusTimer = new Timer(_ => { try { SendStatus(); } catch (Exception e) { Console.WriteLine($"{DateTime.Now:HH:mm:ss} status: {e.Message}"); } });
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            _watcher = new FileSystemWatcher(Path.GetDirectoryName(SettingsPath)!, Path.GetFileName(SettingsPath))
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
            };
            // Editors and our own atomic save fire several events per save; settle for 300 ms before reading.
            FileSystemEventHandler later = (_, _) =>
            {
                try { _reloadTimer.Change(300, Timeout.Infinite); }
                catch (ObjectDisposedException) { } // shutting down
            };
            _watcher.Changed += later;
            _watcher.Created += later;
            _watcher.Deleted += later; // back to the defaults
            _watcher.Renamed += (s, e) => later(s, e);
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Console.WriteLine($"settings: not watching for changes ({e.Message})");
        }
    }

    private static List<PlaylistEntry> IdlePlaylist(string idle, string theme) => idle switch
    {
        "monitor" => [new() { Scene = "monitor", Seconds = 60 }],
        "theme" => [new() { Scene = theme, Seconds = 60 }],
        _ => EngineSettings.Rotation(theme).Playlist,
    };

    private EngineSettings Load()
    {
        // Read once: parse and remember the same text, so a save between two reads can't be missed by Reload().
        string? text = null;
        EngineSettings s;
        try
        {
            text = File.Exists(SettingsPath) ? File.ReadAllText(SettingsPath) : null;
            s = text == null ? new EngineSettings() : EngineSettings.FromJson(text);
            SettingsError = null;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            SettingsError = e.Message;
            Console.WriteLine($"settings: {SettingsPath}: {e.Message}; using defaults");
            s = new EngineSettings();
        }
        _lastText = text;
        foreach (var o in _overrides) o.Apply(s, _cli);
        return s.Normalize();
    }

    /// <summary>Re-reads settings.json if it changed. A file that doesn't parse keeps the current settings.</summary>
    public void Reload()
    {
        lock (_reloadGate) // read, parse and publish in one step, so an older read can't overwrite a newer one
        {
            string? text;
            try { text = File.Exists(SettingsPath) ? File.ReadAllText(SettingsPath) : null; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Still being written or replaced (Windows reports a file mid-replace as access denied, too): try again.
                if (++_readRetries > 20)
                {
                    _readRetries = 0;
                    SettingsError = e.Message;
                    Console.WriteLine($"{DateTime.Now:HH:mm:ss} settings: can't read {SettingsPath}: {e.Message}; keeping the previous settings");
                }
                else _reloadTimer.Change(500, Timeout.Infinite);
                return;
            }
            _readRetries = 0;
            if (text == null && _lastText != null && !_missingSeen)
            {
                // Some editors save by deleting and rewriting. Only fall back to the defaults if the file stays gone.
                _missingSeen = true;
                _reloadTimer.Change(1000, Timeout.Infinite);
                return;
            }
            _missingSeen = false;
            if (text == _lastText) return; // the app saves and also asks for a reload; the watcher fires too
            _lastText = text;
            EngineSettings s;
            try { s = text == null ? new EngineSettings() : EngineSettings.FromJson(text); }
            catch (JsonException e)
            {
                SettingsError = e.Message;
                Console.WriteLine($"{DateTime.Now:HH:mm:ss} settings: {SettingsPath}: {e.Message}; keeping the previous settings");
                return;
            }
            SettingsError = null;
            foreach (var o in _overrides) o.Apply(s, _cli);
            Settings = s.Normalize();
            Console.WriteLine($"{DateTime.Now:HH:mm:ss} settings reloaded");
            try { Changed?.Invoke(Settings); }
            catch (Exception e) { Console.WriteLine($"{DateTime.Now:HH:mm:ss} settings: applying them failed: {e.Message}"); }
        }
    }

    /// <summary>Starts the control channel and the once-a-second status report.</summary>
    public void StartControl()
    {
        _control.Command += OnCommand;
        _control.Greeting = () =>
        [
            new ControlMessage { Type = "hello", Status = Status() },
            .. LogBacklog().Select(l => new ControlMessage { Type = "log", Text = l }),
        ];
        _control.Start();
        using (var self = Process.GetCurrentProcess()) _lastCpu = self.TotalProcessorTime;
        _statusTimer.Change(1000, 1000);
    }

    /// <summary>
    /// The scene <paramref name="target"/> ("gpu" or "aio") shows now: black while the screens are dark, else a
    /// timed "show now", else a pin (unless GameBeatsPin and a game is up), else the game, else the playlist.
    /// </summary>
    public string SceneFor(string target, GameFrames? game)
    {
        var screen = Settings.For(target);
        string scene, source;
        double left = 0;
        bool screensOn = ScreensOn(); // takes ScreenPower's lock, which can be held across a slow HID write: not under _gate
        lock (_gate)
        {
            _game = game?.Name;
            if (_shown.TryGetValue(target, out var shown) && shown.Until < DateTime.UtcNow) _shown.Remove(target);
            bool has = _shown.TryGetValue(target, out shown);
            var pick = ScenePriority.Pick(screensOn, has && shown.Until != null, has && shown.Until == null,
                game != null, screen.GameAuto, screen.GameBeatsPin);
            if (pick == SceneSource.Off) (scene, source) = ("black", "off");
            else if (pick is SceneSource.Timed or SceneSource.Pin)
                (scene, source, left) = (shown.Scene, "override", shown.Until is { } u ? (u - DateTime.UtcNow).TotalSeconds : 0);
            else if (pick == SceneSource.Game) (scene, source) = ("game", "game");
            else
            {
                _offsets.TryGetValue(target, out var offset);
                var (entry, secondsLeft) = Playlist.At(screen.Playlist, DateTime.Now + offset);
                (scene, source, left) = (entry?.Scene ?? SceneRegistry.FallbackId, "playlist", entry == null ? 0 : secondsLeft);
            }
            var ts = _targets[target];
            (ts.Scene, ts.Source, ts.SecondsLeft) = (scene, source, left);
        }
        return scene;
    }

    /// <summary>The OLED pixel-shift offset now, or none if it's switched off.</summary>
    public (float X, float Y) Shift() =>
        Settings.PixelShift ? Scenes.PixelShift(DateTime.UtcNow.TimeOfDay.TotalSeconds) : (0, 0);

    /// <summary>Counts a rendered frame for the status fps.</summary>
    public void FrameDone(string target) => Interlocked.Increment(ref _frames[Array.IndexOf(ControlProtocol.Targets, target)]);

    /// <summary>True when the control app is connected and wants per-read updates.</summary>
    public bool HasClients => _control.HasClients;

    /// <summary>
    /// Builds this sensor read's <see cref="ScreenUpdate"/> line for each target (they differ in scene) and
    /// streams them to the control app, which draws its previews from exactly these lines.
    /// </summary>
    public Dictionary<string, string> PublishUpdates(double t, Snapshot now, GameFrames? game, float spin, float spinRate)
    {
        var (dx, dy) = Shift();
        var lines = new Dictionary<string, string>(2);
        foreach (var target in ControlProtocol.Targets)
        {
            lines[target] = Wire.Encode(new ScreenUpdate
            {
                // Unspecified kind: sent as wall-clock time without an offset, so the screen (which runs in UTC)
                // shows it as-is instead of converting it.
                T = t, LocalTime = DateTime.SpecifyKind(DateTime.Now, DateTimeKind.Unspecified), Scene = SceneFor(target, game), Now = now, Game = game,
                ShiftX = dx, ShiftY = dy, Spin = spin, SpinRate = spinRate,
            });
            _control.Broadcast(new ControlMessage { Type = "update", Target = target, Line = lines[target] });
        }
        return lines;
    }

    /// <summary>
    /// Pins (a scene held until resumed, so no expiry) survive an engine restart or reboot: they're written to
    /// pins.json whenever the set changes and read back at startup. Timed "show now" overrides are not kept.
    /// </summary>
    private void SavePins()
    {
        // Commands from two clients run on different threads: snapshot and write under one lock, or the older
        // snapshot can land last (and both would fight over the same .tmp file).
        lock (_pinsGate)
        try
        {
            Dictionary<string, string> pins;
            lock (_gate) pins = _shown.Where(kv => kv.Value.Until == null).ToDictionary(kv => kv.Key, kv => kv.Value.Scene);
            if (pins.Count == 0) { File.Delete(_pinsPath); return; }
            string tmp = _pinsPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(pins, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, _pinsPath, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"{DateTime.Now:HH:mm:ss} pins: couldn't save ({e.Message}); they'll be lost at the next restart");
        }
    }

    private void LoadPins()
    {
        try
        {
            if (!File.Exists(_pinsPath)) return;
            var pins = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(_pinsPath)) ?? [];
            lock (_gate)
                foreach (var (target, scene) in pins)
                    if (ControlProtocol.Targets.Contains(target) && !string.IsNullOrWhiteSpace(scene))
                    {
                        _shown[target] = (scene, null);
                        Console.WriteLine($"pinned [{target}] {scene} (restored from {Path.GetFileName(_pinsPath)})");
                    }
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"pins: ignoring {_pinsPath} ({e.Message})");
        }
    }

    private void OnCommand(ControlMessage m)
    {
        bool known = m.Target is null || ControlProtocol.Targets.Contains(m.Target);
        switch (m.Type)
        {
            case "show" when known && m.Target != null && !string.IsNullOrWhiteSpace(m.Scene):
                lock (_gate) _shown[m.Target] = (m.Scene, m.Seconds > 0 ? DateTime.UtcNow.AddSeconds(m.Seconds) : null);
                Console.WriteLine($"{DateTime.Now:HH:mm:ss} [{m.Target}] showing {m.Scene}" +
                                  (m.Seconds > 0 ? $" for {m.Seconds} s" : " until resumed") + " (control app)");
                break;
            case "goto" when known && m.Target != null:
                lock (_gate)
                {
                    _shown.Remove(m.Target);
                    _offsets[m.Target] = Playlist.OffsetTo(Settings.For(m.Target).Playlist, m.Index, DateTime.Now);
                }
                Console.WriteLine($"{DateTime.Now:HH:mm:ss} [{m.Target}] jumped to playlist entry {m.Index + 1} (control app)");
                break;
            case "resume" when known:
                lock (_gate)
                {
                    if (m.Target == null) _shown.Clear(); else _shown.Remove(m.Target);
                }
                Console.WriteLine($"{DateTime.Now:HH:mm:ss} [{m.Target ?? "all"}] back to the playlist (control app)");
                break;
            case "reload":
                Reload();
                break;
            case "quit":
                Console.WriteLine($"{DateTime.Now:HH:mm:ss} exit requested by the control app");
                QuitRequested?.Invoke();
                break;
        }
        if (m.Type is "show" or "goto" or "resume") SavePins();
        SendStatus();
    }

    private EngineStatus Status()
    {
        // The status timer and each new client's greeting both land here; the CPU and frame counters are deltas.
        lock (_statusGate) return StatusLocked();
    }

    private EngineStatus StatusLocked()
    {
        var now = DateTime.UtcNow;
        using var self = Process.GetCurrentProcess(); // else a handle per call until the finalizer runs
        var cpu = self.TotalProcessorTime;
        double wall = Math.Max((now - _lastStatus).TotalSeconds, 0.001);
        float cpuPct = (float)((cpu - _lastCpu).TotalSeconds / wall / Environment.ProcessorCount * 100);
        (_lastCpu, _lastStatus) = (cpu, now);

        var s = Settings;
        var status = new EngineStatus
        {
            Version = typeof(EngineHost).Assembly.GetName().Version?.ToString() ?? "",
            ProcessId = Environment.ProcessId,
            ExePath = Environment.ProcessPath ?? "",
            StartedUtc = _started,
            Bench = Bench,
            Demo = DemoMode != null,
            Renderer = Renderer,
            Screens = Screens().ToArray(),
            Native = NativeScreens().ToArray(),
            CpuPercent = cpuPct,
            Brightness = Brightness,
            ScreensOn = ScreensOn(),
            SettingsPath = SettingsPath,
            SettingsError = SettingsError,
            CliOverrides = _overrides.Select(o => o.Name).ToArray(),
            Fans = FanStatus(),
            RestartNeeded = [.. s.Scale != _startScale ? ["scale"] : Array.Empty<string>(), .. s.Native != _startNative ? ["native"] : Array.Empty<string>()],
            Rgb = Rgb(), // RGB
        };
        lock (_gate)
        {
            status.Game = _game;
            for (int i = 0; i < ControlProtocol.Targets.Length; i++)
            {
                var t = _targets[ControlProtocol.Targets[i]];
                status.Targets[ControlProtocol.Targets[i]] = new TargetStatus
                {
                    Scene = t.Scene, Source = t.Source, SecondsLeft = t.SecondsLeft,
                    Fps = (float)(Interlocked.Exchange(ref _frames[i], 0) / wall),
                };
            }
        }
        return status;
    }

    private void SendStatus()
    {
        if (_control.HasClients) _control.Broadcast(new ControlMessage { Type = "status", Status = Status() });
    }

    // ---------------------------------------------------------------- log
    private void OnLogLine(string line)
    {
        lock (_log)
        {
            _log.Enqueue(line);
            if (_log.Count > 300) _log.Dequeue();
            try { _logFile?.WriteLine(line); }
            catch (Exception e) when (e is IOException or ObjectDisposedException) { } // the latter: late output at shutdown
        }
        _control.Broadcast(new ControlMessage { Type = "log", Text = line });
    }

    private string[] LogBacklog()
    {
        lock (_log) return _log.ToArray();
    }

    /// <summary>Passes console output through (if there's still a console) and reports each completed line.</summary>
    private sealed class LogTee(TextWriter inner, Action<string> onLine) : TextWriter
    {
        private readonly StringBuilder _line = new();

        public override Encoding Encoding => inner.Encoding;

        public override void Write(char value) => Write(value.ToString());

        public override void Write(char[] buffer, int index, int count) => Write(new string(buffer, index, count));

        public override void Write(string? value)
        {
            if (string.IsNullOrEmpty(value)) return;
            lock (_line)
            {
                try { inner.Write(value); } catch (IOException) { } // detached (--background)
                foreach (char ch in value)
                {
                    if (ch == '\n')
                    {
                        onLine(_line.ToString());
                        _line.Clear();
                    }
                    else if (ch != '\r') _line.Append(ch);
                }
            }
        }

        public override void Flush()
        {
            try { inner.Flush(); } catch (IOException) { }
        }
    }

    [DllImport("kernel32.dll")] private static extern bool FreeConsole();

    public void Dispose()
    {
        _watcher?.Dispose();
        _reloadTimer.Dispose();
        _statusTimer.Dispose();
        _control.Dispose();
        lock (_log) _logFile?.Dispose();
    }
}
