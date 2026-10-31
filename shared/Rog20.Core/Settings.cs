using System.Text.Json;
using System.Text.Json.Serialization;

namespace Rog20Monitor;

/// <summary>One step of a playlist: show <see cref="Scene"/> for <see cref="Seconds"/>.</summary>
public sealed class PlaylistEntry
{
    public string Scene { get; set; } = SceneRegistry.FallbackId;
    public int Seconds { get; set; } = 30;
    public bool Enabled { get; set; } = true;
}

/// <summary>What one physical screen shows: the GPU panel, or the AIO pair (whose halves always share a scene).</summary>
public sealed class ScreenSettings
{
    /// <summary>Scenes in rotation while no game runs (or <see cref="GameAuto"/> is off).</summary>
    public List<PlaylistEntry> Playlist { get; set; } = [];

    /// <summary>Switch to the game scene while a game is in the foreground.</summary>
    public bool GameAuto { get; set; } = true;

    /// <summary>
    /// Let game mode replace a pinned scene (a "show now" with no expiry) while a game is in the foreground.
    /// Off by default: a pin wins. Needs <see cref="GameAuto"/>; timed "show now" overrides always win.
    /// </summary>
    public bool GameBeatsPin { get; set; }
}

/// <summary>Where a screen's scene comes from, highest priority first.</summary>
public enum SceneSource { Off, Timed, Pin, Game, Playlist }

/// <summary>The scene priority rule, kept free of state so it can be tested without hardware.</summary>
public static class ScenePriority
{
    /// <summary>
    /// Screens dark, then a timed "show now", then a pin (unless <paramref name="gameBeatsPin"/> and a game is
    /// in front with <paramref name="gameAuto"/> on), then the game, then the playlist.
    /// </summary>
    public static SceneSource Pick(bool screensOn, bool timedOverride, bool pinned, bool game, bool gameAuto, bool gameBeatsPin)
    {
        bool gameWins = game && gameAuto;
        if (!screensOn) return SceneSource.Off;
        if (timedOverride) return SceneSource.Timed;
        if (pinned && !(gameWins && gameBeatsPin)) return SceneSource.Pin;
        return gameWins ? SceneSource.Game : SceneSource.Playlist;
    }
}

/// <summary>
/// The engine's settings, edited by the control app and stored as plain JSON in
/// <c>%AppData%\Rog20Monitor\settings.json</c>. The defaults reproduce the engine's behaviour without a file.
/// </summary>
public sealed class EngineSettings
{
    public const int MinSeconds = 3, MaxSeconds = 24 * 3600;

    public ScreenSettings Gpu { get; set; } = Rotation("warp");
    public ScreenSettings Aio { get; set; } = Rotation("dial");

    /// <summary>Brightness 0-100 by day and by night, faded around sunrise and sunset.</summary>
    public int BrightnessDay { get; set; } = 100;
    public int BrightnessNight { get; set; } = 30;

    /// <summary>Minutes without keyboard/mouse input before the screens go dark; 0 = never.</summary>
    public int OffAfterMinutes { get; set; } = 0; // 0: the screens just follow the monitor

    /// <summary>JPEG frames per second per screen.</summary>
    public int Fps { get; set; } = 24;

    /// <summary>JPEG frame size relative to 2240x1080. Takes effect when the engine restarts.</summary>
    public float Scale { get; set; } = 0.5f;

    /// <summary>Let screens running the Rog20Screen app draw for themselves. Takes effect when the engine restarts.</summary>
    public bool Native { get; set; }

    /// <summary>OLED burn-in guard: move everything along a slow ±14 px path.</summary>
    public bool PixelShift { get; set; } = true;

    /// <summary>Fan curves (Cooling.cs); the engine controls the fans only while <see cref="FanSettings.Enabled"/>.</summary>
    public FanSettings Fans { get; set; } = FanSettings.Rig();

    /// <summary>RGB lighting through OpenRGB (Lighting.cs).</summary>
    public RgbSettings Rgb { get; set; } = new();

    /// <summary>Keyboard roller/dial remapping (Input.cs).</summary>
    public InputSettings Input { get; set; } = new();

    /// <summary>The default rotation: the monitor for 30 s, then the animated theme for 30 s.</summary>
    public static ScreenSettings Rotation(string theme) => new()
    {
        Playlist = [new() { Scene = "monitor", Seconds = 30 }, new() { Scene = theme, Seconds = 30 }],
    };

    /// <summary>"gpu" or "aio".</summary>
    public ScreenSettings For(string target) => target == "aio" ? Aio : Gpu;

