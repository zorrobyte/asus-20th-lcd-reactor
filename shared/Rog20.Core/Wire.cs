using System.Text.Json;
using System.Text.Json.Serialization;

namespace Rog20Monitor;

/// <summary>
/// What the PC sends to a screen running the on-device renderer, as one JSON line per update over an
/// ADB-forwarded TCP socket. The PC decides the scene and owns the clocks, so the two AIO halves stay in
/// step: they get identical updates and extrapolate the shared animation phase between them.
/// </summary>
public sealed class ScreenUpdate
{
    /// <summary>PC time in seconds; the screen uses the interval between updates to extrapolate phases.</summary>
    public double T;

    /// <summary>PC local time when the update was made; the screens' own clocks are unreliable.</summary>
    public DateTime LocalTime = DateTime.Now;

    /// <summary>A <see cref="SceneRegistry"/> id or alias: monitor, theme, game, black, ...</summary>
    public string Scene = "monitor";

    /// <summary>Raw sensor reading; the screen smooths it and keeps its own history, as the PC does.</summary>
    public Snapshot Now = new();

    public GameFrames? Game;

    /// <summary>OLED pixel-shift offset in layout pixels.</summary>
    public float ShiftX, ShiftY;

    /// <summary>Reactor dial rotation (radians) and its current rate (radians/s), integrated on the PC.</summary>
    public float Spin, SpinRate;
}

[JsonSourceGenerationOptions(IncludeFields = true, NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals)]
[JsonSerializable(typeof(ScreenUpdate))]
internal sealed partial class WireContext : JsonSerializerContext;

public static class Wire
{
    /// <summary>TCP port the screen app listens on (device side).</summary>
    public const int DevicePort = 47020;

    public static string Encode(ScreenUpdate u) => JsonSerializer.Serialize(u, WireContext.Default.ScreenUpdate);

    public static ScreenUpdate? Decode(string line)
    {
        try { return JsonSerializer.Deserialize(line, WireContext.Default.ScreenUpdate); }
        catch (JsonException) { return null; }
    }
}
