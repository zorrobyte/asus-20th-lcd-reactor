using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using SkiaSharp;

namespace Rog20Monitor;

/// <summary>
/// Runs the Godot projects behind <see cref="GodotScene"/>s. While such a scene is drawn (it calls
/// <see cref="ExternalFrames.Want"/>), its project runs as a separate Godot process on the AMD Radeon iGPU,
/// never the RTX 5090: the template refuses any other adapter. One process per scene and target, at the
/// half resolution the screens are streamed at. A process is stopped when its scene hasn't been drawn for
/// <see cref="IdleStop"/>, and restarted (after a pause) if it dies.
///
/// Link, one localhost TCP connection per process, which Godot opens to the port given as --port:
///   PC -> Godot: one JSON line of readings every 250 ms (<see cref="ReadingsJson"/>).
///   Godot -> PC: frames, each "RGF2" | u32 width | u32 height | u32 length | raw RGBA8, little-endian.
/// </summary>
public sealed class GodotHost : IDisposable
{
    private static readonly TimeSpan WantedWithin = TimeSpan.FromSeconds(3), IdleStop = TimeSpan.FromSeconds(20),
        RetryAfter = TimeSpan.FromSeconds(15);

    private sealed class Renderer
    {
        public required string Key;
        public required Process Process;
        public required TcpListener Listener;
        public TcpClient? Client;
        public DateTime LastWanted = DateTime.UtcNow;
        public long Frames;
        public long FramesAtLog;
        public DateTime LoggedAt = DateTime.UtcNow;
    }

    private readonly Func<string> _readings;
    private readonly string? _godot, _projects;
    private readonly int _gpuIndex;
    private readonly Dictionary<string, Renderer> _running = [];
    private readonly Dictionary<string, DateTime> _failedAt = [];
    private readonly HashSet<string> _imported = new(StringComparer.OrdinalIgnoreCase);
    private readonly Timer _timer;
    private readonly object _gate = new();
    private bool _disposed;

    public GodotHost(Func<string> readings)
    {
        _readings = readings;
        _godot = FindGodot();
        _projects = FindProjects();
        _gpuIndex = int.TryParse(Environment.GetEnvironmentVariable("ROG20_GODOT_GPU"), out int g) ? g : 1;
        if (_godot == null || _projects == null)
            Console.WriteLine($"godot: {(_godot == null ? "Godot 4 console binary not found (winget install GodotEngine.GodotEngine)" : "godot/ project folder not found")}; Godot scenes will show their placeholder");
        _timer = new Timer(_ => Tick(), null, 250, 250);
    }

    private void Tick()
    {
        if (_godot == null || _projects == null) return;
        // A timer callback: an exception escaping it (the import's Process.Start, a socket error) would end the engine.
        try { TickLocked(); }
        catch (Exception e) { Console.WriteLine($"{DateTime.Now:HH:mm:ss} [godot] {e.GetType().Name}: {e.Message}"); }
    }

    private void TickLocked()
    {
        lock (_gate)
        {
            if (_disposed) return;
            var now = DateTime.UtcNow;
            var wanted = ExternalFrames.Wanted(WantedWithin).ToHashSet();
            foreach (var key in wanted)
            {
                if (_running.TryGetValue(key, out var r)) { r.LastWanted = now; continue; }
                if (_failedAt.TryGetValue(key, out var failed) && now - failed < RetryAfter) continue;
                Start(key);
            }
            string line = _readings() + "\n";
            foreach (var r in _running.Values.ToList())
            {
                if (r.Process.HasExited)
                {
                    Log(r.Key, $"exited with code {r.Process.ExitCode} after {r.Frames} frames");
                    _failedAt[r.Key] = now;
                    Stop(r);
                }
                else if (now - r.LastWanted > IdleStop)
                {
                    Log(r.Key, "not on screen; stopping");
                    Stop(r);
                }
                else if (r.Client is { Connected: true } c)
                {
                    try { c.GetStream().Write(Encoding.UTF8.GetBytes(line)); }
                    catch (Exception e) when (e is IOException or ObjectDisposedException) { }
                    if (now - r.LoggedAt >= TimeSpan.FromSeconds(30))
                    {
                        long frames = Interlocked.Read(ref r.Frames);
                        Log(r.Key, $"{(frames - r.FramesAtLog) / (now - r.LoggedAt).TotalSeconds:0.0} fps from Godot");
                        r.FramesAtLog = frames;
                        r.LoggedAt = now;
                    }
                }
            }
        }
    }

