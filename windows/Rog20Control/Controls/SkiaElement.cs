using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SkiaSharp;

namespace Rog20Control;

/// <summary>
/// A WPF element Skia draws into, at device resolution: Skia renders straight into a WriteableBitmap's back
/// buffer, which WPF then composes. Does what SkiaSharp.Views.WPF's SKElement does; that package's 4.x
/// builds target only .NET Framework (NU1701) and pull in OpenTK, which this app has no use for.
/// </summary>
public abstract class SkiaElement : FrameworkElement
{
    private WriteableBitmap? _bitmap;

    /// <summary>Draws a frame of <paramref name="width"/> x <paramref name="height"/> device pixels.</summary>
    protected abstract void Paint(SKCanvas canvas, int width, int height);

    protected override void OnRender(DrawingContext dc)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        int w = (int)Math.Round(ActualWidth * dpi.DpiScaleX), h = (int)Math.Round(ActualHeight * dpi.DpiScaleY);
        if (w <= 0 || h <= 0) return;
        if (_bitmap == null || _bitmap.PixelWidth != w || _bitmap.PixelHeight != h)
            _bitmap = new WriteableBitmap(w, h, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32, null);
        _bitmap.Lock();
        try
        {
            using var surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul),
                _bitmap.BackBuffer, _bitmap.BackBufferStride);
            surface.Canvas.Clear(SKColors.Transparent);
            Paint(surface.Canvas, w, h);
            surface.Canvas.Flush();
            _bitmap.AddDirtyRect(new Int32Rect(0, 0, w, h));
        }
        finally
        {
            _bitmap.Unlock();
        }
        dc.DrawImage(_bitmap, new Rect(0, 0, ActualWidth, ActualHeight));
    }
}
