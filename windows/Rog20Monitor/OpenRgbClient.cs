using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Sockets;
using System.Text;

namespace Rog20Monitor;

/// <summary>
/// A raw-TCP client for the OpenRGB SDK server (the OpenRGB Windows service, 127.0.0.1:6742). No NuGet package:
/// the protocol is small, and the existing .NET clients predate protocol 6.
///
/// Wire format: every packet is a 16-byte header "ORGB" + uint32 dev_id + uint32 pkt_id + uint32 size (little-endian),
/// then size bytes. Facts checked against the source of the installed build (C:\Users\Zorro\dev\OpenRGB,
/// NetworkServer.cpp / RGBController.cpp, protocol 6):
/// <list type="bullet">
/// <item>Protocol is min(client, server); a client that never asks stays at 0. Below 6, pkt_dev_id is the device
/// <em>index</em>; from 6 it is a stable controller <em>ID</em> (REQUEST_CONTROLLER_COUNT then also lists the IDs).
/// IDs survive a re-enumeration (hotplug), so a packet for a device that just went away gets an INVALID_ID ACK
/// instead of landing on whichever device slid into its index.</item>
/// <item>From 6 the server ACKs (pkt 10: acked pkt_id + status) every request, replies included. Below 6 it sends
/// none. The ACK for UPDATELEDS comes only after the controller's previous hardware write finished (the server
/// takes the controller's lock exclusively, which waits out the device thread's write), so one UPDATELEDS in flight
/// per device is natural flow control: a slow SMBus device (RAM) can't pile up the server's unbounded queue.</item>
/// <item>A protocol-6 client also gets SIGNALUPDATE (1150) pushes whenever any controller updates (ours included):
/// colours for UpdateLEDs, the whole device description otherwise. Read and mostly dropped here.</item>
/// <item>A "local client" (SET_CLIENT_FLAGS 1&lt;&lt;16 from 127.0.0.1) is also sent every service log line, so the
/// long-lived connection doesn't ask for it; profile load/list use a short-lived local connection
/// (<see cref="LoadProfile"/>), as orgb_profile.py does.</item>
/// <item>DEVICE_LIST_UPDATED (100) is pushed to every client on hotplug/rescan; PROFILE_LIST_UPDATED (160) and
/// detection progress (101-103) too. Unknown packets are skipped by size.</item>
/// </list>
/// Requests are meant to be made from one thread (the lighting loop); a reader thread handles everything coming in.
/// </summary>
public sealed class OpenRgbClient : IDisposable
{
    public const uint MaxProtocol = 6;

    private const uint PktControllerCount = 0, PktControllerData = 1, PktAck = 10, PktProtocolVersion = 40,
        PktSetClientName = 50, PktSetServerName = 51, PktSetClientFlags = 52, PktSetServerFlags = 53,
        PktDeviceListUpdated = 100, PktGetProfileList = 150, PktLoadProfile = 152, PktProfileListUpdated = 160,
        PktUpdateLeds = 1050, PktUpdateZoneLeds = 1051, PktSetCustomMode = 1100, PktUpdateMode = 1101, PktSignalUpdate = 1150;

    public const uint FlagRequestLocalClient = 1 << 16;

    private readonly TcpClient _tcp;
    private readonly NetworkStream _stream;
    private readonly Thread _reader;
    private readonly object _sendLock = new();
    // Replies by packet id (one request of a kind at a time: the lighting loop is the only caller).
    private readonly ConcurrentDictionary<uint, TaskCompletionSource<(uint Dev, byte[]? Data)>> _replies = new();
    // ACK waiters by (dev, acked packet id).
    private readonly ConcurrentDictionary<(uint, uint), TaskCompletionSource<uint>> _acks = new();
    // UPDATELEDS in flight per device: when it was sent (Stopwatch ticks).
    private readonly ConcurrentDictionary<uint, long> _inflight = new();
    private readonly ConcurrentDictionary<uint, int> _zonesPending = new(); // UpdateZoneLeds: zone ACKs still to come per device
    private volatile bool _closed;

