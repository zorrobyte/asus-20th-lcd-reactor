using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Rog20Monitor;

/// <summary>
/// Streams PresentMon's CSV output (ETW-based, needs admin) and tracks the foreground process.
/// A process counts as a game when it owns the foreground window, presents at >= 20 fps, and looks like a game
/// (<see cref="LooksLikeGame"/>): frame rate alone also catches desktop apps that animate continuously, such as
/// Fan Control.
/// </summary>
public sealed class FrameStats : IDisposable
{
    private const string Session = "Rog20Monitor";
    private static readonly HashSet<string> NotGames = new(StringComparer.OrdinalIgnoreCase)
    {
        "dwm.exe", "explorer.exe", "msedge.exe", "chrome.exe", "firefox.exe", "steamwebhelper.exe",
        "Discord.exe", "WindowsTerminal.exe", "ImageGlass.exe", "Taskmgr.exe", "Code.exe",
        "NVIDIA App.exe", "NVIDIA Overlay.exe", "ApplicationFrameHost.exe", "SystemSettings.exe", "FanControl.exe",
    };

    private readonly string? _exe;
    private Process? _pm;
    private DateTime _lastStart = DateTime.MinValue;
    // PresentMon that dies right after starting (no admin rights, ETW session limit, driver trouble) is retried with a
    // growing pause instead of every 10 s forever; one that ran for a while is restarted promptly again.
    private TimeSpan _restartAfter = MinRestartDelay;
    private static readonly TimeSpan MinRestartDelay = TimeSpan.FromSeconds(10), MaxRestartDelay = TimeSpan.FromMinutes(5);
    private volatile bool _disposed;
    private readonly Stopwatch _clock = Stopwatch.StartNew(); // timestamps frames as they arrive
    private readonly object _lock = new();
    private readonly Dictionary<int, List<(double Time, float FrameMs, float LatencyMs, float GpuBusyMs, float DisplayedMs)>> _frames = [];
    private readonly Dictionary<int, string> _names = [];
    private readonly Dictionary<int, string> _modes = []; // last PresentMode per process
    private readonly Dictionary<int, string?> _paths = []; // exe path per process (null if unreadable)
    private HashSet<string> _knownGames = new(StringComparer.OrdinalIgnoreCase);
    private DateTime _knownGamesRead = DateTime.MinValue;

    // Install folders of game stores and launchers.
    private static readonly string[] GameFolders =
    [
        @"\steamapps\common\", @"\Epic Games\", @"\GOG Games\", @"\GOG Galaxy\Games\", @"\XboxGames\",
        @"\EA Games\", @"\Ubisoft Game Launcher\games\", @"\Riot Games\", @"\Rockstar Games\", @"\Battle.net\",
    ];
    // Hysteresis: entering game mode needs a steady presenter in the foreground; leaving it needs the
    // game to lose focus or stop presenting for a few seconds, so fps dips and alt-tabs don't flicker.
    private const int EnterFramesPerSecond = 20;
    private const double LeaveAfterSeconds = 3;
    private int _gamePid = -1;
    private double _gameLastActive;
    private DateTime _gameSince = DateTime.Now;
    private GameFrames? _last;

    public FrameStats()
    {
        // ROG20_DEMO: no PresentMon (a second one would stop the real engine's trace session).
        if (EngineHost.DemoMode != null) return;
        _exe = FindPresentMon();
        if (_exe == null)
        {
            Console.Error.WriteLine("PresentMon not found; game mode disabled (winget install Intel.PresentMon.Console)");
            return;
        }
        KillOrphans();
        Start();
    }

    /// <summary>A force-killed monitor leaves its PresentMon child running and holding our session.</summary>
    private static void KillOrphans()
    {
        foreach (var p in Process.GetProcessesByName("presentmon").Concat(Process.GetProcessesByName("PresentMon-2.6.0-x64")))
        {
            try { p.Kill(); } catch { }
        }
    }

