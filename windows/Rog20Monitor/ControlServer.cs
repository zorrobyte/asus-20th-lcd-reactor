using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading.Channels;

// The engine only runs on Windows (HID, D3D12, PawnIO, named-pipe ACLs).
[assembly: System.Runtime.Versioning.SupportedOSPlatform("windows")]

namespace Rog20Monitor;

/// <summary>
/// The control channel for Rog20Control: a local named pipe carrying <see cref="ControlMessage"/> lines.
///
/// A pipe rather than a loopback socket because the engine runs elevated and the app does not: the pipe's
/// ACL admits only this user (plus SYSTEM and Administrators), so other local accounts can neither watch
/// nor steer the screens, nothing listens on the network stack, and there's no port to collide with. Every
/// client gets its own bounded queue; a slow one loses old messages instead of stalling the engine.
/// </summary>
public sealed class ControlServer : IDisposable
{
    private readonly CancellationTokenSource _cts = new();
    private readonly List<Client> _clients = [];
    private int _count;

    /// <summary>A command from a client (show, resume, reload, quit).</summary>
    public event Action<ControlMessage>? Command;

    /// <summary>Sent to each client right after it connects (hello, recent log lines, status).</summary>
    public Func<IEnumerable<ControlMessage>> Greeting { get; set; } = () => [];

    public bool HasClients => Volatile.Read(ref _count) > 0;

    public void Start(string name = ControlProtocol.PipeName) => _ = Task.Run(() => AcceptLoop(name));

    public void Broadcast(ControlMessage m)
    {
        if (!HasClients) return;
        string line = ControlProtocol.Encode(m);
        lock (_clients)
            foreach (var c in _clients) c.Queue.Writer.TryWrite(line);
    }

    private async Task AcceptLoop(string name)
    {
        bool first = true;
        while (!_cts.IsCancellationRequested)
        {
            NamedPipeServerStream pipe;
            try
            {
                // The first instance insists on being first: a second engine (say, --bench next to the real one)
                // must not take over the real one's pipe name.
                pipe = NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | (first ? PipeOptions.FirstPipeInstance : 0),
                    0, 0, Security());
            }
            catch (Exception e) when (first && e is IOException or UnauthorizedAccessException)
            {
                Console.WriteLine($"control channel unavailable (another engine has \\\\.\\pipe\\{name}?): {e.Message}");
                return;
            }
            catch (Exception e) when (!first && e is IOException or UnauthorizedAccessException)
            {
                // Later instances failing (out of handles, say) must not end the accept loop quietly for good.
                Console.WriteLine($"control channel: couldn't listen again ({e.Message}); retrying");
                try { await Task.Delay(2000, _cts.Token); } catch (OperationCanceledException) { return; }
                continue;
            }
            if (first) Console.WriteLine($"control channel: \\\\.\\pipe\\{name}");
            first = false;
            try
            {
                await pipe.WaitForConnectionAsync(_cts.Token);
            }
            catch (OperationCanceledException)
            {
                pipe.Dispose();
                return;
            }
            catch (IOException)
            {
                pipe.Dispose();
                continue;
            }
            var client = new Client(pipe);
            lock (_clients) _clients.Add(client);
            Interlocked.Increment(ref _count);
            try
            {
                foreach (var m in Greeting()) client.Queue.Writer.TryWrite(ControlProtocol.Encode(m));
            }
            catch (Exception e)
            {
                // A failing greeting must not end the accept loop; the client just gets no backlog.
                Console.WriteLine($"control: greeting failed: {e.Message}");
            }
            _ = Serve(client);
        }
    }

    private async Task Serve(Client client)
    {
        var writer = Task.Run(async () =>
        {
            // UTF-8 without a BOM: the reader on the other side expects plain JSON lines.
            using var w = new StreamWriter(client.Pipe, new UTF8Encoding(false), 1 << 16, leaveOpen: true);
            await foreach (var line in client.Queue.Reader.ReadAllAsync(_cts.Token))
            {
                await w.WriteAsync(line);
                await w.WriteAsync('\n');
                if (client.Queue.Reader.Count == 0) await w.FlushAsync();
            }
        });
        try
        {
            using var r = new StreamReader(client.Pipe, Encoding.UTF8, false, 4096, leaveOpen: true);
            while (await r.ReadLineAsync(_cts.Token) is { } line)
                if (ControlProtocol.Decode(line) is { } m)
                {
                    try { Command?.Invoke(m); }
                    catch (Exception e) { Console.WriteLine($"control: {m.Type} failed: {e.Message}"); }
                }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException) { }
        finally
        {
            lock (_clients) _clients.Remove(client);
            Interlocked.Decrement(ref _count);
            client.Queue.Writer.TryComplete();
            try { await writer; } catch { }
            client.Pipe.Dispose();
        }
    }

    /// <summary>This user (elevated or not), SYSTEM and Administrators; nobody else.</summary>
    private static PipeSecurity Security()
    {
        var s = new PipeSecurity();
        var me = WindowsIdentity.GetCurrent().User!;
        s.AddAccessRule(new PipeAccessRule(me, PipeAccessRights.FullControl, AccessControlType.Allow));
        s.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            PipeAccessRights.FullControl, AccessControlType.Allow));
        s.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.FullControl, AccessControlType.Allow));
        return s;
    }

    public void Dispose()
    {
        _cts.Cancel();
        lock (_clients)
            foreach (var c in _clients) c.Pipe.Dispose();
    }

    private sealed class Client(NamedPipeServerStream pipe)
    {
        public NamedPipeServerStream Pipe { get; } = pipe;

        public Channel<string> Queue { get; } = Channel.CreateBounded<string>(
            new BoundedChannelOptions(512) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
    }
}
