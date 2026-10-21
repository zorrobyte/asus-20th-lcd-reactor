namespace Rog20Monitor;

/// <summary>
/// "Silicon City": the CPU as a night city seen from a slow drone flyover, rendered by godot/city on the iGPU.
/// 32 towers, one per logical thread, in two districts (CCD1 and CCD2); their window lights, beacons and glow
/// follow each thread's load, street traffic speeds up with total CPU load and the palette warms with temperature.
/// </summary>
public sealed class GodotCityScene : GodotScene
{
    public override string Id => "city";
    public override string Name => "Silicon City";
    public override string Description => "The CPU as a night city from a drone: one tower per thread lit by its load, traffic flowing with CPU load, warming with temperature.";
    public override SceneTargets Targets => SceneTargets.Aio; // a CPU scene: it belongs on the CPU cooler
    public override int Order => 61;
    public override string Project => "city";
}
