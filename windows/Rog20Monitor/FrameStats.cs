using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Rog20Monitor;

/// <summary>Frame timing of the game in the foreground, for the last second and recent history.</summary>
public sealed class GameFrames
{
    public string Name = "";
    public float Fps = float.NaN, Low1 = float.NaN;         // average and 1% low over the last second
    public float FrameTimeMs = float.NaN, LatencyMs = float.NaN, GpuBusyPct = float.NaN;
    public float[] RecentFrameTimes = [];                    // last ~240 frame times (ms)
    public DateTime Since = DateTime.Now;
}

/// <summary>
/// Streams PresentMon's CSV output (ETW-based, needs admin) and tracks the foreground process.
/// A process counts as a game when it owns the foreground window and presents at >= 30 fps.
/// </summary>
public sealed class FrameStats : IDisposable
{
    private const string Session = "Rog20Monitor";
    private static readonly HashSet<string> NotGames = new(StringComparer.OrdinalIgnoreCase)
    {
        "dwm.exe", "explorer.exe", "msedge.exe", "chrome.exe", "firefox.exe", "steamwebhelper.exe",
        "Discord.exe", "WindowsTerminal.exe", "ImageGlass.exe", "Taskmgr.exe", "Code.exe",
        "NVIDIA App.exe", "NVIDIA Overlay.exe", "ApplicationFrameHost.exe", "SystemSettings.exe",
    };

    private readonly Process? _pm;
    private readonly Stopwatch _clock = Stopwatch.StartNew(); // timestamps frames as they arrive
    private readonly object _lock = new();
    private readonly Dictionary<int, List<(double Time, float FrameMs, float LatencyMs, float GpuBusyMs)>> _frames = [];
    private readonly Dictionary<int, string> _names = [];
    private int _gamePid = -1;
    private DateTime _gameSince = DateTime.Now;

    public FrameStats()
    {
        string? exe = FindPresentMon();
        if (exe == null)
        {
            Console.Error.WriteLine("PresentMon not found; game mode disabled (winget install Intel.PresentMon.Console)");
            return;
        }
        _pm = Process.Start(new ProcessStartInfo(exe,
            $"--output_stdout --no_console_stats --v2_metrics --stop_existing_session --session_name {Session}")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        });
        if (_pm == null) return;
        try { _pm.PriorityClass = ProcessPriorityClass.High; } catch { } // keeps up with ETW under full load
        _pm.ErrorDataReceived += (_, _) => { };
        _pm.BeginErrorReadLine();
        new Thread(ReadLoop) { IsBackground = true, Name = "presentmon" }.Start();
    }

    private void ReadLoop()
    {
        string? header = _pm!.StandardOutput.ReadLine();
        if (header == null) return;
        var cols = header.Split(',');
        int iApp = Array.IndexOf(cols, "Application"), iPid = Array.IndexOf(cols, "ProcessID"),
            iFt = Array.IndexOf(cols, "FrameTime"), iLat = Array.IndexOf(cols, "DisplayLatency"),
            iGpu = Array.IndexOf(cols, "GPUBusy");
        string? line;
        while ((line = _pm.StandardOutput.ReadLine()) != null)
        {
            var f = line.Split(',');
            if (f.Length < cols.Length || !int.TryParse(f[iPid], out int pid)) continue;
            float ft = Parse(f[iFt]);
            if (float.IsNaN(ft) || ft <= 0) continue;
            double now = _clock.Elapsed.TotalSeconds;
            lock (_lock)
            {
                if (!_frames.TryGetValue(pid, out var list)) _frames[pid] = list = [];
                list.Add((now, ft, Parse(f[iLat]), Parse(f[iGpu])));
                if (list.Count > 4000) list.RemoveRange(0, 1000);
                _names[pid] = f[iApp];
            }
        }
    }

    /// <summary>"CrimsonDesert" -> "Crimson Desert", "eldenring_x64" -> "eldenring x64".</summary>
    private static string SplitWords(string exe) =>
        System.Text.RegularExpressions.Regex.Replace(exe.Replace('_', ' ').Replace('-', ' '), "(?<=[a-z])(?=[A-Z])", " ");

    private static float Parse(string s) =>
        float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : float.NaN;

    /// <summary>Returns stats for the foreground game, or null when no game is running.</summary>
    public GameFrames? Current()
    {
        if (_pm == null || _pm.HasExited) return null;
        int fg = ForegroundPid();
        lock (_lock)
        {
            if (!_frames.TryGetValue(fg, out var list) || list.Count < 2 || NotGames.Contains(_names[fg])) return null;
            double now = _clock.Elapsed.TotalSeconds;
            var lastSec = list.Where(x => x.Time > now - 1.0).ToList();
            // A process that stopped presenting, or presents slowly, is not a game.
            if (lastSec.Count < 30) return null;

            if (fg != _gamePid) { _gamePid = fg; _gameSince = DateTime.Now; }
            var times = lastSec.Select(x => x.FrameMs).OrderBy(x => x).ToList();
            float worst = times[(int)(times.Count * 0.99f)];
            float avgFt = times.Average();
            var recent = list.Skip(Math.Max(0, list.Count - 240)).ToList();
            return new GameFrames
            {
                Name = SplitWords(Path.GetFileNameWithoutExtension(_names[fg])),
                Fps = 1000f / avgFt,
                Low1 = 1000f / worst,
                FrameTimeMs = avgFt,
                LatencyMs = lastSec.Select(x => x.LatencyMs).Where(v => !float.IsNaN(v)).DefaultIfEmpty(float.NaN).Average(),
                GpuBusyPct = Math.Clamp(lastSec.Select(x => x.GpuBusyMs).Where(v => !float.IsNaN(v)).DefaultIfEmpty(float.NaN).Average() / avgFt * 100f, 0, 100),
                RecentFrameTimes = recent.Select(x => x.FrameMs).ToArray(),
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
                                            $"{kv.Value.Count(x => x.Time > now - 1.0)} frames in last 1s, {kv.Value.Count} total");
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

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out int pid);

    private static int ForegroundPid()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out int pid);
        return pid;
    }

    public void Dispose()
    {
        if (_pm == null) return;
        try { if (!_pm.HasExited) _pm.Kill(); } catch { }
        // A killed PresentMon leaves its ETW session behind, which starves the next capture.
        try { Process.Start(new ProcessStartInfo("logman", $"stop {Session} -ets") { CreateNoWindow = true, UseShellExecute = false })?.WaitForExit(5000); } catch { }
    }
}
