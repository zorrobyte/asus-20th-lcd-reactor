using System.IO;
using System.IO.Pipes;
using System.Text;
using Rog20Monitor;

namespace Rog20Control;

/// <summary>
/// Keeps a connection to the engine's control pipe, reconnecting every couple of seconds while it's away.
/// Events are raised on a background thread.
/// </summary>
public sealed class EngineClient : IDisposable
{
    private readonly string _pipeName;
    private readonly CancellationTokenSource _cts = new();
    private readonly object _gate = new();
    private StreamWriter? _writer;

    public EngineClient(string pipeName = ControlProtocol.PipeName) => _pipeName = pipeName;

    public event Action<ControlMessage>? Message;

    /// <summary>Connected (true) or lost (false).</summary>
    public event Action<bool>? ConnectionChanged;

    public bool Connected { get; private set; }

    /// <summary>The pipe exists but refused us: the engine runs as another user.</summary>
    public bool AccessDenied { get; private set; }

    public void Start() => _ = Task.Run(Loop);

    private async Task Loop()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                await pipe.ConnectAsync(1000, _cts.Token);
                AccessDenied = false;
                lock (_gate) _writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
                SetConnected(true);
                using var reader = new StreamReader(pipe, Encoding.UTF8);
                while (await reader.ReadLineAsync(_cts.Token) is { } line)
                    if (ControlProtocol.Decode(line) is { } m) Message?.Invoke(m);
            }
            catch (UnauthorizedAccessException) { AccessDenied = true; }
            catch (Exception e) when (e is TimeoutException or IOException or OperationCanceledException or ObjectDisposedException) { }
            finally
            {
                lock (_gate) _writer = null;
                SetConnected(false);
            }
            try { await Task.Delay(1500, _cts.Token); } catch (OperationCanceledException) { }
        }
    }

    private void SetConnected(bool value)
    {
        if (Connected == value) return;
        Connected = value;
        ConnectionChanged?.Invoke(value);
    }

    /// <summary>Sends a command; silently dropped while disconnected.</summary>
    public void Send(ControlMessage m)
    {
        lock (_gate)
        {
            try { _writer?.WriteLine(ControlProtocol.Encode(m)); }
            catch (Exception e) when (e is IOException or ObjectDisposedException) { _writer = null; }
        }
    }

    public void Dispose() => _cts.Cancel();
}
