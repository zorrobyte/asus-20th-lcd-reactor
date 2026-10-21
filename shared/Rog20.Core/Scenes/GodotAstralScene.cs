namespace Rog20Monitor;

/// <summary>
/// "Astral": a slowly orbiting, studio-lit 3D model of the black-and-gold triple-fan card itself, rendered by the
/// Godot project <c>godot/astral</c> on the Radeon iGPU. Its fans spin from the real fan RPMs (stopped in zero-fan
/// mode) and the fin stack glows and shimmers with GPU temperature and power.
/// </summary>
public sealed class GodotAstralScene : GodotScene
{
    public override string Id => "astral3d";
    public override string Name => "Astral";
    public override string Description => "A slowly orbiting 3D black-and-gold card whose fans spin with the real RPMs and whose fin stack glows with GPU heat and power.";
    public override SceneTargets Targets => SceneTargets.Gpu;
    public override int Order => 79;
    public override string Project => "astral";
}
