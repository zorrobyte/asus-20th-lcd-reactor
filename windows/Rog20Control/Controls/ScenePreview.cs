using System.Windows;
using System.Windows.Media;
using Rog20Monitor;
using SkiaSharp;

namespace Rog20Control;

/// <summary>
/// A screen drawn in-process with Rog20.Core, from the same state and scene the engine streams, so it matches
/// the hardware. The 5090 panel is one 2240x1080 canvas; the AIO pair is one 2240x2160 canvas shown as two
/// screens stacked with a small gap. Keeps its aspect ratio and redraws at <see cref="Fps"/> while visible.
/// </summary>
public sealed class ScenePreview : SkiaElement
{
    public static readonly DependencyProperty TargetProperty = DependencyProperty.Register(nameof(Target), typeof(string),
        typeof(ScenePreview), new FrameworkPropertyMetadata("gpu", FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty SceneProperty = DependencyProperty.Register(nameof(Scene), typeof(string),
        typeof(ScenePreview), new PropertyMetadata(null));

    public static readonly DependencyProperty GalleryProperty = DependencyProperty.Register(nameof(Gallery), typeof(bool),
        typeof(ScenePreview), new PropertyMetadata(false));

    public static readonly DependencyProperty FpsProperty = DependencyProperty.Register(nameof(Fps), typeof(double),
        typeof(ScenePreview), new PropertyMetadata(24.0));

    public static readonly DependencyProperty CornerProperty = DependencyProperty.Register(nameof(Corner), typeof(double),
        typeof(ScenePreview), new PropertyMetadata(6.0));

    /// <summary>"gpu" (the 5090 panel) or "aio" (the AIO pair).</summary>
    public string Target { get => (string)GetValue(TargetProperty); set => SetValue(TargetProperty, value); }

    /// <summary>A fixed scene id; null shows whatever the engine shows on <see cref="Target"/> right now.</summary>
    public string? Scene { get => (string?)GetValue(SceneProperty); set => SetValue(SceneProperty, value); }

    /// <summary>Draw from the gallery state, which always has a game (real or demo) for the game scene.</summary>
    public bool Gallery { get => (bool)GetValue(GalleryProperty); set => SetValue(GalleryProperty, value); }

    public double Fps { get => (double)GetValue(FpsProperty); set => SetValue(FpsProperty, value); }

    /// <summary>Corner radius of each screen, in device-independent pixels.</summary>
    public double Corner { get => (double)GetValue(CornerProperty); set => SetValue(CornerProperty, value); }

    /// <summary>The gap between the two AIO screens, in layout pixels (about what the pump housing shows).</summary>
    private const float Seam = 60;

    private bool Aio => Target == "aio";
    private float LayoutH => Aio ? Panels.H * 2 + Seam : Panels.H;
    private double _lastDraw;

    public ScenePreview()
    {
        Loaded += (_, _) => Pump.Add(this);
        Unloaded += (_, _) => Pump.Remove(this);
        SnapsToDevicePixels = true;
    }

    protected override Size MeasureOverride(Size available)
    {
        double aspect = LayoutH / Panels.W;
        double w = double.IsInfinity(available.Width) ? 320 : available.Width;
        double h = w * aspect;
        if (!double.IsInfinity(available.Height) && h > available.Height) (w, h) = (available.Height / aspect, available.Height);
        return new Size(w, h);
    }

    protected override void Paint(SKCanvas c, int width, int height)
    {
        if (App.Model is not { } model) return;
        var live = model.Live;
        var st = Gallery ? live.Gallery : live.State;
        string scene = Scene ?? live.SceneFor(Target);
        var (dx, dy) = Scene == null ? live.Shift(Target) : (0f, 0f);

        float s = Math.Min(width / (float)Panels.W, height / LayoutH);
        float ox = (width - Panels.W * s) / 2, oy = (height - LayoutH * s) / 2;
        float radius = (float)(Corner * width / Math.Max(ActualWidth, 1)) / s;
        var screen = new SKRoundRect(new SKRect(0, 0, Panels.W, Panels.H), radius);

        // A faint outline, so a dark scene (or "black") still reads as a screen.
        using var outline = new SKPaint { Color = new SKColor(0x2A, 0x28, 0x33), IsStroke = true, StrokeWidth = 1.2f / s, IsAntialias = true };
        if (!Aio)
        {
            c.Save();
            c.Translate(ox, oy);
            c.Scale(s);
            c.Save();
            c.ClipRoundRect(screen, antialias: true);
            Scenes.Draw(c, st, false, scene, dx, dy);
            c.Restore();
            c.DrawRoundRect(screen, outline);
            c.Restore();
            return;
        }
        // Record the tall canvas once, then play it into both screens.
        using var recorder = new SKPictureRecorder();
        Scenes.Draw(recorder.BeginRecording(new SKRect(0, 0, Panels.W, Panels.H * 2)), st, true, scene, dx, dy);
        using var picture = recorder.EndRecording();
        for (int half = 0; half < 2; half++)
        {
            c.Save();
            c.Translate(ox, oy + half * (Panels.H + Seam) * s);
            c.Scale(s);
            c.Save();
            c.ClipRoundRect(screen, antialias: true);
            c.Translate(0, -half * Panels.H);
            c.DrawPicture(picture);
            c.Restore();
            c.DrawRoundRect(screen, outline);
            c.Restore();
        }
    }

    /// <summary>Redraws visible previews, each at its own rate, off the WPF render loop.</summary>
    private static class Pump
    {
        private static readonly List<ScenePreview> Previews = [];
        private static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();

        public static void Add(ScenePreview p)
        {
            if (Previews.Contains(p)) return;
            Previews.Add(p);
            if (Previews.Count == 1) CompositionTarget.Rendering += OnRendering;
        }

        public static void Remove(ScenePreview p)
        {
            Previews.Remove(p);
            if (Previews.Count == 0) CompositionTarget.Rendering -= OnRendering;
        }

        private static void OnRendering(object? sender, EventArgs e)
        {
            double now = Clock.Elapsed.TotalSeconds;
            foreach (var p in Previews)
            {
                if (!p.IsVisible || now - p._lastDraw < 1 / Math.Max(p.Fps, 1) - 0.004) continue;
                p._lastDraw = now;
                p.InvalidateVisual();
            }
        }
    }
}