    /// <summary><c>ROG20_SETTINGS</c> if set (tests), else <c>%AppData%\Rog20Monitor\settings.json</c>.</summary>
    public static string DefaultPath =>
        Environment.GetEnvironmentVariable("ROG20_SETTINGS") is { Length: > 0 } p ? p
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Rog20Monitor", "settings.json");

    /// <summary>Clamps every value into range and fills in anything missing.</summary>
    public EngineSettings Normalize()
    {
        Gpu ??= Rotation("warp");
        Aio ??= Rotation("dial");
        foreach (var screen in new[] { Gpu, Aio })
        {
            screen.Playlist ??= [];
            screen.Playlist.RemoveAll(e => e == null || string.IsNullOrWhiteSpace(e.Scene));
            foreach (var e in screen.Playlist) e.Seconds = Math.Clamp(e.Seconds, MinSeconds, MaxSeconds);
        }
        BrightnessDay = Math.Clamp(BrightnessDay, 0, 100);
        BrightnessNight = Math.Clamp(BrightnessNight, 0, 100);
        OffAfterMinutes = Math.Clamp(OffAfterMinutes, 0, 24 * 60);
        Fps = Math.Clamp(Fps, 1, 30);
        Scale = float.IsNaN(Scale) ? 0.5f : Math.Clamp(Scale, 0.25f, 1f);
        Fans = (Fans ?? FanSettings.Rig()).Normalize();
        Rgb = (Rgb ?? new RgbSettings()).Normalize();
        Input = (Input ?? new InputSettings()).Normalize();
        return this;
    }

    public EngineSettings Clone() => FromJson(ToJson());

    public string ToJson() => JsonSerializer.Serialize(this, SettingsJson.Default.EngineSettings);

    public static EngineSettings FromJson(string json) =>
        (JsonSerializer.Deserialize(json, SettingsJson.Default.EngineSettings) ?? new EngineSettings()).Normalize();

    /// <summary>Reads <paramref name="path"/>; a missing file gives the defaults, a broken one the defaults plus an error.</summary>
    public static EngineSettings Load(string path, out string? error)
    {
        error = null;
        try
        {
            return File.Exists(path) ? FromJson(File.ReadAllText(path)) : new EngineSettings();
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            error = e.Message;
            return new EngineSettings();
        }
    }

    /// <summary>Writes atomically (temp file + replace), so the engine's file watcher never reads half a file.</summary>
    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, ToJson());
        File.Move(tmp, path, overwrite: true);
    }
}

/// <summary>Which playlist entry is on at a given moment.</summary>
public static class Playlist
{
    /// <summary>
    /// The enabled entry playing at <paramref name="local"/> and the seconds it has left. Position comes from the
    /// wall clock rather than a timer, so screens with the same playlist stay in step across restarts, and the
    /// default 30 s + 30 s rotation shows the monitor at :00-:29 and the theme at :30-:59 of every minute.
    /// </summary>
    public static (PlaylistEntry? Entry, double SecondsLeft) At(IReadOnlyList<PlaylistEntry> entries, DateTime local)
    {
        long total = 0;
        foreach (var e in entries) if (e.Enabled && e.Seconds > 0) total += e.Seconds;
        if (total == 0) return (null, 0);
        double t = (local.Ticks / (double)TimeSpan.TicksPerSecond) % total;
        PlaylistEntry? last = null;
        foreach (var e in entries)
        {
            if (!e.Enabled || e.Seconds <= 0) continue;
            if (t < e.Seconds) return (e, e.Seconds - t);
            t -= e.Seconds;
            last = e;
        }
        return (last, 0);
    }

    /// <summary>
    /// How far to shift the clock so <see cref="At"/> lands at the start of entry <paramref name="index"/>;
    /// zero if that entry is disabled or out of range.
    /// </summary>
    public static TimeSpan OffsetTo(IReadOnlyList<PlaylistEntry> entries, int index, DateTime local)
    {
        if (index < 0 || index >= entries.Count || !entries[index].Enabled || entries[index].Seconds <= 0) return TimeSpan.Zero;
        long total = 0;
        double start = 0;
        for (int i = 0; i < entries.Count; i++)
        {
            if (!entries[i].Enabled || entries[i].Seconds <= 0) continue;
            if (i < index) start += entries[i].Seconds;
            total += entries[i].Seconds;
        }
        double now = (local.Ticks / (double)TimeSpan.TicksPerSecond) % total;
        double delta = (start - now) % total;
        return TimeSpan.FromSeconds(delta < 0 ? delta + total : delta);
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true,
    NumberHandling = JsonNumberHandling.AllowReadingFromString)]
[JsonSerializable(typeof(EngineSettings))]
internal sealed partial class SettingsJson : JsonSerializerContext;