    /// <summary>Negotiated protocol version.</summary>
    public uint Protocol { get; private set; }

    public uint ServerProtocol { get; private set; }
    public string ServerName { get; private set; } = "";

    /// <summary>The server granted local-client status (asked for with <see cref="FlagRequestLocalClient"/>).</summary>
    public bool LocalClient { get; private set; }

    public bool Connected => !_closed;

    /// <summary>Why the connection ended, once it has.</summary>
    public string? CloseReason { get; private set; }

    /// <summary>Raised on the reader thread: devices appeared or went away; re-enumerate.</summary>
    public event Action? DeviceListUpdated;

    /// <summary>Raised on the reader thread with the new profile list.</summary>
    public event Action<string[]>? ProfileListUpdated;

    /// <summary>Raised on the reader thread for a non-colour SIGNALUPDATE (mode change etc.): (controller id, the device).</summary>
    public event Action<uint, OrgbDevice>? DeviceChanged;

    /// <summary>Raised on the reader thread when an UPDATELEDS is acknowledged: (controller id, round trip ms, status).</summary>
    public event Action<uint, double, uint>? LedsAcked;

    private OpenRgbClient(TcpClient tcp)
    {
        _tcp = tcp;
        _tcp.NoDelay = true; // small packets at 30 fps: don't let Nagle batch them
        _stream = tcp.GetStream();
        _reader = new Thread(ReadLoop) { IsBackground = true, Name = "openrgb-reader" };
    }

    /// <summary>Connects and negotiates the protocol. Throws (SocketException, IOException, TimeoutException) if it can't.</summary>
    public static OpenRgbClient Connect(string host, int port, string clientName, uint clientFlags = 0, int timeoutMs = 2000)
    {
        var tcp = new TcpClient();
        try
        {
            if (!tcp.ConnectAsync(host, port).Wait(timeoutMs)) throw new TimeoutException($"connecting to {host}:{port} timed out");
        }
        catch (AggregateException e) when (e.InnerException != null)
        {
            tcp.Dispose();
            throw e.InnerException;
        }
        catch
        {
            tcp.Dispose();
            throw;
        }
        var c = new OpenRgbClient(tcp);
        try
        {
            c._reader.Start();
            // Protocol first: the server stores it per client and the rest depends on it. A server too old to
            // answer (protocol 0) would leave us waiting; the official client gives it 1 s, too.
            var reply = c.Request(PktProtocolVersion, 0, U32(MaxProtocol), PktProtocolVersion, 1000);
            c.ServerProtocol = reply is { Length: >= 4 } ? BinaryPrimitives.ReadUInt32LittleEndian(reply) : 0;
            c.Protocol = Math.Min(c.ServerProtocol, MaxProtocol);
            c.Send(PktSetClientName, 0, Encoding.UTF8.GetBytes(clientName + "\0"));
            if (c.Protocol >= 6 && clientFlags != 0)
            {
                var flags = c.Request(PktSetClientFlags, 0, U32(clientFlags), PktSetServerFlags, timeoutMs);
                c.LocalClient = flags is { Length: >= 4 } && (BinaryPrimitives.ReadUInt32LittleEndian(flags) & FlagRequestLocalClient) != 0;
            }
            return c;
        }
        catch
        {
            c.Dispose();
            throw;
        }
    }

    // ------------------------------------------------------------------ requests

