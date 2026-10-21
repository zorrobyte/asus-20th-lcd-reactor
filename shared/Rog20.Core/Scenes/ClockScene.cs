using SkiaSharp;
using static Rog20Monitor.Gfx;

namespace Rog20Monitor;

/// <summary>
/// A large clock with the date and a ticking seconds track. Deliberately minimal: it doubles as the example
/// of a complete scene (one class, both targets, no registration needed).
/// </summary>
public sealed class ClockScene : IScene
{
    private const int W = Panels.W, H = Panels.H;

    public string Id => "clock";
    public string Name => "Clock";
    public string Description => "The time in large type, the date in gold, and a track of sixty ticks that fills as the minute passes.";
    public SceneTargets Targets => SceneTargets.Both;
    public int Order => 30;

    public void DrawGpu(SKCanvas c, DashboardState st)
    {
        var now = SceneClock.Now;
        Glow(c, new SKPoint(W / 2f, H * 0.55f), W * 0.5f);
        Label(c, now.ToString("HH:mm"), W / 2f, 640, 520, Text, SKTextAlign.Center, bold: true);
        Seconds(c, now, 340, W - 340, 750);
        Label(c, now.ToString("dddd  ·  d MMMM").ToUpperInvariant(), W / 2f, 940, 72, Gold, SKTextAlign.Center, bold: true);
    }

    public void DrawAio(SKCanvas c, DashboardState st)
    {
        var now = SceneClock.Now;
        // Top screen: the time. Bottom screen: the date and the seconds.
        Glow(c, new SKPoint(W / 2f, H), W * 0.6f);
        Label(c, now.ToString("HH:mm"), W / 2f, 800, 620, Text, SKTextAlign.Center, bold: true);
        Label(c, now.ToString("dddd").ToUpperInvariant(), W / 2f, H + 330, 150, Gold, SKTextAlign.Center, bold: true);
        Label(c, now.ToString("d MMMM yyyy").ToUpperInvariant(), W / 2f, H + 480, 84, Dim, SKTextAlign.Center, bold: true);
        Seconds(c, now, 300, W - 300, H + 640);
    }

    private static void Glow(SKCanvas c, SKPoint center, float radius)
    {
        using var glow = new SKPaint
        {
            Shader = SKShader.CreateRadialGradient(center, radius, [Gold.WithAlpha(26), SKColors.Transparent], SKShaderTileMode.Clamp),
        };
        c.DrawCircle(center, radius, glow);
    }

    /// <summary>Sixty ticks between <paramref name="left"/> and <paramref name="right"/>; the passed ones are gold.</summary>
    private static void Seconds(SKCanvas c, DateTime now, float left, float right, float top)
    {
        float step = (right - left) / 59f;
        float sec = now.Second + now.Millisecond / 1000f;
        using var p = new SKPaint { IsAntialias = true };
        for (int i = 0; i < 60; i++)
        {
            float x = left + i * step, h = i % 5 == 0 ? 72 : 44;
            var r = new SKRect(x - 6, top, x + 6, top + h);
            p.Color = i < now.Second ? (i % 5 == 0 ? Gold : GoldDim)
                : i == now.Second ? Lerp(Track, Gold, Math.Clamp((sec - i) * 2, 0, 1))
                : Track;
            c.DrawRoundRect(r, 6, 6, p);
        }
    }
}
