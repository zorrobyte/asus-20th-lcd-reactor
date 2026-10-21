using System.Diagnostics;
using System.Net.Sockets;
using System.Text;

namespace Rog20Monitor;

/// <summary>
/// Drives one screen through the on-device renderer (the Rog20Screen Android app): installs or updates the
/// app over ADB when the bundled APK differs, forwards a local TCP port to the app, launches it with the
/// screen's role and streams <see cref="ScreenUpdate"/> lines to it. The app is an ordinary user app launched
/// on top of the stock HomeUI, which stays installed and remains the home screen; nothing on the system
/// partitions is touched. <see cref="Connected"/> is false whenever the app isn't reachable, so the caller
/// can fall back to streaming JPEGs over HID.
/// </summary>
public sealed class NativeLink : IDisposable
{
    public const string Package = "com.zorrobyte.rog20screen";
    public const string Activity = Package + ".MainActivity";

    private readonly string _serial, _role, _apk;
    private readonly int _localPort;
    private readonly object _gate = new();
    private TcpClient? _client;
    private Stream? _stream;
    private DateTime _nextAttempt = DateTime.MinValue;

    public string Role => _role;
    public bool Connected { get { lock (_gate) return _stream != null; } }

    public NativeLink(string serial, string role, int localPort, string apk)
    {
        _serial = serial;
        _role = role;
        _localPort = localPort;
        _apk = apk;
    }

    /// <summary>Connects if needed (rate-limited); call regularly from a supervisor loop.</summary>
    public void EnsureConnected()
    {
        if (Connected || DateTime.UtcNow < _nextAttempt) return;
        _nextAttempt = DateTime.UtcNow.AddSeconds(10);
        try
        {
            InstallIfNeeded();
            Adb($"forward tcp:{_localPort} tcp:{Wire.DevicePort}");
            if (string.IsNullOrWhiteSpace(Adb($"shell pidof {Package}")))
                Adb($"shell am start -n {Package}/{Activity} --es role {_role}");

            for (int i = 0; i < 20; i++) // the app needs a moment to start listening
            {
                var client = new TcpClient { NoDelay = true, SendTimeout = 2000 };
                try
                {
                    client.Connect("127.0.0.1", _localPort);
                    lock (_gate) { _client = client; _stream = client.GetStream(); }
                    Log("connected");
                    return;
                }
                catch (SocketException) { client.Dispose(); Thread.Sleep(500); }
            }
            Log("app not reachable; using JPEG streaming");
        }
        catch (Exception e) { Log($"setup failed: {e.Message}"); }
    }

    /// <summary>Sends one update; a write failure drops the connection until the next EnsureConnected.</summary>
    public void Send(string line)
    {
        lock (_gate)
        {
            if (_stream == null) return;
            try
            {
                _stream.Write(Encoding.UTF8.GetBytes(line + "\n"));
            }
            catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException)
            {
                Log($"disconnected: {e.Message}");
                CloseLocked();
            }
        }
    }

    private void InstallIfNeeded()
    {
        if (!File.Exists(_apk)) throw new FileNotFoundException("screen app APK not built", _apk);
        string want = File.ReadAllText(Path.ChangeExtension(_apk, ".version")).Trim();
        string have = Adb($"shell dumpsys package {Package}").Split('\n')
            .Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("versionName="))?["versionName=".Length..] ?? "";
        if (have == want) return;
        Log($"installing screen app {want} (device has '{have}')");
        Adb($"install -r \"{_apk}\"", timeoutMs: 120_000);
    }

    private string Adb(string args, int timeoutMs = 15_000)
    {
        var psi = new ProcessStartInfo("adb", $"-s {_serial} {args}")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("adb not found");
        var output = p.StandardOutput.ReadToEndAsync();
        if (!p.WaitForExit(timeoutMs))
        {
            p.Kill();
            throw new TimeoutException($"adb {args} timed out");
        }
        return output.Result;
    }

    private void Log(string msg) => Console.WriteLine($"{DateTime.Now:HH:mm:ss} [{_role} native] {msg}");

    private void CloseLocked()
    {
        _stream?.Dispose();
        _client?.Dispose();
        _stream = null;
        _client = null;
    }

    /// <summary>Disconnects and stops the app, so the stock HomeUI shows again.</summary>
    public void Dispose()
    {
        lock (_gate) CloseLocked();
        try { Adb($"shell am force-stop {Package}"); } catch { }
    }
}
