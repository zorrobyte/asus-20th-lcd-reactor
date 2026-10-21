using Stopwatch = System.Diagnostics.Stopwatch;
using Android.Content;
using Android.Content.PM;
using Android.Views;
using SkiaSharp;
using SkiaSharp.Views.Android;

namespace Rog20Screen;

/// <summary>
/// Fullscreen landscape dashboard host.
/// Intent extras: role = gpu|aio-top|aio-bottom, view = gl|texture|cpu (default gl), blur = true|false (default true).
/// </summary>
[Activity(Name = "com.zorrobyte.rog20screen.MainActivity", Label = "@string/app_name", MainLauncher = true, Exported = true,
    ScreenOrientation = ScreenOrientation.Landscape,
    LaunchMode = LaunchMode.SingleTask,
    Theme = "@android:style/Theme.Black.NoTitleBar.Fullscreen",
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout |
                           ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.Navigation | ConfigChanges.Density)]
public class MainActivity : Activity
{
    public const string Tag = "Rog20";

    private readonly Scene _scene = new();
    private readonly DataLink _link = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private View? _view;
    private ChoreographerPump? _pump;

    // frame stats
    private long _lastFrameTicks, _windowStartTicks;
    private int _frames;
    private double _maxIntervalMs, _drawMsSum;
    private int _over20ms;
    private string _stats = "";

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        Window!.AddFlags(WindowManagerFlags.KeepScreenOn | WindowManagerFlags.Fullscreen | WindowManagerFlags.LayoutNoLimits);
        Android.Util.Log.Info(Tag, $"Typeface: {_scene.TypefaceName}");
        _link.Start();
        ApplyIntent(Intent);
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        if (intent != null) { Intent = intent; ApplyIntent(intent); }
    }

    private void ApplyIntent(Intent? intent)
    {
        _scene.Role = intent?.GetStringExtra("role") ?? "gpu";
        string kind = (intent?.GetStringExtra("view") ?? "gl").ToLowerInvariant();
        string? blur = intent?.GetStringExtra("blur");
        _scene.Blur = blur == null || !(blur == "0" || blur.Equals("false", StringComparison.OrdinalIgnoreCase) || blur == "off");
        if (_view == null || _scene.ViewKind != kind) BuildView(kind);
        Android.Util.Log.Info(Tag, $"role={_scene.Role} view={_scene.ViewKind} blur={_scene.Blur}");
        ResetStats();
    }

    private void BuildView(string kind)
    {
        _pump?.Stop(); _pump = null;
        if (_view is SKGLSurfaceView oldGl) oldGl.OnPause();
        if (_view is SKGLTextureView oldTv) oldTv.OnPause();

        switch (kind)
        {
            case "cpu":
                var cv = new SKCanvasView(this);
                cv.PaintSurface += (_, e) => Render(e.Surface.Canvas, e.Info.Width, e.Info.Height);
                _pump = new ChoreographerPump(cv);
                _view = cv;
                break;
            case "texture":
                var tv = new SKGLTextureView(this);
                tv.PaintSurface += (_, e) => Render(e.Surface.Canvas, e.BackendRenderTarget.Width, e.BackendRenderTarget.Height);
                tv.RenderMode = Android.Opengl.Rendermode.Continuously;
                _view = tv;
                break;
            default:
                kind = "gl";
                var gv = new SKGLSurfaceView(this);
                gv.PaintSurface += (_, e) => Render(e.Surface.Canvas, e.BackendRenderTarget.Width, e.BackendRenderTarget.Height);
                gv.RenderMode = Android.Opengl.Rendermode.Continuously;
                _view = gv;
                break;
        }
        _scene.ViewKind = kind;
        SetContentView(_view);
        _pump?.Start();
        HideSystemUi();
    }

    private void Render(SKCanvas canvas, int w, int h)
    {
        long now = Stopwatch.GetTimestamp();
        double t = _clock.Elapsed.TotalSeconds;
        _scene.Draw(canvas, w, h, t, _link.Latest, _link.Connected, _stats);
        canvas.Flush();
        double drawMs = Stopwatch.GetElapsedTime(now).TotalMilliseconds;

        if (_lastFrameTicks != 0)
        {
            double interval = (now - _lastFrameTicks) * 1000.0 / Stopwatch.Frequency;
            if (interval > _maxIntervalMs) _maxIntervalMs = interval;
            if (interval > 20) _over20ms++;
        }
        _lastFrameTicks = now;
        _frames++;
        _drawMsSum += drawMs;
        double winSec = (now - _windowStartTicks) / (double)Stopwatch.Frequency;
        if (winSec >= 2.0)
        {
            double fps = _frames / winSec;
            _stats = $"fps={fps:0.0}  draw={_drawMsSum / _frames:0.00}ms  maxGap={_maxIntervalMs:0.0}ms  >20ms={_over20ms}";
            Android.Util.Log.Info(Tag, $"FRAMESTATS view={_scene.ViewKind} blur={_scene.Blur} {w}x{h} {_stats} gc0={GC.CollectionCount(0)}");
            ResetStats(now);
        }
    }

    private void ResetStats(long now = 0)
    {
        _windowStartTicks = now == 0 ? Stopwatch.GetTimestamp() : now;
        _frames = 0; _drawMsSum = 0; _maxIntervalMs = 0; _over20ms = 0;
    }

    private void HideSystemUi()
    {
        var w = Window!;
        if (OperatingSystem.IsAndroidVersionAtLeast(30))
        {
#pragma warning disable CA1422
            w.SetDecorFitsSystemWindows(false);
#pragma warning restore CA1422
            var ic = w.InsetsController;
            if (ic != null)
            {
                ic.Hide(WindowInsets.Type.SystemBars());
                ic.SystemBarsBehavior = (int)WindowInsetsControllerBehavior.ShowTransientBarsBySwipe;
            }
        }
        if (OperatingSystem.IsAndroidVersionAtLeast(28))
            w.Attributes!.LayoutInDisplayCutoutMode = LayoutInDisplayCutoutMode.ShortEdges;
#pragma warning disable CA1422
        w.DecorView.SystemUiFlags = SystemUiFlags.ImmersiveSticky | SystemUiFlags.Fullscreen |
            SystemUiFlags.HideNavigation | SystemUiFlags.LayoutFullscreen | SystemUiFlags.LayoutHideNavigation | SystemUiFlags.LayoutStable;
#pragma warning restore CA1422
    }

    public override void OnWindowFocusChanged(bool hasFocus)
    {
        base.OnWindowFocusChanged(hasFocus);
        if (hasFocus) HideSystemUi();
    }

    protected override void OnResume()
    {
        base.OnResume();
        if (_view is SKGLSurfaceView gv) gv.OnResume();
        if (_view is SKGLTextureView tv) tv.OnResume();
        _pump?.Start();
        HideSystemUi();
    }

    protected override void OnPause()
    {
        if (_view is SKGLSurfaceView gv) gv.OnPause();
        if (_view is SKGLTextureView tv) tv.OnPause();
        _pump?.Stop();
        base.OnPause();
    }

    protected override void OnDestroy()
    {
        _link.Dispose();
        base.OnDestroy();
    }
}

/// <summary>Invalidates a view every vsync (for the CPU SKCanvasView path).</summary>
internal sealed class ChoreographerPump : Java.Lang.Object, Choreographer.IFrameCallback
{
    private readonly View _view;
    private bool _running;
    public ChoreographerPump(View view) => _view = view;
    public void Start() { if (_running) return; _running = true; Choreographer.Instance!.PostFrameCallback(this); }
    public void Stop() { _running = false; Choreographer.Instance!.RemoveFrameCallback(this); }
    public void DoFrame(long frameTimeNanos)
    {
        if (!_running) return;
        _view.Invalidate();
        Choreographer.Instance!.PostFrameCallback(this);
    }
}
