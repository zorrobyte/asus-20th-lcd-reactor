namespace Rog20Monitor;

/// <summary>A spiral galaxy of GPU particles rendered by godot/galaxy, driven by the RTX 5090's readings.</summary>
public sealed class GodotGalaxyScene : GodotScene
{
    public override string Id => "galaxy";
    public override string Name => "Galaxy";
    public override string Description => "A spiral galaxy of particles turning faster and brighter with GPU load, its core glowing with GPU power and its stars shifting from blue through gold to red as the GPU heats, with new stars for network traffic and jets from the core while gaming.";
    public override SceneTargets Targets => SceneTargets.Gpu;
    public override int Order => 62;
    public override string Project => "galaxy";
}