    private void Start(string key)
    {
        string id = key[..key.IndexOf(':')], target = key[(key.IndexOf(':') + 1)..];
        if (SceneRegistry.Find(id) is not GodotScene scene) return;
        string dir = Path.Combine(_projects!, scene.Project);
        if (!File.Exists(Path.Combine(dir, "project.godot")))
        {
            Log(key, $"no Godot project at {dir}");
            _failedAt[key] = DateTime.UtcNow;
            return;
        }
        // A fresh checkout has no .godot import cache (it's not in git), and a cache can be partial (a run before
        // any import creates the folder): without it fonts and other resources fail to load. So import once per
        // project per engine session, synchronously (headless, a few seconds), before its first run.
        if (_imported.Add(dir))
        {
            Log(key, "importing project resources (first run)");
            using var import = Process.Start(new ProcessStartInfo(_godot!, $"--headless --path \"{dir}\" --import")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            });
            if (import != null)
            {
                // Drain the (chatty) output, or a full pipe blocks the import.
                import.OutputDataReceived += (_, _) => { };
                import.ErrorDataReceived += (_, _) => { };
                import.BeginOutputReadLine();
                import.BeginErrorReadLine();
                if (!import.WaitForExit(180_000)) { try { import.Kill(); } catch { } Log(key, "import timed out"); }
            }
        }
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        string size = target == "aio" ? $"{Panels.W / 2}x{Panels.H}" : $"{Panels.W / 2}x{Panels.H / 2}";
        var psi = new ProcessStartInfo(_godot!,
            $"--path \"{dir}\" --rendering-driver vulkan --gpu-index {_gpuIndex} -- --port={port} --size={size}")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        Process process;
        try { process = Process.Start(psi)!; }
        catch (Exception e)
        {
            Log(key, $"could not start Godot: {e.Message}");
            listener.Stop();
            _failedAt[key] = DateTime.UtcNow;
            return;
        }
        process.OutputDataReceived += (_, e) => { if (e.Data is { Length: > 0 } d && (d.Contains("REFUS") || d.Contains("ERROR"))) Log(key, d); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is { Length: > 0 } d) Log(key, d); };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        var r = new Renderer { Key = key, Process = process, Listener = listener };
        _running[key] = r;
        Log(key, $"started {scene.Project} at {size} (pid {process.Id}, port {port})");
        new Thread(() => Receive(r)) { IsBackground = true, Name = $"godot {key}" }.Start();
    }

    /// <summary>Accepts the renderer's connection and publishes every frame it sends.</summary>
    private void Receive(Renderer r)
    {
        try
        {
            var client = r.Listener.AcceptTcpClient();
            client.NoDelay = true;
            lock (_gate) r.Client = client;
            var stream = new BufferedStream(client.GetStream(), 1 << 20);
            var header = new byte[16];
            byte[] pixels = [];
            while (true)
            {
                // "RGF2" | u32 width | u32 height | u32 length | raw RGBA8 (template main.gd).
                stream.ReadExactly(header);
                if (header[0] != 'R' || header[1] != 'G' || header[2] != 'F' || header[3] != '2')
                    throw new InvalidDataException("bad frame header");
                int w = BitConverter.ToInt32(header, 4), h = BitConverter.ToInt32(header, 8), length = BitConverter.ToInt32(header, 12);
                if (w <= 0 || h <= 0 || w > 4096 || h > 4096 || length != w * h * 4)
                    throw new InvalidDataException($"bad frame {w}x{h}, {length} bytes");
                if (pixels.Length != length) pixels = new byte[length];
                stream.ReadExactly(pixels);
                var info = new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Opaque);
                var image = SKImage.FromPixelCopy(info, pixels);
                if (image == null) continue;
                ExternalFrames.Publish(r.Key, image);
                if (Interlocked.Increment(ref r.Frames) == 1) Log(r.Key, "first frame received");
            }
        }
        // A closed link (the renderer stopped, or the host is shutting down) ends up here in several forms
        // (IOException, ObjectDisposedException, NotSupportedException from a closed BufferedStream, ...).
        // This thread must never take the engine down, so everything ends the loop.
        catch (Exception e)
        {
            if (e is not (IOException or SocketException or ObjectDisposedException or NotSupportedException or EndOfStreamException))
                Log(r.Key, $"frame link: {e.GetType().Name}: {e.Message}");
        }
    }

    private void Stop(Renderer r)
    {
        _running.Remove(r.Key);
        try { r.Client?.Close(); } catch { }
        try { r.Listener.Stop(); } catch { }
        try { if (!r.Process.HasExited) r.Process.Kill(); } catch { }
        r.Process.Dispose();
        ExternalFrames.Clear(r.Key);
    }

    /// <summary>The readings Godot projects get: plain numbers (null when unavailable), loads 0-100.</summary>
    public static string ReadingsJson(DashboardState st)
    {
        var s = st.Now;
        var sb = new StringBuilder("{");
        void Num(string name, float v) => sb.Append('"').Append(name).Append("\":")
            .Append(float.IsNaN(v) ? "null" : v.ToString("0.###", CultureInfo.InvariantCulture)).Append(',');
        void Arr(string name, IEnumerable<float> vs) => sb.Append('"').Append(name).Append("\":[")
            .Append(string.Join(",", vs.Select(v => float.IsNaN(v) ? "null" : v.ToString("0.#", CultureInfo.InvariantCulture)))).Append("],");
        Num("cpuTemp", s.CpuTemp); Num("cpuLoad", s.CpuLoad); Num("cpuPower", s.CpuPower); Num("cpuClock", s.CpuClock);
        Num("ccd1", s.Ccd1); Num("ccd2", s.Ccd2);
        Num("gpuTemp", s.GpuTemp); Num("gpuLoad", s.GpuLoad); Num("gpuPower", s.GpuPower); Num("gpuClock", s.GpuCoreClock);
        Num("gpuMemTemp", s.GpuMemJunction); Num("vramUsedGb", s.VramUsedMb / 1024f); Num("vramTotalGb", s.VramTotalMb / 1024f);
        Num("pumpRpm", s.PumpRpm); Arr("fanRpm", s.RadiatorFans); Arr("gpuFanRpm", s.GpuFans); Arr("coreLoads", s.CoreLoads);
        Num("gpuVoltage", s.GpuVoltage); Num("gpuPowerLimitPct", s.GpuPowerLimitPct); Num("gpuMemCtrlLoad", s.GpuMemCtrlLoad);
        Num("gpuBusLoad", s.GpuBusLoad); Num("gpuVideoLoad", s.GpuVideoLoad); Num("pcieRx", s.PcieRx); Num("pcieTx", s.PcieTx);
        Arr("gpuFanDuty", s.GpuFanDuty); Arr("corePowers", s.CorePowers); Arr("coreVids", s.CoreVids);
        Num("pumpDuty", s.PumpDuty); Arr("fanDuty", s.RadiatorFanDuty); Arr("dimmTemps", s.DimmTemps);
        Num("ramUsedGb", s.RamUsedGb); Num("ramTotalGb", s.RamTotalGb);
        Num("netDown", s.NetDown); Num("netUp", s.NetUp);
        Num("fps", st.Game?.Fps ?? float.NaN);
        sb.Append("\"time\":\"").Append(SceneClock.Now.ToString("HH:mm", CultureInfo.InvariantCulture)).Append("\"}");
        return sb.ToString();
    }

    private static string? FindGodot()
    {
        if (Environment.GetEnvironmentVariable("ROG20_GODOT") is { Length: > 0 } env && File.Exists(env)) return env;
        string packages = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WinGet\Packages");
        if (!Directory.Exists(packages)) return null;
        return Directory.EnumerateDirectories(packages, "GodotEngine.GodotEngine*")
            .SelectMany(d => Directory.EnumerateFiles(d, "Godot_v4*_console.exe"))
            .OrderByDescending(f => f, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
    }

    /// <summary>
    /// The repository's godot/ folder: ROG20_GODOT_PROJECTS if set (for builds outside the repository), else found
    /// by walking up from the engine's folder.
    /// </summary>
    private static string? FindProjects()
    {
        if (Environment.GetEnvironmentVariable("ROG20_GODOT_PROJECTS") is { Length: > 0 } env && Directory.Exists(env)) return env;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, "godot");
            if (Directory.Exists(Path.Combine(candidate, "_template"))) return candidate;
        }
        return null;
    }

    private static void Log(string key, string msg) => Console.WriteLine($"{DateTime.Now:HH:mm:ss} [godot {key}] {msg}");

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            foreach (var r in _running.Values.ToList()) Stop(r);
        }
        _timer.Dispose();
    }
}
