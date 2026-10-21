using Stopwatch = System.Diagnostics.Stopwatch;
using Android.Content;
using Android.Content.PM;
using Android.Views;
using Rog20Monitor;
using SkiaSharp;
using SkiaSharp.Views.Android;

namespace Rog20Screen;

/// <summary>
/// Fullscreen renderer for one ROG Edition 20 screen. It draws the scene the PC asks for with the same
/// Rog20.Core code the Windows engine uses, at the panel's full 2240x1080 and display rate.
/// Intent extras: role = gpu | aio-top | aio-bottom; view = gl (default) | cpu (for comparison).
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

    /// <summary>Without an update for this long the PC is gone; show a dark idle screen instead of stale numbers.</summary>
    private const double StaleSeconds = 5;

    /// <summary>
    /// After this long without updates (or this long after launch without any) the app closes, handing the
    /// screen back to HomeUI and its JPEG stream or standby video. The PC relaunches it when it reconnects.
    /// </summary>
    private const double StepAsideSeconds = 8, FirstUpdateSeconds = 20;
    private bool _steppingAside;

    private readonly DataLink _link = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private string _role = "gpu", _viewKind = "";
    private View? _view;
    private ChoreographerPump? _pump;

    // frame stats, logged every 2 s under the "Rog20" tag
    private long _lastFrameTicks, _windowStartTicks;
    private int _frames, _over20ms;
    private double _maxIntervalMs, _drawMsSum;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        Window!.AddFlags(WindowManagerFlags.KeepScreenOn | WindowManagerFlags.Fullscreen | WindowManagerFlags.LayoutNoLimits);
        // The dial's rotation comes from the PC so both AIO halves line up across the seam.
        Panels.ReactorSpinSource = () => _link.Latest is { } u ? u.Spin + u.SpinRate * (float)_link.SecondsSinceUpdate : 0;
        // Time displays use the PC's clock; this screen's own clock is unreliable.
        SceneClock.Source = () => _link.Latest is { } u ? u.LocalTime.AddSeconds(_link.SecondsSinceUpdate) : DateTime.Now;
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
        _role = intent?.GetStringExtra("role") ?? "gpu";
        string kind = (intent?.GetStringExtra("view") ?? "gl").ToLowerInvariant() == "cpu" ? "cpu" : "gl";
        if (_view == null || _viewKind != kind) BuildView(kind);
        Android.Util.Log.Info(Tag, $"role={_role} view={_viewKind}");
        ResetStats();
    }

    private void BuildView(string kind)
    {
        _pump?.Stop(); _pump = null;
        if (_view is SKGLSurfaceView oldGl) oldGl.OnPause();
        if (kind == "cpu")
        {
            var cv = new SKCanvasView(this);
            cv.PaintSurface += (_, e) => Render(e.Surface.Canvas, e.Info.Width, e.Info.Height);
            _pump = new ChoreographerPump(cv);
            _view = cv;
        }
        else
        {
            var gv = new SKGLSurfaceView(this);
            gv.PaintSurface += (_, e) => Render(e.Surface.Canvas, e.BackendRenderTarget.Width, e.BackendRenderTarget.Height);
            gv.RenderMode = Android.Opengl.Rendermode.Continuously;
            _view = gv;
        }
        _viewKind = kind;
        SetContentView(_view);
        _pump?.Start();
        HideSystemUi();
    }

    private void Render(SKCanvas canvas, int w, int h)
    {
        long start = Stopwatch.GetTimestamp();
        canvas.Clear(SKColors.Black);
        canvas.Save();
        canvas.Scale(w / (float)Panels.W, h / (float)Panels.H);

        if (_link.Latest is { } u && _link.SecondsSinceUpdate < StaleSeconds)
        {
            bool aio = _role != "gpu";
            // Each AIO screen shows one half of the 2240x2160 AIO canvas; clipping skips drawing the other half.
            canvas.ClipRect(new SKRect(0, 0, Panels.W, Panels.H));
            if (_role == "aio-bottom") canvas.Translate(0, -Panels.H);
            Scenes.Draw(canvas, _link.State, aio, u.Scene, u.ShiftX, u.ShiftY);
        }
        else
        {
            // Dim and drifting, so even a long wait doesn't mark the OLED.
            var (dx, dy) = Scenes.PixelShift(_clock.Elapsed.TotalSeconds * 4);
            Gfx.Label(canvas, _link.Connected ? "ROG EDITION 20  ·  NO DATA" : "ROG EDITION 20  ·  WAITING FOR PC",
                Panels.W / 2f + dx * 20, Panels.H / 2f + dy * 10, 48, Gfx.GoldDim, SKTextAlign.Center, bold: true);
        }
        canvas.Restore();
        canvas.Flush();
        TrackFrame(start, w, h);

        bool gone = _link.Latest == null ? _clock.Elapsed.TotalSeconds > FirstUpdateSeconds : _link.SecondsSinceUpdate > StepAsideSeconds;
        if (gone && !_steppingAside)
        {
            _steppingAside = true;
            Android.Util.Log.Info(Tag, "no data from the PC; closing so HomeUI shows");
            RunOnUiThread(Finish);
        }
    }

    private void TrackFrame(long start, int w, int h)
    {
        long now = Stopwatch.GetTimestamp();
        if (_lastFrameTicks != 0)
        {
            double interval = (now - _lastFrameTicks) * 1000.0 / Stopwatch.Frequency;
            _maxIntervalMs = Math.Max(_maxIntervalMs, interval);
            if (interval > 20) _over20ms++;
        }
        _lastFrameTicks = now;
        _frames++;
        _drawMsSum += (now - start) * 1000.0 / Stopwatch.Frequency;
        double winSec = (now - _windowStartTicks) / (double)Stopwatch.Frequency;
        if (winSec < 2.0) return;
        Android.Util.Log.Info(Tag, $"FRAMESTATS role={_role} view={_viewKind} scene={_link.Latest?.Scene ?? "-"} {w}x{h} " +
                                   $"fps={_frames / winSec:0.0} draw={_drawMsSum / _frames:0.00}ms maxGap={_maxIntervalMs:0.0}ms " +
                                   $">20ms={_over20ms} age={_link.SecondsSinceUpdate:0.00}s");
        ResetStats(now);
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
        _pump?.Start();
        HideSystemUi();
    }

    protected override void OnPause()
    {
        if (_view is SKGLSurfaceView gv) gv.OnPause();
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
