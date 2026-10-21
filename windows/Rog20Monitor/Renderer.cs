using SkiaSharp;
using Vortice.Direct3D;
using Vortice.Direct3D12;
using Vortice.DXGI;

namespace Rog20Monitor;

/// <summary>
/// Draws a frame and hands back its pixels. Surfaces are cached per <c>key</c> and reused every frame;
/// the returned pixmap stays valid until the next <see cref="Render"/> call with the same key.
/// </summary>
public interface IFrameRenderer : IDisposable
{
    string Description { get; }
    SKPixmap Render(string key, int width, int height, Action<SKCanvas> draw);
}

/// <summary>Skia CPU raster.</summary>
public sealed class CpuRenderer : IFrameRenderer
{
    private readonly Dictionary<string, SKSurface> _surfaces = [];

    public string Description => "CPU raster";

    public SKPixmap Render(string key, int width, int height, Action<SKCanvas> draw)
    {
        SKSurface surface;
        lock (_surfaces)
        {
            if (!_surfaces.TryGetValue(key, out surface!))
                _surfaces[key] = surface = SKSurface.Create(new SKImageInfo(width, height));
        }
        var canvas = surface.Canvas;
        canvas.ResetMatrix();
        draw(canvas);
        canvas.Flush();
        return surface.PeekPixels();
    }

    public void Dispose()
    {
        foreach (var s in _surfaces.Values) s.Dispose();
        _surfaces.Clear();
    }
}

/// <summary>
/// Skia Direct3D 12 backend on the AMD Radeon integrated GPU (PCI vendor 0x1002). The NVIDIA card is
/// never touched: only an adapter with the AMD vendor id is accepted, and creation fails otherwise.
/// Frames are drawn on the GPU and read back into a CPU bitmap for JPEG encoding.
/// </summary>
public sealed class GpuRenderer : IFrameRenderer
{
    public const uint AmdVendorId = 0x1002;

    private readonly IDXGIFactory4 _factory;
    private readonly IDXGIAdapter1 _adapter;
    private readonly ID3D12Device _device;
    private readonly ID3D12CommandQueue _queue;
    private readonly GRContext _context;
    private readonly Dictionary<string, (SKSurface Surface, SKBitmap Pixels)> _targets = [];
    private readonly object _lock = new(); // GRContext is single-threaded

    public string Description { get; }
    public long AdapterLuid { get; }

    private GpuRenderer(IDXGIFactory4 factory, IDXGIAdapter1 adapter, ID3D12Device device, ID3D12CommandQueue queue,
        GRContext context, string description, long luid)
    {
        (_factory, _adapter, _device, _queue, _context) = (factory, adapter, device, queue, context);
        Description = description;
        AdapterLuid = luid;
    }

    /// <summary>Returns null (with a reason) if no usable AMD adapter or Skia D3D context is available.</summary>
    public static GpuRenderer? TryCreate(out string reason)
    {
        IDXGIFactory4? factory = null;
        IDXGIAdapter1? adapter = null;
        ID3D12Device? device = null;
        ID3D12CommandQueue? queue = null;
        try
        {
            factory = DXGI.CreateDXGIFactory1<IDXGIFactory4>();
            for (uint i = 0; factory.EnumAdapters1(i, out var a).Success; i++)
            {
                var d = a.Description1;
                if (d.VendorId == AmdVendorId && (d.Flags & AdapterFlags.Software) == 0) { adapter = a; break; }
                a.Dispose();
            }
            if (adapter == null) { reason = "no AMD (vendor 0x1002) DXGI adapter found"; factory.Dispose(); return null; }

            var desc = adapter.Description1;
            if (D3D12.D3D12CreateDevice(adapter, FeatureLevel.Level_11_0, out device).Failure || device == null)
                throw new InvalidOperationException("D3D12CreateDevice failed on the AMD adapter");
            queue = device.CreateCommandQueue(new CommandQueueDescription(CommandListType.Direct));

            var backend = new GRD3DBackendContext
            {
                Adapter = adapter.NativePointer,
                Device = device.NativePointer,
                Queue = queue.NativePointer,
            };
            var context = GRContext.CreateDirect3D(backend)
                ?? throw new InvalidOperationException("SkiaSharp could not create a Direct3D context");
            long luid = ((long)desc.Luid.HighPart << 32) | desc.Luid.LowPart;
            reason = "";
            return new GpuRenderer(factory, adapter, device, queue, context,
                $"GPU (Direct3D 12 on {desc.Description.Trim()}, vendor 0x{desc.VendorId:X4}, device 0x{desc.DeviceId:X4}, LUID 0x{luid:X})",
                luid);
        }
        catch (Exception e)
        {
            queue?.Dispose();
            device?.Dispose();
            adapter?.Dispose();
            factory?.Dispose();
            reason = e.Message;
            return null;
        }
    }

    public SKPixmap Render(string key, int width, int height, Action<SKCanvas> draw)
    {
        lock (_lock)
        {
            if (!_targets.TryGetValue(key, out var t))
            {
                var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
                var surface = SKSurface.Create(_context, false, info)
                    ?? throw new InvalidOperationException($"could not create a {width}x{height} GPU surface");
                _targets[key] = t = (surface, new SKBitmap(info));
            }
            var canvas = t.Surface.Canvas;
            canvas.ResetMatrix();
            draw(canvas);
            // ReadPixels flushes the context and waits for the GPU before copying back.
            if (!t.Surface.ReadPixels(t.Pixels.Info, t.Pixels.GetPixels(), t.Pixels.RowBytes, 0, 0))
                throw new InvalidOperationException("GPU readback failed");
            return t.Pixels.PeekPixels();
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            foreach (var (s, b) in _targets.Values) { s.Dispose(); b.Dispose(); }
            _targets.Clear();
            _context.Dispose();
        }
        _queue.Dispose();
        _device.Dispose();
        _adapter.Dispose();
        _factory.Dispose();
    }
}