    /// <summary>The controllers' ids (protocol 6), or their indices 0..n-1 below that.</summary>
    public uint[] ControllerIds()
    {
        var data = Request(PktControllerCount, 0, [], PktControllerCount) ?? throw new IOException("no controller count reply");
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(data);
        if (Protocol < 6) return Enumerable.Range(0, (int)count).Select(i => (uint)i).ToArray();
        var ids = new uint[count];
        for (int i = 0; i < count; i++) ids[i] = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4 + i * 4));
        return ids;
    }

    /// <summary>One controller's description, or null if it's gone (the server answers an unknown id with just an ACK).</summary>
    public OrgbDevice? ControllerData(uint id)
    {
        // Below 6 the protocol for the description travels in the request; from 6 the negotiated one is used.
        var data = Request(PktControllerData, id, U32(Protocol), PktControllerData, 3000, ackEndsWait: true);
        if (data == null) return null;
        var dev = OrgbDevice.Parse(data, 4, Protocol); // a uint32 data size comes first
        dev.Id = id;
        return dev;
    }

    /// <summary>Sets mode <paramref name="modeIndex"/> with <paramref name="mode"/>'s settings. Returns the ACK status (0 = OK; always 0 below protocol 6).</summary>
    public uint UpdateMode(uint id, int modeIndex, OrgbMode mode)
    {
        var body = mode.Serialize(Protocol);
        var data = new byte[8 + body.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(data, (uint)data.Length);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4), modeIndex);
        body.CopyTo(data, 8);
        return SendAwaitAck(PktUpdateMode, id, data);
    }

    /// <summary>The server's own pick of a per-LED mode (Direct, then Custom, then Static).</summary>
    public uint SetCustomMode(uint id) => SendAwaitAck(PktSetCustomMode, id, []);

    /// <summary>
    /// True if an UPDATELEDS for this device is still waiting for its ACK (protocol 6), unless that's been longer than
    /// <paramref name="giveUpMs"/>: then the ACK is taken as lost.
    /// </summary>
    public bool Busy(uint id, double giveUpMs = 1000) =>
        _inflight.TryGetValue(id, out long sent) && Stopwatch.GetElapsedTime(sent).TotalMilliseconds < giveUpMs;

    /// <summary>Sends every LED colour of a device (0x00BBGGRR each). Doesn't wait; see <see cref="Busy"/>.</summary>
    public void UpdateLeds(uint id, ReadOnlySpan<uint> colors)
    {
        var data = new byte[6 + colors.Length * 4];
        BinaryPrimitives.WriteUInt32LittleEndian(data, (uint)data.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(4), (ushort)colors.Length);
        for (int i = 0; i < colors.Length; i++) BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(6 + i * 4), colors[i]);
        if (Protocol >= 6) _inflight[id] = Stopwatch.GetTimestamp();
        Send(PktUpdateLeds, id, data);
    }

    /// <summary>
    /// Sends some zones of a device (zone index, that zone's colours), one UPDATEZONELEDS each, tracked as one frame
    /// for <see cref="Busy"/>: it ends with the last zone's ACK. For devices where some zone must never be written.
    /// </summary>
    public void UpdateZoneLeds(uint id, IReadOnlyList<(int Zone, uint[] Colors)> zones)
    {
        if (zones.Count == 0) return;
        if (Protocol >= 6)
        {
            _zonesPending[id] = zones.Count;
            _inflight[id] = Stopwatch.GetTimestamp();
        }
        foreach (var (zone, colors) in zones)
        {
            var data = new byte[10 + colors.Length * 4];
            BinaryPrimitives.WriteUInt32LittleEndian(data, (uint)data.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), (uint)zone);
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(8), (ushort)colors.Length);
            for (int i = 0; i < colors.Length; i++) BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(10 + i * 4), colors[i]);
            Send(PktUpdateZoneLeds, id, data);
        }
    }

    public string[] ProfileList()
    {
        var data = Request(PktGetProfileList, 0, [], PktGetProfileList, 3000, ackEndsWait: true);
        return data == null ? [] : ParseProfileList(data);
    }

    /// <summary>Loads a saved profile on this connection. Returns the ACK status (0 = loaded; 5 = no such profile).</summary>
    public uint LoadProfileHere(string name) => SendAwaitAck(PktLoadProfile, 0, Encoding.UTF8.GetBytes(name + "\0"), 10_000);

    /// <summary>
    /// Profile operations on a short-lived local-client connection (what orgb_profile.py does): list the profiles
    /// and, if <paramref name="load"/> is given, load it. Returns the list and an error, or null if all went well.
    /// </summary>
    public static (string[] Profiles, string? Error) ProfileOp(string host, int port, string? load)
    {
        try
        {
            using var c = Connect(host, port, "Rog20Monitor (profiles)", FlagRequestLocalClient);
            if (c.Protocol < 2) return ([], $"OpenRGB server protocol {c.Protocol} has no profiles");
            var list = c.ProfileList();
            string? error = null;
            if (load != null)
            {
                uint status = c.LoadProfileHere(load);
                if (status != 0) error = $"loading profile \"{load}\" failed (status {status}" + (list.Contains(load) ? ")" : "; no such profile)");
            }
            return (list, error);
        }
        catch (Exception e) when (e is IOException or SocketException or TimeoutException or ObjectDisposedException)
        {
            return ([], $"profile request failed: {e.Message}");
        }
    }

    // ------------------------------------------------------------------ plumbing

    private static byte[] U32(uint v)
    {
        var b = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(b, v);
        return b;
    }

    private void Send(uint pktId, uint dev, byte[] data)
    {
        if (_closed) throw new IOException(CloseReason ?? "connection closed");
        var buf = new byte[16 + data.Length];
        "ORGB"u8.CopyTo(buf);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(4), dev);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(8), pktId);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(12), (uint)data.Length);
        data.CopyTo(buf, 16);
        try
        {
            lock (_sendLock) _stream.Write(buf);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or SocketException)
        {
            Close($"send failed: {e.Message}");
            throw new IOException(CloseReason, e);
        }
    }

    /// <summary>Sends and waits for the reply packet <paramref name="replyId"/>. With <paramref name="ackEndsWait"/>, an ACK
    /// for this request arriving first (the server had nothing to send) ends the wait with null.</summary>
    private byte[]? Request(uint pktId, uint dev, byte[] data, uint replyId, int timeoutMs = 3000, bool ackEndsWait = false)
    {
        var tcs = new TaskCompletionSource<(uint, byte[]?)>(TaskCreationOptions.RunContinuationsAsynchronously);
        _replies[replyId] = tcs;
        TaskCompletionSource<uint>? ack = null;
        if (ackEndsWait && Protocol >= 6)
        {
            ack = new TaskCompletionSource<uint>(TaskCreationOptions.RunContinuationsAsynchronously);
            _acks[(dev, pktId)] = ack;
        }
        try
        {
            Send(pktId, dev, data);
            var tasks = ack == null ? new Task[] { tcs.Task } : [tcs.Task, ack.Task];
            int done = Task.WaitAny(tasks, timeoutMs);
            if (done < 0)
            {
                // Below 6 an unknown device index gets no answer at all; treat that like "gone" rather than a dead link.
                if (ackEndsWait && Protocol < 6) return null;
                throw new TimeoutException($"no reply to packet {pktId} within {timeoutMs} ms");
            }
            if (tcs.Task.IsCompleted) return tcs.Task.Result.Item2 ?? throw new IOException(CloseReason ?? "connection closed");
            // The ACK came first, but the reply (if any) is sent before it on the same socket, so it's already here or never coming.
            if (ack!.Task.Result == uint.MaxValue) throw new IOException(CloseReason ?? "connection closed");
            return tcs.Task.IsCompleted ? tcs.Task.Result.Item2 : null;
        }
        finally
        {
            _replies.TryRemove(new KeyValuePair<uint, TaskCompletionSource<(uint, byte[]?)>>(replyId, tcs));
            if (ack != null) _acks.TryRemove(new KeyValuePair<(uint, uint), TaskCompletionSource<uint>>((dev, pktId), ack));
        }
    }

    private uint SendAwaitAck(uint pktId, uint dev, byte[] data, int timeoutMs = 3000)
    {
        if (Protocol < 6)
        {
            Send(pktId, dev, data);
            return 0;
        }
        var ack = new TaskCompletionSource<uint>(TaskCreationOptions.RunContinuationsAsynchronously);
        _acks[(dev, pktId)] = ack;
        try
        {
            Send(pktId, dev, data);
            if (!ack.Task.Wait(timeoutMs)) throw new TimeoutException($"no ACK for packet {pktId} within {timeoutMs} ms");
            if (ack.Task.Result == uint.MaxValue) throw new IOException(CloseReason ?? "connection closed");
            return ack.Task.Result;
        }
        finally
        {
            _acks.TryRemove(new KeyValuePair<(uint, uint), TaskCompletionSource<uint>>((dev, pktId), ack));
        }
    }

    private void ReadLoop()
    {
        var header = new byte[16];
        try
        {
            while (!_closed)
            {
                _stream.ReadExactly(header);
                if (!header.AsSpan(0, 4).SequenceEqual("ORGB"u8)) throw new IOException("bad packet magic (stream out of sync)");
                uint dev = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4));
                uint id = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8));
                uint size = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(12));
                if (size > 8 * 1024 * 1024) throw new IOException($"packet {id} too large ({size} bytes)");
                var data = new byte[size];
                _stream.ReadExactly(data);
                Dispatch(dev, id, data);
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or SocketException or EndOfStreamException)
        {
            Close(_closed ? "closed" : $"connection lost: {e.Message}");
        }
        catch (Exception e)
        {
            // A parser bug in a push handler must not leave a half-dead connection behind: drop it and reconnect.
            Close($"reader failed: {e.GetType().Name}: {e.Message}");
        }
    }

    private void Dispatch(uint dev, uint id, byte[] data)
    {
        switch (id)
        {
            case PktAck when data.Length >= 8:
                uint acked = BinaryPrimitives.ReadUInt32LittleEndian(data);
                uint status = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4));
                if (acked == PktUpdateLeds)
                {
                    if (_inflight.TryRemove(dev, out long sent))
                        LedsAcked?.Invoke(dev, Stopwatch.GetElapsedTime(sent).TotalMilliseconds, status);
                }
                else if (acked == PktUpdateZoneLeds)
                {
                    if (_zonesPending.AddOrUpdate(dev, 0, (_, n) => n - 1) <= 0 && _inflight.TryRemove(dev, out long sent))
                    {
                        _zonesPending.TryRemove(dev, out _);
                        LedsAcked?.Invoke(dev, Stopwatch.GetElapsedTime(sent).TotalMilliseconds, status);
                    }
                }
                else if (_acks.TryGetValue((dev, acked), out var waiter)) waiter.TrySetResult(status);
                break;
            case PktDeviceListUpdated:
                DeviceListUpdated?.Invoke();
                break;
            case PktProfileListUpdated:
                ProfileListUpdated?.Invoke(ParseProfileList(data));
                break;
            case PktSetServerName:
                ServerName = Encoding.UTF8.GetString(data).TrimEnd('\0');
                break;
            case PktSignalUpdate when data.Length >= 8:
                // uint32 size, uint32 reason (0 = UpdateLEDs: colours only, dropped), then the device description.
                uint reason = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4));
                if (reason != 0 && DeviceChanged != null)
                {
                    var d = OrgbDevice.Parse(data, 8, Protocol);
                    d.Id = dev;
                    DeviceChanged(dev, d);
                }
                break;
            default:
                if (_replies.TryGetValue(id, out var reply)) reply.TrySetResult((dev, data));
                break;
        }
    }

    private static string[] ParseProfileList(byte[] data)
    {
        // uint32 size, uint16 count, then count x (uint16 length, chars incl. NUL).
        var r = new OrgbReader(data, 4);
        int n = r.U16();
        var list = new string[n];
        for (int i = 0; i < n; i++) list[i] = r.Str();
        return list;
    }

    private void Close(string reason)
    {
        if (_closed) return;
        CloseReason ??= reason;
        _closed = true;
        try { _tcp.Close(); } catch { }
        foreach (var r in _replies.Values) r.TrySetResult((0, null));
        foreach (var a in _acks.Values) a.TrySetResult(uint.MaxValue);
    }

    public void Dispose()
    {
        Close("closed");
        if (_reader.IsAlive && Thread.CurrentThread != _reader) _reader.Join(1000);
        _tcp.Dispose();
    }
}

