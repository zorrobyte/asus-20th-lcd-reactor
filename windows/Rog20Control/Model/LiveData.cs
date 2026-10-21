using System.Diagnostics;
using Rog20Monitor;

namespace Rog20Control;

/// <summary>
/// The dashboard state the previews draw from. While the engine is connected it is fed the engine's own
/// <see cref="ScreenUpdate"/> lines, smoothed and extrapolated exactly as a screen running the native renderer
/// does, so a preview matches the screen. While it isn't, it runs on <see cref="DemoData"/> and the local
/// playlists. All members are used on the UI thread.
/// </summary>
public sealed class LiveData
{
    private readonly Func<EngineSettings> _settings;
    private readonly Dictionary<string, ScreenUpdate> _last = [];
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private double _lastT = double.NaN, _lastUpdate = double.NegativeInfinity;
    private float _spin, _spinRate;
    private double _spinAt;

    public LiveData(Func<EngineSettings> settings)
    {
        _settings = settings;
        Panels.ReactorSpinSource = () => Live ? _spin + _spinRate * (float)(_clock.Elapsed.TotalSeconds - _spinAt) : LocalSpin();
    }

    /// <summary>Live readings for the screen previews.</summary>
    public DashboardState State { get; } = new();

    /// <summary>The same readings plus a game (the real one, or a demo), so every scene in the gallery has something to show.</summary>
    public DashboardState Gallery { get; } = new();

    /// <summary>True while engine updates keep arriving.</summary>
    public bool Live => _clock.Elapsed.TotalSeconds - _lastUpdate < 2.5;

    /// <summary>An engine update line for <paramref name="target"/> ("gpu" or "aio").</summary>
    public void Apply(string target, string line)
    {
        if (Wire.Decode(line) is not { } u) return;
        _last[target] = u;
        _lastUpdate = _clock.Elapsed.TotalSeconds;
        // Both targets get the same reading at each sensor read; push it once.
        if (u.T == _lastT) return;
        _lastT = u.T;
        (_spin, _spinRate, _spinAt) = (u.Spin, u.SpinRate, _clock.Elapsed.TotalSeconds);
        State.Game = u.Game;
        State.Push(u.Now);
        // Push smooths a snapshot in place, so the gallery gets its own copy.
        Gallery.Game = u.Game ?? DemoGame();
        Gallery.Push(Wire.Decode(line)!.Now);
    }

    /// <summary>Call ~4 times a second: keeps the states moving on demo data while the engine is away.</summary>
    public void Tick()
    {
        if (Live) return;
        double t = _clock.Elapsed.TotalSeconds;
        State.Game = null;
        State.Push(DemoData.Snapshot(t));
        Gallery.Game = DemoGame();
        Gallery.Push(DemoData.Snapshot(t));
    }

    /// <summary>The scene on <paramref name="target"/>: the engine's choice, or the local playlist's while offline.</summary>
    public string SceneFor(string target)
    {
        if (Live && _last.TryGetValue(target, out var u)) return u.Scene;
        var (entry, _) = Playlist.At(_settings().For(target).Playlist, DateTime.Now);
        return entry?.Scene ?? SceneRegistry.FallbackId;
    }

    /// <summary>The pixel-shift offset the engine sent for <paramref name="target"/> (none while offline).</summary>
    public (float X, float Y) Shift(string target) =>
        Live && _last.TryGetValue(target, out var u) ? (u.ShiftX, u.ShiftY) : (0, 0);

    private GameFrames DemoGame() => DemoData.Game(_clock.Elapsed.TotalSeconds);

    private float LocalSpin()
    {
        // Offline: integrate the dial rotation from the demo CPU load.
        double now = _clock.Elapsed.TotalSeconds;
        _spin += (float)(now - _spinAt) * Panels.ReactorSpinRate(State.Now);
        _spinAt = now;
        return _spin;
    }
}
