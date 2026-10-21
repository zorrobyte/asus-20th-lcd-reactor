using Android.Content;
using Android.Opengl;
using SkiaSharp;
using Javax.Microedition.Khronos.Opengles;
using EGLConfig = Javax.Microedition.Khronos.Egl.EGLConfig;

namespace Rog20Screen;

/// <summary>
/// GLSurfaceView with a Skia renderer; SkiaSharp's SKGLSurfaceView (4.153) with one fix. When the activity is
/// paused and resumed (as happens when it's relaunched while running), GLSurfaceView can replace its EGL context.
/// SKGLSurfaceView keeps its GRContext across that, so Skia goes on using shader, texture and buffer ids of the
/// dead context: only plain fills still draw and the screen goes (almost) black, with no GL error. This view
/// drops the GRContext whenever a new EGL context is made, and asks to keep the EGL context across pauses.
/// Surface changes and GL errors are logged under the Rog20 tag.
/// </summary>
public sealed class GlView : GLSurfaceView
{
    public event Action<SKCanvas, int, int>? Paint;

    public GlView(Context context) : base(context)
    {
        SetEGLContextClientVersion(2);
        SetEGLConfigChooser(8, 8, 8, 8, 0, 8);
        PreserveEGLContextOnPause = true;
        SetRenderer(new Renderer(this));
        RenderMode = Rendermode.Continuously;
    }

    private sealed class Renderer(GlView view) : Java.Lang.Object, IRenderer
    {
        private GRContext? _context;
        private GRBackendRenderTarget? _target;
        private SKSurface? _surface;
        private SKSizeI _size, _newSize;
        private int _glErrors;

        public void OnSurfaceCreated(IGL10? gl, EGLConfig? config)
        {
            // Called for every new EGL context; nothing made for an earlier one is valid any more. Its GL objects
            // died with it, so Skia must not try to free them (AbandonContext).
            if (_context != null) Log("new EGL context; dropping the old Skia context");
            _surface?.Dispose(); _surface = null;
            _target?.Dispose(); _target = null;
            _context?.AbandonContext(false); _context?.Dispose(); _context = null;
        }

        public void OnSurfaceChanged(IGL10? gl, int width, int height)
        {
            Log($"surface {width}x{height}");
            GLES20.GlViewport(0, 0, width, height);
            _newSize = new SKSizeI(width, height);
        }

        public void OnDrawFrame(IGL10? gl)
        {
            GLES20.GlClear(GLES20.GlColorBufferBit | GLES20.GlDepthBufferBit | GLES20.GlStencilBufferBit);
            _context ??= GRContext.CreateGl(GRGlInterface.Create());

            if (_target == null || _size != _newSize || !_target.IsValid)
            {
                _size = _newSize;
                var buffer = new int[3];
                GLES20.GlGetIntegerv(GLES20.GlFramebufferBinding, buffer, 0);
                GLES20.GlGetIntegerv(GLES20.GlStencilBits, buffer, 1);
                GLES20.GlGetIntegerv(GLES20.GlSamples, buffer, 2);
                int samples = Math.Min(buffer[2], _context.GetMaxSurfaceSampleCount(SKColorType.Rgba8888));
                _surface?.Dispose(); _surface = null;
                _target?.Dispose();
                _target = new GRBackendRenderTarget(_size.Width, _size.Height, samples, buffer[1],
                    new GRGlFramebufferInfo((uint)buffer[0], SKColorType.Rgba8888.ToGlSizedFormat()));
            }

            _surface ??= SKSurface.Create(_context, _target, GRSurfaceOrigin.BottomLeft, SKColorType.Rgba8888);
            var canvas = _surface.Canvas;
            canvas.Save();
            view.Paint?.Invoke(canvas, _size.Width, _size.Height);
            canvas.Restore();
            _context.Flush();

            int err = GLES20.GlGetError();
            if (err != GLES20.GlNoError && _glErrors++ < 20) Log($"GL error 0x{err:X}");
        }

        private static void Log(string msg) => Android.Util.Log.Info(MainActivity.Tag, "GL " + msg);
    }
}