/// <summary>Little-endian reader for OpenRGB descriptions; throws <see cref="IOException"/> past the end.</summary>
internal ref struct OrgbReader(byte[] data, int pos)
{
    private int _pos = pos;

    private ReadOnlySpan<byte> Take(int n)
    {
        if (n < 0 || _pos + n > data.Length) throw new IOException("OpenRGB description truncated");
        var s = data.AsSpan(_pos, n);
        _pos += n;
        return s;
    }

    public ushort U16() => BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
    public uint U32() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
    public int I32() => BinaryPrimitives.ReadInt32LittleEndian(Take(4));
    public void Skip(int n) => Take(n);

    /// <summary>uint16 length (including the NUL), then the characters.</summary>
    public string Str() => Encoding.UTF8.GetString(Take(U16())).TrimEnd('\0');

    /// <summary>uint32 length variant (device configuration, protocol 6).</summary>
    public string Str32() => Encoding.UTF8.GetString(Take((int)U32())).TrimEnd('\0');
}

public enum OrgbDeviceType
{
    Motherboard, Dram, Gpu, Cooler, LedStrip, Keyboard, Mouse, Mousemat, Headset, HeadsetStand, Gamepad, Light, Speaker,
    Virtual, Storage, Case, Microphone, Accessory, Keypad, Laptop, Monitor, Unknown,
}

