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
    private HidStream? _stream;
    private byte _counter;

    public string Name { get; }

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
