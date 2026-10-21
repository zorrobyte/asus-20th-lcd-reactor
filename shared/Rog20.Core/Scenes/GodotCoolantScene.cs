namespace Rog20Monitor;

/// <summary>A 3D cutaway of the AIO loop rendered by Godot (godot/coolant-loop) on the Radeon iGPU.</summary>
public sealed class GodotCoolantScene : GodotScene
{
    public override string Id => "coolant3d";
    public override string Name => "Coolant Loop";
    public override string Description => "A 3D cutaway of the AIO: coolant glows hot from the pump and returns cooled from the radiator, coloured by CPU temperature, with the pump and each fan spinning to their real RPM, a ring of per-thread load and big CPU, pump and fan readouts.";
    public override SceneTargets Targets => SceneTargets.Aio;
    public override int Order => 63;
    public override string Project => "coolant-loop";
}