/// <summary>One mode as OpenRGB describes it (RGBController.cpp GetModeDescriptionData).</summary>
public sealed class OrgbMode
{
    public const uint FlagHasSpeed = 1 << 0, FlagHasBrightness = 1 << 4, FlagPerLed = 1 << 5, FlagModeSpecific = 1 << 6, FlagRandom = 1 << 7;
    public const uint ColorsNone = 0, ColorsPerLed = 1, ColorsModeSpecific = 2, ColorsRandom = 3;

    public string Name = "";
    public int Value;
    public uint Flags, SpeedMin, SpeedMax, BrightnessMin, BrightnessMax, ColorsMin, ColorsMax, Speed, Brightness, Direction, ColorMode;
    public uint[] Colors = [];

    internal static OrgbMode Parse(ref OrgbReader r, uint protocol)
    {
        var m = new OrgbMode { Name = r.Str() };
        if (protocol < 6) m.Value = r.I32();
        m.Flags = r.U32();
        m.SpeedMin = r.U32();
        m.SpeedMax = r.U32();
        if (protocol >= 3) { m.BrightnessMin = r.U32(); m.BrightnessMax = r.U32(); }
        m.ColorsMin = r.U32();
        m.ColorsMax = r.U32();
        m.Speed = r.U32();
        if (protocol >= 3) m.Brightness = r.U32();
        m.Direction = r.U32();
        m.ColorMode = r.U32();
        m.Colors = new uint[r.U16()];
        for (int i = 0; i < m.Colors.Length; i++) m.Colors[i] = r.U32();
        return m;
    }

