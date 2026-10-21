using System.Diagnostics;
using System.IO.Compression;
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

    /// <summary>
    /// False once the screen turned out not to have the app; until then assumed true, so a screen that has it
    /// never gets JPEG frames, not even while the app starts.
    /// </summary>
    public bool Registered { get; private set; } = true;

    /// <summary>True while the app is being pushed; the caller pauses HID streaming so the USB link carries only ADB.</summary>
    public bool Updating { get; private set; }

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
            // Launch only if the app isn't running (it closes itself when the PC goes quiet). Relaunching a running
            // app pauses and resumes it, which costs it its GL context.
            if (Adb($"shell pidof {Package}").Trim() == "")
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

    /// <summary>
    /// The screen firmware blocks app installs, so the app is registered once as a system app whose APK and
    /// native libraries are symlinked from /product/app/PhotoTable into /data/rog20 (see android/README.md).
    /// Updating is then a push into /data/rog20 plus an app restart; all managed code lives in
    /// lib/arm64/libassembly-store.so. Screens without that one-time setup are skipped.
    /// </summary>
    private void InstallIfNeeded()
    {
        if (!File.Exists(_apk)) throw new FileNotFoundException("screen app APK not built", _apk);
        if (!Adb($"shell pm path {Package}").Contains("package:"))
        {
            Registered = false;
            _nextAttempt = DateTime.UtcNow.AddMinutes(10);
            throw new InvalidOperationException("screen app not registered on this screen (one-time setup: android/README.md)");
        }

        string want;
        using (var f = File.OpenRead(_apk)) want = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(f))[..16];
        string have = Adb("shell cat /data/rog20/version").Trim();
        if (have == want) return;
        Log($"updating screen app to {want} (screen has '{have}')");

        // Per screen, so a leftover folder from another screen's update never mixes in.
        string libs = Path.Combine(Path.GetTempPath(), $"rog20screen-libs-{_role}-{want}");
        Directory.CreateDirectory(libs);
        using (var zip = ZipFile.OpenRead(_apk))
            foreach (var e in zip.Entries.Where(e => e.FullName.StartsWith("lib/arm64-v8a/") && e.Name.EndsWith(".so")))
                e.ExtractToFile(Path.Combine(libs, e.Name), overwrite: true);

        Updating = true;
        try
        {
            Thread.Sleep(500); // let a JPEG frame already in flight finish
            Adb($"shell am force-stop {Package}");
            Adb($"push \"{_apk}\" /data/rog20/Rog20Screen.apk", timeoutMs: 120_000);
            if (Directory.EnumerateFiles(libs).Any()) // the plain-Java app has no native libraries
                Adb($"push \"{libs}{Path.DirectorySeparatorChar}.\" /data/rog20/lib/arm64/", timeoutMs: 120_000);
            Adb("shell \"chmod 644 /data/rog20/Rog20Screen.apk /data/rog20/lib/arm64/*.so; " +
                "chcon -R u:object_r:system_file:s0 /data/rog20; echo " + want + " > /data/rog20/version\"");
        }
        finally { Updating = false; }
        Directory.Delete(libs, recursive: true);
        Log("updated");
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

    /// <summary>
    /// Disconnects and stops the app, so the stock HomeUI shows again. Deleting the app's heartbeat tells the
    /// screen's ADB watchdog this stop is on purpose (otherwise it would take the silence for a wedged ADB).
    /// </summary>
    public void Dispose()
    {
        lock (_gate) CloseLocked();
        try { Adb($"shell \"rm -f /data/user/0/{Package}/files/heartbeat; am force-stop {Package}\""); } catch { }
    }
}
