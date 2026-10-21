using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Rog20Monitor;

namespace Rog20Screen;

/// <summary>
/// Listens on 127.0.0.1:<see cref="Wire.DevicePort"/> (the PC reaches it with `adb forward`), reads
/// <see cref="ScreenUpdate"/> JSON lines and feeds them into a <see cref="DashboardState"/>, which smooths the
/// readings and keeps history exactly as the PC does. Accepts one client at a time; any socket error drops
/// back to Accept, so the PC can reconnect at will.
/// </summary>
public sealed class DataLink : IDisposable
{
    private readonly CancellationTokenSource _cts = new();
    private TcpListener? _listener;
    private volatile ScreenUpdate? _latest;
    private long _receivedAt;

    public DashboardState State { get; } = new();
    public ScreenUpdate? Latest => _latest;
    public bool Connected { get; private set; }

    /// <summary>Seconds since the last update arrived (infinity before the first one).</summary>
    public double SecondsSinceUpdate =>
        _latest == null ? double.PositiveInfinity : Stopwatch.GetElapsedTime(Interlocked.Read(ref _receivedAt)).TotalSeconds;

    public void Start() => new Thread(Run) { IsBackground = true, Name = "DataLink" }.Start();

    private void Run()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                _listener = new TcpListener(IPAddress.Loopback, Wire.DevicePort);
                _listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                _listener.Start(1);
                Android.Util.Log.Info(MainActivity.Tag, $"listening on 127.0.0.1:{Wire.DevicePort}");
                while (!_cts.IsCancellationRequested)
                {
                    using var client = _listener.AcceptTcpClient();
                    client.NoDelay = true;
                    client.ReceiveTimeout = 10000; // drop silent peers so a new one can connect
                    Connected = true;
                    Android.Util.Log.Info(MainActivity.Tag, "PC connected");
                    try { ReadClient(client); }
                    catch (Exception ex) { Android.Util.Log.Info(MainActivity.Tag, "PC dropped: " + ex.GetType().Name); }
                    finally { Connected = false; }
                }
            }
            catch (Exception ex) when (!_cts.IsCancellationRequested)
            {
                Android.Util.Log.Warn(MainActivity.Tag, "listener error: " + ex.Message);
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
            if (Wire.Decode(line) is not { } u) continue;
            State.Game = u.Game;
            State.Push(u.Now);
            Interlocked.Exchange(ref _receivedAt, Stopwatch.GetTimestamp());
            _latest = u;
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _listener?.Stop(); } catch { }
    }
}