    /// <summary>The same layout back, for UPDATEMODE (the server checks name, ranges and colour mode against its copy).</summary>
    internal byte[] Serialize(uint protocol)
    {
        var name = Encoding.UTF8.GetBytes(Name + "\0");
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms); // little-endian
        w.Write((ushort)name.Length);
        w.Write(name);
        if (protocol < 6) w.Write(Value);
        w.Write(Flags);
        w.Write(SpeedMin);
        w.Write(SpeedMax);
        if (protocol >= 3) { w.Write(BrightnessMin); w.Write(BrightnessMax); }
        w.Write(ColorsMin);
        w.Write(ColorsMax);
        w.Write(Speed);
        if (protocol >= 3) w.Write(Brightness);
        w.Write(Direction);
        w.Write(ColorMode);
        w.Write((ushort)Colors.Length);
        foreach (var c in Colors) w.Write(c);
        w.Flush();
        return ms.ToArray();
    }

    public OrgbMode Clone() => (OrgbMode)MemberwiseClone();
}

public sealed class OrgbZone
{
    public string Name = "";
    public uint Type, LedsMin, LedsMax, LedsCount;
}

/// <summary>A controller as REQUEST_CONTROLLER_DATA describes it (RGBController.cpp GetDeviceDescriptionData).</summary>
public sealed class OrgbDevice
{
    public uint Id;
    public OrgbDeviceType Type;
    public string Name = "", Vendor = "", Description = "", Version = "", Serial = "", Location = "", DisplayName = "";
    public int ActiveMode;
    public List<OrgbMode> Modes = [];
    public List<OrgbZone> Zones = [];
    public List<string> Leds = [];
    public uint[] Colors = [];

