using System.Runtime.InteropServices;
using SkiaSharp;

namespace Rog20Monitor;

/// <summary>
/// JPEG encoding (quality 88, 4:2:0). Uses libjpeg-turbo's TurboJPEG API (SIMD; ~5x faster than
/// SkiaSharp's built-in encoder on these frames) and falls back to Skia if turbojpeg.dll can't be loaded.
/// The Radeon iGPU has no Media Foundation MJPEG encoder, so there is no hardware path to use here.
/// </summary>
public static partial class Jpeg
{
    public const int Quality = 88;

    public static bool UseTurbo { get; private set; }
    public static string Description => UseTurbo ? "libjpeg-turbo (TurboJPEG)" : "SkiaSharp";

    /// <summary>Selects the encoder; returns a reason if libjpeg-turbo was requested but is unavailable.</summary>
    public static string? Init(bool turbo)
    {
        UseTurbo = false;
        if (!turbo) return null;
        try
        {
            var h = tjInitCompress();
            if (h == IntPtr.Zero) return "tjInitCompress failed";
            tjDestroy(h);
            UseTurbo = true;
            return null;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return e.Message;
        }
    }

    public static byte[] Encode(SKPixmap pixels)
    {
        if (!UseTurbo)
        {
            using var data = pixels.Encode(SKEncodedImageFormat.Jpeg, Quality);
            return data.ToArray();
        }
        int format = pixels.ColorType switch
        {
            SKColorType.Bgra8888 => TjpfBgrx,
            SKColorType.Rgba8888 => TjpfRgbx,
            _ => throw new NotSupportedException($"pixel format {pixels.ColorType}"),
        };
        var enc = Encoder.Value!;
        enc.EnsureCapacity(pixels.Width, pixels.Height);
        uint size = enc.Capacity;
        IntPtr buf = enc.Buffer;
        if (tjCompress2(enc.Handle, pixels.GetPixels(), pixels.Width, pixels.RowBytes, pixels.Height, format,
                ref buf, ref size, TjSamp420, Quality, TjFlagNoRealloc | TjFlagAccurateDct) != 0)
            throw new InvalidOperationException("tjCompress2: " + Marshal.PtrToStringAnsi(tjGetErrorStr2(enc.Handle)));
        var result = new byte[(int)size];
        Marshal.Copy(buf, result, 0, result.Length);
        return result;
    }

    // TurboJPEG sizes are C "unsigned long", which is 32-bit on Windows.
    /// <summary>One compressor and output buffer per thread (TurboJPEG handles are not thread-safe).</summary>
    private sealed class TurboEncoder
    {
        public readonly IntPtr Handle = tjInitCompress();
        public IntPtr Buffer;
        public uint Capacity;

        public void EnsureCapacity(int w, int h)
        {
            uint need = tjBufSize(w, h, TjSamp420);
            if (need <= Capacity) return;
            if (Buffer != IntPtr.Zero) tjFree(Buffer);
            Buffer = tjAlloc((int)need);
            Capacity = need;
        }
    }

    private static readonly ThreadLocal<TurboEncoder> Encoder = new(() => new TurboEncoder());

    private const int TjSamp420 = 2, TjpfRgbx = 2, TjpfBgrx = 3;
    private const int TjFlagNoRealloc = 1024, TjFlagAccurateDct = 4096;

    [LibraryImport("turbojpeg.dll")] private static partial IntPtr tjInitCompress();
    [LibraryImport("turbojpeg.dll")] private static partial int tjDestroy(IntPtr handle);
    [LibraryImport("turbojpeg.dll")] private static partial IntPtr tjAlloc(int bytes);
    [LibraryImport("turbojpeg.dll")] private static partial void tjFree(IntPtr buffer);
    [LibraryImport("turbojpeg.dll")] private static partial uint tjBufSize(int width, int height, int subsamp);
    [LibraryImport("turbojpeg.dll")] private static partial IntPtr tjGetErrorStr2(IntPtr handle);

    [LibraryImport("turbojpeg.dll")]
    private static partial int tjCompress2(IntPtr handle, IntPtr src, int width, int pitch, int height, int pixelFormat,
        ref IntPtr jpegBuf, ref uint jpegSize, int subsamp, int quality, int flags);
}
