using SkiaSharp;

namespace Rog20Monitor;

// The original scenes, registered as IScene. Their layouts live in Panels*.cs, GamePanels.cs and Themes.cs.

/// <summary>The practical dashboard: everything the sensors report, on both screens.</summary>
public sealed class MonitorScene : IScene
{
    public string Id => "monitor";
    public string Name => "System monitor";
    public string Description => "GPU temperature, power, clocks, VRAM and fans on the 5090. CPU, all threads, cooling, memory, drives and network on the AIO.";
    public SceneTargets Targets => SceneTargets.Both;
    public int Order => 0;
    public void DrawGpu(SKCanvas c, DashboardState st) => Panels.Gpu(c, st);
    public void DrawAio(SKCanvas c, DashboardState st) => Panels.Aio(c, st);
}

/// <summary>Frame timing of the foreground game; switched in automatically while a game runs.</summary>
public sealed class GameScene : IScene
{
    public string Id => "game";
    public string Name => "Game mode";
    public string Description => "FPS, 1% low, frame time and GPU busy on the 5090. CPU vs GPU bound, FPS history, latency and frame pacing on the AIO.";
    public SceneTargets Targets => SceneTargets.Both;
    public bool RequiresGame => true;
    public int Order => 10;
    public void DrawGpu(SKCanvas c, DashboardState st) => Panels.GameGpu(c, st, st.Game!);
    public void DrawAio(SKCanvas c, DashboardState st) => Panels.GameAio(c, st, st.Game!);
}

/// <summary>Gold light streaks whose speed follows GPU load. Half of the old "theme" scene.</summary>
public sealed class WarpScene : IScene
{
    public string Id => "warp";
    public string Name => "Warp";
    public string Description => "Gold light streaks racing across the panel, faster as GPU load rises, with temperature, power and VRAM.";
    public SceneTargets Targets => SceneTargets.Gpu;
    public IReadOnlyList<string> Aliases => ["theme"];
    public int Order => 20;
    public void DrawGpu(SKCanvas c, DashboardState st) => Panels.WarpGpu(c, st);
}

/// <summary>The precision-instrument dial across the AIO seam. Half of the old "theme" scene.</summary>
public sealed class DialScene : IScene
{
    public string Id => "dial";
    public string Name => "Instrument dial";
    public string Description => "A rotating gold dial centred on the seam: one bar per CPU thread, a temperature arc, power below the divider.";
    public SceneTargets Targets => SceneTargets.Aio;
    public IReadOnlyList<string> Aliases => ["theme"];
    public int Order => 21;
    public void DrawAio(SKCanvas c, DashboardState st) => Panels.ReactorAio(c, st);
}

/// <summary>All pixels off. Also what the engine shows while the PC is locked, asleep or idle.</summary>
public sealed class BlackScene : IScene
{
    public string Id => "black";
    public string Name => "Black";
    public string Description => "Every pixel off. A rest period for the OLEDs in a playlist.";
    public SceneTargets Targets => SceneTargets.Both;
    public int Order => 1000;
    public void DrawGpu(SKCanvas c, DashboardState st) => c.Clear(SKColors.Black);
    public void DrawAio(SKCanvas c, DashboardState st) => c.Clear(SKColors.Black);
}