    /// <summary>What OpenRGB's UI shows: the user's rename (protocol 6) if any, else the detected name.</summary>
    public string Label => string.IsNullOrWhiteSpace(DisplayName) ? Name : DisplayName;

    public static OrgbDevice Parse(byte[] data, int offset, uint protocol)
    {
        var r = new OrgbReader(data, offset);
        var d = new OrgbDevice { Type = (OrgbDeviceType)Math.Clamp(r.I32(), 0, (int)OrgbDeviceType.Unknown), Name = r.Str() };
        if (protocol >= 1) d.Vendor = r.Str();
        d.Description = r.Str();
        d.Version = r.Str();
        d.Serial = r.Str();
        d.Location = r.Str();
        int modes = r.U16();
        d.ActiveMode = r.I32();
        for (int i = 0; i < modes; i++) d.Modes.Add(OrgbMode.Parse(ref r, protocol));
        int zones = r.U16();
        for (int i = 0; i < zones; i++) d.Zones.Add(ParseZone(ref r, protocol));
        int leds = r.U16();
        for (int i = 0; i < leds; i++)
        {
            d.Leds.Add(r.Str());
            if (protocol < 6) r.U32(); // led value
        }
        d.Colors = new uint[r.U16()];
        for (int i = 0; i < d.Colors.Length; i++) d.Colors[i] = r.U32();
        if (protocol >= 5)
        {
            int names = r.U16(); // LED display names
            for (int i = 0; i < names; i++) r.Str();
            r.U32(); // controller flags
        }
        if (protocol >= 6)
        {
            d.DisplayName = r.Str();
            r.Str32(); // device-specific configuration (JSON)
        }
        return d;
    }

    private static OrgbZone ParseZone(ref OrgbReader r, uint protocol)
    {
        var z = new OrgbZone { Name = r.Str(), Type = r.U32(), LedsMin = r.U32(), LedsMax = r.U32(), LedsCount = r.U32() };
        r.Skip(r.U16()); // matrix map, prefixed by its byte size
        if (protocol >= 4)
        {
            int segments = r.U16();
            for (int i = 0; i < segments; i++)
            {
                r.Str(); // name
                r.U32(); r.U32(); r.U32(); // type, start, count
                if (protocol >= 6)
                {
                    r.Skip(r.U16()); // segment matrix map
                    r.U32(); // segment flags
                }
            }
        }
        if (protocol >= 5) r.U32(); // zone flags
        if (protocol >= 6)
        {
            r.I32(); // zone active mode
            int modes = r.U16();
            for (int i = 0; i < modes; i++) OrgbMode.Parse(ref r, protocol);
            string display = r.Str();
            if (!string.IsNullOrWhiteSpace(display)) z.Name = display;
        }
        return z;
    }
}
