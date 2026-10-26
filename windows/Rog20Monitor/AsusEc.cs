using System.Runtime.InteropServices;

namespace Rog20Monitor;

/// <summary>
/// The Crosshair X870E Edition 20's embedded controller, for the one fan the Nuvoton chip doesn't drive: EF_FAN
/// ("Extra Flow Fan", where the ROG Memory Q-Fan plugs in). The EC runs that fan from a 4-point temperature curve
/// on its own sensor; ASUS's Fan Xpert sets it as ACPI item 0x04060021, which PEbiosinterface32.dll turns into plain
/// EC register writes (reverse engineered 2026-10-26). We write a flat curve, so the fan runs at our duty.
///
/// EC protocol (ports 0x62 data / 0x66 command-status): wait for (status &amp; 6) == 0 before every byte; write =
/// command 0x91, register, value; read = command 0x90, register, then wait for output-buffer-full and read 0x62.
/// Register 0xFF selects the bank (ASUS selects bank 0 before every access). Bank 0: 0x43 = fan index (0x11 for
/// EF_FAN), then per point i: 0x4A = i, 0x4B = °C, 0x4C = duty 0-255; 0x5A bit 0 applies. RPM is 0xBE (high)/0xBF.
/// These are EC RAM registers, not flash: the BIOS loads its own curve at boot.
///
/// Port access is through PawnIO's signed LpcACPIEC module (shipped inside LibreHardwareMonitorLib), which only
/// allows ports 0x62/0x66, serialized with the "Global\Access_EC" mutex that LHM-style tools use. Windows' own EC
/// driver uses the same ports under the ACPI global lock, which we can't take, so every transaction is short and
/// every curve write is read back.
/// </summary>
public sealed class AsusEc : IDisposable
{
    public const byte EfFan = 0x11;

    /// <summary>What this board's BIOS 0209 loads for EF_FAN (read back before we ever wrote it).</summary>
    public static readonly (byte T, byte Duty)[] BiosCurve = [(40, 127), (50, 191), (60, 255), (100, 255)];

    /// <summary>The temperatures of the flat curves we write, so one found on the EC can be recognised as ours.</summary>
    private static readonly byte[] FlatTemps = [20, 50, 80, 100];

    private const string Lib = @"C:\Program Files\PawnIO\PawnIOLib.dll";
    [DllImport(Lib)] private static extern int pawnio_open(out nint h);
    [DllImport(Lib)] private static extern int pawnio_load(nint h, byte[] blob, nuint size);
    [DllImport(Lib)] private static extern int pawnio_execute(nint h, [MarshalAs(UnmanagedType.LPStr)] string name, ulong[] inp, nuint inSize, ulong[] outp, nuint outSize, out nuint ret);
    [DllImport(Lib)] private static extern int pawnio_close(nint h);

    private readonly nint _h;
    private readonly Mutex _mutex = new(false, @"Global\Access_EC");

    public AsusEc()
    {
        var asm = typeof(LibreHardwareMonitor.Hardware.Computer).Assembly;
        using var s = asm.GetManifestResourceStream("LibreHardwareMonitor.Resources.PawnIo.LpcACPIEC.bin")
            ?? throw new InvalidOperationException("PawnIO EC module not found in LibreHardwareMonitorLib");
        var blob = new byte[s.Length];
        s.ReadExactly(blob);
        Check(pawnio_open(out _h), "open");
        try { Check(pawnio_load(_h, blob, (nuint)blob.Length), "load"); }
        catch { pawnio_close(_h); throw; }
    }

    public int Rpm() => Locked(() => Read(0xBE) << 8 | Read(0xBF));

    public (byte T, byte Duty)[] ReadCurve(byte fan) => Locked(() =>
    {
        Write(0x43, fan);
        var r = new (byte, byte)[4];
        for (int i = 0; i < 4; i++) { Write(0x4A, (byte)i); r[i] = (Read(0x4B), Read(0x4C)); }
        return r;
    });

    /// <summary>Writes all 4 points (the EC isn't told how many are in use, so fewer would leave stale ones) and reads them back.</summary>
    public bool WriteCurve(byte fan, (byte T, byte Duty)[] pts)
    {
        if (pts.Length != 4) throw new ArgumentException("the EC curve has 4 points");
        Locked(() =>
        {
            Write(0x43, fan);
            for (int i = 0; i < 4; i++) { Write(0x4A, (byte)i); Write(0x4B, pts[i].T); Write(0x4C, pts[i].Duty); }
            Write(0x5A, (byte)(Read(0x5A) | 1));
            return 0;
        });
        return ReadCurve(fan).SequenceEqual(pts);
    }

    public static (byte T, byte Duty)[] Flat(byte duty) => FlatTemps.Select(t => (t, duty)).ToArray();

    /// <summary>A flat curve of ours (left on the EC by a crash, say) rather than the BIOS's or Fan Xpert's.</summary>
    public static bool IsFlat((byte T, byte Duty)[] c) => c.Select(p => p.T).SequenceEqual(FlatTemps) && c.All(p => p.Duty == c[0].Duty);

    // ---------------------------------------------------------------- port I/O

    private static void Check(int hr, string what)
    {
        if (hr < 0) throw new IOException($"PawnIO {what} failed (0x{hr:X8})");
    }

    private byte In(ushort port)
    {
        var o = new ulong[1];
        Check(pawnio_execute(_h, "ioctl_pio_read", [port], 1, o, 1, out _), "EC read");
        return (byte)o[0];
    }

    private void Out(ushort port, byte v) => Check(pawnio_execute(_h, "ioctl_pio_write", [port, v], 2, [], 0, out _), "EC write");

    private void WaitIn()
    {
        long until = Environment.TickCount64 + 500;
        while ((In(0x66) & 6) != 0)
            if (Environment.TickCount64 > until) throw new TimeoutException("EC busy");
    }

    private void WaitOut()
    {
        long until = Environment.TickCount64 + 500;
        while ((In(0x66) & 1) == 0)
            if (Environment.TickCount64 > until) throw new TimeoutException("EC didn't answer");
    }

    private void RawWrite(byte reg, byte v) { WaitIn(); Out(0x66, 0x91); WaitIn(); Out(0x62, reg); WaitIn(); Out(0x62, v); WaitIn(); }
    private byte RawRead(byte reg) { WaitIn(); Out(0x66, 0x90); WaitIn(); Out(0x62, reg); WaitIn(); WaitOut(); return In(0x62); }

    // Bank 0 holds everything we use; select it before each access, as ASUS does.
    private void Write(byte reg, byte v) { RawWrite(0xFF, 0); RawWrite(reg, v); }
    private byte Read(byte reg) { RawWrite(0xFF, 0); return RawRead(reg); }

    private T Locked<T>(Func<T> f)
    {
        bool got;
        try { got = _mutex.WaitOne(2000); }
        catch (AbandonedMutexException) { got = true; }
        if (!got) throw new TimeoutException("EC mutex busy");
        try { return f(); }
        finally { _mutex.ReleaseMutex(); }
    }

    public void Dispose()
    {
        pawnio_close(_h);
        _mutex.Dispose();
    }
}
