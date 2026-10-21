using SkiaSharp;

namespace Rog20Monitor;

/// <summary>Draws a named scene for the GPU panel or the AIO pair; used by the PC renderer and the screens alike.</summary>
public static class Scenes
{
    /// <summary>
    /// OLED burn-in guard: an offset along a slow Lissajous path (±14 layout px, ~6-7 minute cycle) so static
    /// edges and labels never sit on the same pixels for long.
    /// </summary>
    public static (float X, float Y) PixelShift(double seconds) =>
        ((float)(14 * Math.Sin(seconds * Math.Tau / 397)), (float)(14 * Math.Sin(seconds * Math.Tau / 331 + 1.3)));

    /// <param name="aio">false: the 2240x1080 GPU panel; true: the 2240x2160 AIO canvas (top screen above bottom).</param>
    /// <param name="scene">monitor, theme, game or black. "game" falls back to monitor when no game is set.</param>
    public static void Draw(SKCanvas c, DashboardState st, bool aio, string scene, float shiftX, float shiftY)
    {
        if (scene == "black")
        {
            c.Clear(SKColors.Black);
            return;
        }
        c.Clear(Gfx.Bg);
        c.Save();
        c.Translate(shiftX, shiftY);
        if (scene == "game" && st.Game is { } game)
        {
            if (aio) Panels.GameAio(c, st, game); else Panels.GameGpu(c, st, game);
        }
        else if (scene == "theme")
        {
            if (aio) Panels.ReactorAio(c, st); else Panels.WarpGpu(c, st);
        }
        else
        {
            if (aio) Panels.Aio(c, st); else Panels.Gpu(c, st);
        }
        c.Restore();
    }
}
