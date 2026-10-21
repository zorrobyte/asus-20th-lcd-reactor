using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Rog20Screen;

/// <summary>Latest values received from the PC. Immutable snapshot swapped atomically.</summary>
public sealed record Telemetry(double T, double CpuTemp, string Text, long ReceivedTicks, int Lines);

/// <summary>
/// Listens on 127.0.0.1:47020 (reach it from the PC with `adb forward tcp:47020 tcp:47020`).
/// Accepts one client at a time, reads newline-delimited JSON, keeps only the latest parsed line.
/// Any socket error just drops back to Accept, so the PC side can reconnect at will.
/// </summary>
public sealed class DataLink : IDisposable
{
    public const int Port = 47020;
    private readonly CancellationTokenSource _cts = new();
    private TcpListener? _listener;
    private volatile Telemetry? _latest;
    private volatile bool _connected;
    private int _lines;

    public Telemetry? Latest => _latest;
    public bool Connected => _connected;

    public void Start()
    {
        var th = new Thread(Run) { IsBackground = true, Name = "DataLink" };
        th.Start();
    }

    private void Run()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                _listener = new TcpListener(IPAddress.Loopback, Port);
                _listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                _listener.Start(1);
                Android.Util.Log.Info(MainActivity.Tag, $"DataLink listening on 127.0.0.1:{Port}");
                while (!_cts.IsCancellationRequested)
                {
                    using var client = _listener.AcceptTcpClient();
                    client.NoDelay = true;
                    client.ReceiveTimeout = 10000; // drop silent peers so a new one can connect
                    _connected = true;
                    Android.Util.Log.Info(MainActivity.Tag, "DataLink client connected");
                    try { ReadClient(client); }
                    catch (Exception ex) { Android.Util.Log.Info(MainActivity.Tag, "DataLink client dropped: " + ex.GetType().Name); }
                    finally { _connected = false; }
                }
            }
            catch (Exception ex) when (!_cts.IsCancellationRequested)
            {
                Android.Util.Log.Warn(MainActivity.Tag, "DataLink listener error: " + ex.Message);
                try { _listener?.Stop(); } catch { }
                Thread.Sleep(1000);
            }
            catch { break; }
        }
    }

    private void ReadClient(TcpClient client)
    {
        using var reader = new StreamReader(client.GetStream(), Encoding.UTF8);
        string? line;
        while (!_cts.IsCancellationRequested && (line = reader.ReadLine()) != null)
        {
            if (line.Length == 0) continue;
            try
            {
                using var doc = JsonDocument.Parse(line);
                var r = doc.RootElement;
                double t = r.TryGetProperty("t", out var te) && te.ValueKind == JsonValueKind.Number ? te.GetDouble() : 0;
                double cpu = r.TryGetProperty("cpuTemp", out var ce) && ce.ValueKind == JsonValueKind.Number ? ce.GetDouble() : double.NaN;
                string text = r.TryGetProperty("text", out var xe) && xe.ValueKind == JsonValueKind.String ? xe.GetString() ?? "" : "";
                _latest = new Telemetry(t, cpu, text, Environment.TickCount64, Interlocked.Increment(ref _lines));
            }
            catch (JsonException) { /* ignore malformed line */ }
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _listener?.Stop(); } catch { }
    }
}
