using System.Text.Json;
using System.Text.Json.Serialization;

namespace Rog20Monitor;

/// <summary>
/// The engine's local control channel (a named pipe; see windows/Rog20Monitor/ControlServer.cs): one JSON
/// <see cref="ControlMessage"/> per line in each direction.
///
/// Engine to app: <c>hello</c> once, then <c>log</c> lines, <c>status</c> every second and an <c>update</c> per
/// target at every sensor read. App to engine: <c>show</c> (a scene on a target for a while, or pinned with
/// <c>seconds</c> 0), <c>goto</c> (jump to a playlist entry), <c>resume</c> (back to the playlist), <c>reload</c>
/// (re-read settings.json) and <c>quit</c>.
/// </summary>
public static class ControlProtocol
{
    /// <summary>Local name of the pipe (<c>\\.\pipe\Rog20Monitor.Control</c>).</summary>
    public const string PipeName = "Rog20Monitor.Control";

    /// <summary>The two targets: the GPU panel and the AIO pair.</summary>
    public static readonly string[] Targets = ["gpu", "aio"];

    public static string Encode(ControlMessage m) => JsonSerializer.Serialize(m, ControlJson.Default.ControlMessage);

    public static ControlMessage? Decode(string line)
    {
        try { return JsonSerializer.Deserialize(line, ControlJson.Default.ControlMessage); }
        catch (JsonException) { return null; }
    }
}

public sealed class ControlMessage
{
    /// <summary>hello, log, status, update | show, goto, resume, reload, quit.</summary>
    public string Type = "";

    /// <summary>update, show, resume: "gpu" or "aio".</summary>
    public string? Target;

    /// <summary>update: the <see cref="ScreenUpdate"/> line exactly as a screen running the native renderer gets it.</summary>
    public string? Line;

    /// <summary>show: the scene id.</summary>
    public string? Scene;

    /// <summary>show: how long the override lasts; 0 = until resumed (a pin: kept across engine restarts and reboots in pins.json).</summary>
    public int Seconds;

    /// <summary>goto: index into the target's playlist of the entry to jump to.</summary>
    public int Index;

    /// <summary>log: one line of engine output.</summary>
    public string? Text;

    public EngineStatus? Status;
}

/// <summary>What the engine is doing, sent once a second.</summary>
public sealed class EngineStatus
{
    public string Version = "";
    public int ProcessId;
    public string ExePath = "";
    public DateTime StartedUtc;

    /// <summary>--bench (never opens screens) or ROG20_DEMO (synthetic sensors): a test instance.</summary>
    public bool Bench, Demo;

    public string Renderer = "";

    /// <summary>Screens found over USB: gpu, aio-top, aio-bottom. Native: those drawing for themselves.</summary>
    public string[] Screens = [], Native = [];

    /// <summary>Whole-process CPU use in percent of the machine (as Task Manager shows it).</summary>
    public float CpuPercent;

    /// <summary>The foreground game, or null.</summary>
    public string? Game;

    /// <summary>Brightness last sent to the screens (0-100), -1 before the first.</summary>
    public int Brightness = -1;

    /// <summary>False while the screens are dark (PC locked, asleep or idle).</summary>
    public bool ScreensOn = true;

    /// <summary>Per target ("gpu", "aio").</summary>
    public Dictionary<string, TargetStatus> Targets = [];

    public string SettingsPath = "";

    /// <summary>Why settings.json could not be used (the engine keeps its previous settings), or null.</summary>
    public string? SettingsError;

    /// <summary>Settings fixed by command-line flags, which win over settings.json: fps, scale, idle, ...</summary>
    public string[] CliOverrides = [];

    /// <summary>Settings changed in settings.json that only apply after an engine restart: scale, native.</summary>
    public string[] RestartNeeded = [];
}

public sealed class TargetStatus
{
    /// <summary>The scene on screen (as requested; the screens resolve aliases and fallbacks).</summary>
    public string Scene = "";

    /// <summary>Why: playlist, game, override or off.</summary>
    public string Source = "";

    /// <summary>Until the playlist moves on or the override ends; 0 = open-ended.</summary>
    public double SecondsLeft;

    /// <summary>Frames rendered per second over the last second (0 while dark or native).</summary>
    public float Fps;
}

[JsonSourceGenerationOptions(IncludeFields = true, NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(ControlMessage))]
internal sealed partial class ControlJson : JsonSerializerContext;
