namespace Rog20Monitor;

/// <summary>A 3D energy reactor core rendered by the Godot project <c>godot/reactor</c> on the Radeon iGPU.</summary>
public sealed class GodotReactorScene : GodotScene
{
    public override string Id => "reactor3d";
    public override string Name => "Reactor";
    public override string Description => "A glowing reactor core in spinning gold containment rings: calm gold at idle, white-hot and crackling under CPU and GPU load, red when hot, with total power, temperatures and the time.";
    public override int Order => 60;
    public override string Project => "reactor";
}
