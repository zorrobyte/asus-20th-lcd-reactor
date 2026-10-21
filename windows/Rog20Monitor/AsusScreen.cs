using HidSharp;

namespace Rog20Monitor;

/// <summary>
/// One ROG Edition 20 display (Ryujin 360 AIO top/bottom, Astral RTX 5090 panel).
/// Frames are JPEGs split into 1024-byte HID output reports:
///   0     0x5C
///   1-2   big-endian payload length + 21
///   3     free-running counter (ignored by the screen)
///   4-5   big-endian chunk count
///   6-7   big-endian chunk index
///   8     0x01
///   9-23  zero
///   24..  up to 1000 bytes of JPEG
/// The screen shows the image once the last chunk arrives and falls back to its
/// standby video after ~5 s without frames.
/// </summary>
public sealed class AsusScreen : IDisposable
{
    public const int VendorId = 0x0B05;
    public const int PidAio = 0x1E2C;
    public const int PidAstral = 0x1E5A;

    private const int ReportSize = 1024;
    private const int HeaderSize = 24;
    private const int ChunkSize = ReportSize - HeaderSize;

    private readonly string _serial;
    private readonly object _writeLock = new(); // image chunks and commands must not interleave mid-frame
    private HidStream? _stream;
    private byte _counter;
    private int _seq = 1;

    public string Name { get; }

    /// <summary>USB serial number; the same serial identifies the screen to ADB.</summary>
    public string Serial => _serial;

    public AsusScreen(string name, string serial)
    {
        Name = name;
        _serial = serial;
    }

    /// <summary>ROG20_NO_HID=1 makes the app unable to see or open any screen (for benchmarks and tests).</summary>
    public static bool HidDisabled => Environment.GetEnvironmentVariable("ROG20_NO_HID") == "1";

    public static IEnumerable<HidDevice> Enumerate() =>
        HidDisabled ? [] : DeviceList.Local.GetHidDevices(VendorId)
            .Where(d => d.ProductID is PidAio or PidAstral);

    /// <summary>Sends one JPEG frame. Returns false if the screen is unavailable; reopens on the next call.</summary>
    public bool Send(ReadOnlySpan<byte> jpeg)
    {
        lock (_writeLock) return SendLocked(jpeg);
    }

    private bool SendLocked(ReadOnlySpan<byte> jpeg)
    {
        if (_stream == null && !TryOpen()) return false;

        int count = (jpeg.Length + ChunkSize - 1) / ChunkSize;
        var report = new byte[ReportSize + 1]; // [0] = HID report ID 0, not sent on the wire
        try
        {
            for (int i = 0; i < count; i++)
            {
                var part = jpeg.Slice(i * ChunkSize, Math.Min(ChunkSize, jpeg.Length - i * ChunkSize));
                Array.Clear(report);
                var p = report.AsSpan(1);
                p[0] = 0x5C;
                WriteBe16(p[1..], part.Length + 21);
                p[3] = _counter;
                WriteBe16(p[4..], count);
                WriteBe16(p[6..], i);
                p[8] = 0x01;
                part.CopyTo(p[HeaderSize..]);
                _stream!.Write(report);
            }
            _counter++;
            return true;
        }
        catch (Exception e) when (e is IOException or TimeoutException or ObjectDisposedException)
        {
            Console.Error.WriteLine($"[{Name}] write failed: {e.Message}");
            Close();
            return false;
        }
    }

    /// <summary>
    /// Sends a command such as ("brightness", "{\"value\":40}"). The frame is
    /// <c>5A | len(2) | escaped(payload) | escaped(checksum) | 5A</c>, zero-padded to one report, where
    /// len = payload + 5, checksum = (len bytes + payload bytes) &amp; 0xFF, and 5A/5B are escaped as
    /// 5B 01 / 5B 02. The payload is an HTTP-like "POST &lt;cmd&gt; 1" request. Replies are not awaited.
    /// </summary>
    public bool SendCommand(string cmd, string json = "{}")
    {
        lock (_writeLock) return WriteCommand(cmd, json, out _);
    }

    private bool WriteCommand(string cmd, string json, out int seq)
    {
        seq = 0;
        if (_stream == null && !TryOpen()) return false;
        seq = _seq++;
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        byte[] payload;
        int len;
        while (true)
        {
            payload = System.Text.Encoding.ASCII.GetBytes(
                $"POST {cmd} 1\r\nSeqNumber={seq}\r\nDate={now}\r\nContentType=json\r\nContentLength={json.Length}\r\n\r\n{json}");
            len = payload.Length + 5;
            // The length bytes are not escaped, so a length byte of 0x5A/0x5B ends or corrupts the frame on the
            // screen; HomeUI then crashes (getDataByFrame index out of bounds) and its kernel can panic on the
            // closed /dev/hidg0. Pad the JSON with a space until neither length byte is a marker.
            if (!IsMarker((byte)(len >> 8)) && !IsMarker((byte)len)) break;
            json += " ";
        }
        byte lenHi = (byte)(len >> 8), lenLo = (byte)len;
        int sum = lenHi + lenLo;
        foreach (var b in payload) sum += b;

        var frame = new List<byte> { 0x5A, lenHi, lenLo };
        foreach (var b in payload.Append((byte)sum))
        {
            if (b == 0x5A) frame.AddRange([0x5B, 0x01]);
            else if (b == 0x5B) frame.AddRange([0x5B, 0x02]);
            else frame.Add(b);
        }
        frame.Add(0x5A);
        if (frame.Count > ReportSize) throw new ArgumentException("command does not fit in one report");

        var report = new byte[ReportSize + 1]; // [0] = HID report ID 0
        frame.CopyTo(report, 1);
        try
        {
            _stream!.Write(report);
            return true;
        }
        catch (Exception e) when (e is IOException or TimeoutException or ObjectDisposedException)
        {
            Console.Error.WriteLine($"[{Name}] command {cmd} failed: {e.Message}");
            Close();
            return false;
        }
    }

    private static bool IsMarker(byte b) => b is 0x5A or 0x5B;

    private bool TryOpen()
    {
        if (HidDisabled) return false;
        var dev = Enumerate().FirstOrDefault(d => SafeSerial(d) == _serial);
        if (dev == null || !dev.TryOpen(out var stream)) return false;
        stream.WriteTimeout = 2000;
        _stream = stream;
        Console.WriteLine($"[{Name}] connected ({_serial})");
        return true;
    }

    public static string SafeSerial(HidDevice d)
    {
        try { return d.GetSerialNumber(); } catch { return ""; }
    }

    private static void WriteBe16(Span<byte> dst, int v)
    {
        dst[0] = (byte)(v >> 8);
        dst[1] = (byte)v;
    }

    private void Close()
    {
        _stream?.Dispose();
        _stream = null;
    }

    public void Dispose() => Close();
}