    private void Start()
    {
        _lastStart = DateTime.UtcNow;
        Process? pm;
        try
        {
            pm = Process.Start(new ProcessStartInfo(_exe!,
                $"--output_stdout --no_console_stats --v2_metrics --stop_existing_session --session_name {Session}")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            });
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // Called from the sensor loop too, where an escaping exception would silently freeze the whole engine.
            Console.Error.WriteLine($"[presentmon] could not start {_exe}: {e.Message}; game mode is off");
            _restartAfter = Min(_restartAfter * 2, MaxRestartDelay);
            return;
        }
        if (pm == null) return;
        try { pm.PriorityClass = ProcessPriorityClass.High; } catch { } // keeps up with ETW under full load
        pm.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) Console.Error.WriteLine($"[presentmon] {e.Data}"); };
        pm.EnableRaisingEvents = true;
        pm.Exited += (_, _) =>
        {
            if (_disposed) return; // our own Kill at shutdown
            // A quick death is nearly always missing admin rights (ETW needs them) or another trace hogging the sessions.
            bool quick = DateTime.UtcNow - _lastStart < TimeSpan.FromSeconds(30);
            _restartAfter = quick ? Min(_restartAfter * 2, MaxRestartDelay) : MinRestartDelay;
            Console.Error.WriteLine($"[presentmon] exited with code {pm.ExitCode}" +
                                    (quick ? $" right after starting (is the engine elevated?); retrying in {_restartAfter.TotalSeconds:0} s" : ""));
        };
        pm.BeginErrorReadLine();
        _pm = pm;
        new Thread(() => ReadLoop(pm)) { IsBackground = true, Name = "presentmon" }.Start();
    }

    private static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;

    private void ReadLoop(Process pm)
    {
        // This is a background thread: any exception that escapes it ends the whole engine, mid-frame.
        try
        {
            string? header = pm.StandardOutput.ReadLine();
            if (header == null) return;
            var cols = header.Split(',');
            int iApp = Array.IndexOf(cols, "Application"), iPid = Array.IndexOf(cols, "ProcessID"),
                iFt = Array.IndexOf(cols, "FrameTime"), iLat = Array.IndexOf(cols, "DisplayLatency"),
                iGpu = Array.IndexOf(cols, "GPUBusy"), iMode = Array.IndexOf(cols, "PresentMode"),
                iDisp = Array.IndexOf(cols, "DisplayedTime");
            if (iApp < 0 || iPid < 0 || iFt < 0)
            {
                // A PresentMon version with other column names: say so instead of failing on the first row.
                Console.Error.WriteLine($"[presentmon] unexpected CSV header (need Application, ProcessID, FrameTime): {header}; game mode is off");
                return;
            }
            string? line;
            while ((line = pm.StandardOutput.ReadLine()) != null)
            {
                var f = line.Split(',');
                if (f.Length < cols.Length || !int.TryParse(f[iPid], out int pid)) continue;
                float ft = Parse(f[iFt]);
                if (float.IsNaN(ft) || ft <= 0) continue;
                double now = _clock.Elapsed.TotalSeconds;
                float lat = iLat >= 0 ? Parse(f[iLat]) : float.NaN, gpu = iGpu >= 0 ? Parse(f[iGpu]) : float.NaN;
                lock (_lock)
                {
                    if (!_frames.TryGetValue(pid, out var list)) _frames[pid] = list = [];
                    list.Add((now, ft, lat, gpu, iDisp >= 0 ? Parse(f[iDisp]) : float.NaN));
                    if (list.Count > 4000) list.RemoveRange(0, 1000);
                    _names[pid] = f[iApp];
                    if (iMode >= 0) _modes[pid] = f[iMode];
                }
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // The process was killed or restarted under us; Current() starts a new one.
        }
    }

    /// <summary>Exe path per process, looked up once (null if unreadable). Called under <see cref="_lock"/>.</summary>
    private string? PathOf(int pid)
    {
        if (!_paths.TryGetValue(pid, out var path)) _paths[pid] = path = ImagePath(pid);
        return path;
    }

    /// <summary>
    /// True if Windows already knows the exe as a game (Game Bar's list), it's installed in a game store's library,
    /// or it owns the display: PresentMon's "Hardware: Independent Flip" / "Hardware: Legacy Flip", which
    /// fullscreen and borderless games get. Not "Hardware Composed: ..." (an overlay plane, which windowed apps
    /// such as Windows Terminal get too) or "Composed: ..." (desktop apps). Called under <see cref="_lock"/>.
    /// </summary>
    private bool LooksLikeGame(int pid)
    {
        if (_modes.TryGetValue(pid, out var mode) && mode.StartsWith("Hardware:", StringComparison.Ordinal))
            return true;
        var path = PathOf(pid);
        if (path == null) return false;
        if (GameFolders.Any(f => path.Contains(f, StringComparison.OrdinalIgnoreCase))) return true;
        return KnownGames().Contains(path);
    }

    /// <summary>Exe paths Windows has recognised as games (HKCU\System\GameConfigStore), re-read every minute.</summary>
    private HashSet<string> KnownGames()
    {
        if (DateTime.UtcNow - _knownGamesRead < TimeSpan.FromMinutes(1)) return _knownGames;
        _knownGamesRead = DateTime.UtcNow;
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var children = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"System\GameConfigStore\Children");
            foreach (var name in children?.GetSubKeyNames() ?? [])
            {
                using var child = children!.OpenSubKey(name);
                if (child?.GetValue("MatchedExeFullPath") is string exe && exe.Length > 0) found.Add(exe);
            }
        }
        catch (Exception e) when (e is System.Security.SecurityException or IOException or UnauthorizedAccessException) { }
        return _knownGames = found;
    }

    private static float Parse(string s) =>
        float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : float.NaN;

    /// <summary>Returns stats for the foreground game, or null when no game is running.</summary>
    public GameFrames? Current()
    {
        if (EngineHost.DemoMode == "game") return DemoData.Game(_clock.Elapsed.TotalSeconds);
        if (_exe == null || _disposed) return null;
        if (_pm == null || _pm.HasExited)
        {
            if (DateTime.UtcNow - _lastStart > _restartAfter)
            {
                Console.Error.WriteLine("[presentmon] restarting");
                Start();
            }
            return null;
        }
        int fg = ForegroundPid();
        double now = _clock.Elapsed.TotalSeconds;
        lock (_lock)
        {
            int RecentFrames(int pid) => _frames.TryGetValue(pid, out var l) ? l.Count(x => x.Time > now - 1.0) : 0;

            bool fgIsCandidate = _names.TryGetValue(fg, out var fgName) && !NotGames.Contains(fgName)
                                 && RecentFrames(fg) >= EnterFramesPerSecond && LooksLikeGame(fg);
            if (fgIsCandidate)
            {
                if (fg != _gamePid) { _gamePid = fg; _gameSince = DateTime.Now; }
                _gameLastActive = now;
            }
            else if (_gamePid != -1 && fg == _gamePid && RecentFrames(_gamePid) > 0)
                _gameLastActive = now; // still focused and presenting, just slowly
            if (_gamePid == -1 || now - _gameLastActive > LeaveAfterSeconds)
            {
                _gamePid = -1;
                _last = null;
                return null;
            }
            // Inside the grace period (dip, loading screen, brief alt-tab): keep showing the last stats.
            var list = _frames.GetValueOrDefault(_gamePid);
            var lastSec = list?.Where(x => x.Time > now - 1.0).ToList() ?? [];
            if (lastSec.Count < 2) return _last;

            var times = lastSec.Select(x => x.FrameMs).OrderBy(x => x).ToList();
            float worst = times[(int)(times.Count * 0.99f)];
            float avgFt = times.Average();
            var recent = list!.Skip(Math.Max(0, list!.Count - 240)).ToList();
            return _last = new GameFrames
            {
                Name = GameNames.For(PathOf(_gamePid), _names[_gamePid]),
                Fps = 1000f / avgFt,
                Low1 = 1000f / worst,
                FrameTimeMs = avgFt,
                LatencyMs = lastSec.Select(x => x.LatencyMs).Where(v => !float.IsNaN(v)).DefaultIfEmpty(float.NaN).Average(),
                GpuBusyPct = Math.Clamp(lastSec.Select(x => x.GpuBusyMs).Where(v => !float.IsNaN(v)).DefaultIfEmpty(float.NaN).Average() / avgFt * 100f, 0, 100),
                RecentFrameTimes = recent.Select(x => x.FrameMs).ToArray(),
                RecentDisplayTimes = recent.Select(x => x.DisplayedMs).Where(v => v > 0).ToArray(), // 0/NaN: never displayed
                Since = _gameSince,
            };
        }
    }

    /// <summary>One line per presenting process plus the foreground pid, for troubleshooting detection.</summary>
    public string Describe()
    {
        double now = _clock.Elapsed.TotalSeconds;
        lock (_lock)
        {
            var rows = _frames.Select(kv => $"  pid {kv.Key} {_names.GetValueOrDefault(kv.Key)}: " +
                                            $"{kv.Value.Count(x => x.Time > now - 1.0)} frames in last 1s, {kv.Value.Count} total, " +
                                            $"{_modes.GetValueOrDefault(kv.Key)}, looks like a game: {LooksLikeGame(kv.Key)}");
            return $"presentmon running: {_pm is { HasExited: false }}, foreground pid {ForegroundPid()}\n" + string.Join("\n", rows);
        }
    }

    /// <summary>Forgets processes that have not presented for a while (closed apps and games).</summary>
    public void Trim()
    {
        double now = _clock.Elapsed.TotalSeconds;
        lock (_lock)
        {
            foreach (var pid in _frames.Where(kv => kv.Value.Count == 0 || now - kv.Value[^1].Time > 10).Select(kv => kv.Key).ToList())
            {
                _frames.Remove(pid);
                _names.Remove(pid);
                _modes.Remove(pid);
                _paths.Remove(pid);
            }
        }
    }

    private static string? FindPresentMon()
    {
        string link = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            @"Microsoft\WinGet\Links\presentmon.exe");
        if (File.Exists(link)) return link;
        return Environment.GetEnvironmentVariable("PATH")?.Split(';')
            .Select(d => Path.Combine(d.Trim(), "presentmon.exe")).FirstOrDefault(File.Exists);
    }

    /// <summary>
    /// Exe path via QueryFullProcessImageName, which needs only limited query rights. Process.MainModule reads
    /// the process's memory, which anti-cheat (Helldivers 2's GameGuard) blocks, so it returned null for them.
    /// </summary>
    private static string? ImagePath(int pid)
    {
        IntPtr h = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new System.Text.StringBuilder(1024);
            int size = sb.Capacity;
            return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString() : null;
        }
        finally { CloseHandle(h); }
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr hProcess, int flags, System.Text.StringBuilder exeName, ref int size);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out int pid);

    private static int ForegroundPid()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out int pid);
        return pid;
    }

    public void Dispose()
    {
        _disposed = true;
        if (_pm == null) return;
        try { if (!_pm.HasExited) { _pm.Kill(); _pm.WaitForExit(2000); } } catch { }
        // A killed PresentMon leaves its ETW session behind, which starves the next capture.
        try { Process.Start(new ProcessStartInfo("logman", $"stop {Session} -ets") { CreateNoWindow = true, UseShellExecute = false })?.WaitForExit(5000); } catch { }
    }
}
