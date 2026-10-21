using System.Collections.Concurrent;
using System.Reflection;

namespace Rog20Monitor;

/// <summary>Fixed-length history of one value, oldest first.</summary>
public sealed class Series(int length)
{
    private readonly float[] _buf = Enumerable.Repeat(float.NaN, length).ToArray();
    private int _next;

    public void Add(float v)
    {
        _buf[_next] = v;
        _next = (_next + 1) % _buf.Length;
    }

    public float[] ToArray() => [.. _buf[_next..], .. _buf[.._next]];

    public float Max() => _buf.Where(v => !float.IsNaN(v)).DefaultIfEmpty(0).Max();
}

/// <summary>Latest snapshot, two minutes of history, and eased values for smooth gauges.</summary>
public sealed class DashboardState
{
    public const int HistorySeconds = 120;

    public Snapshot Now { get; private set; } = new();
    public Series GpuLoad { get; } = new(HistorySeconds);
    public Series GpuTemp { get; } = new(HistorySeconds);
    public Series GpuPower { get; } = new(HistorySeconds);
    public Series CpuLoad { get; } = new(HistorySeconds);
    public Series NetDown { get; } = new(HistorySeconds);
    public Series Fps { get; } = new(HistorySeconds);

    /// <summary>Frame stats of the foreground game; null when no game is running.</summary>
    public GameFrames? Game { get; set; }

    // Weight of each new reading in the displayed values; at 4 readings/s this settles in about half a second.
    private const float Smoothing = 0.45f;
    private static readonly FieldInfo[] FloatFields = typeof(Snapshot).GetFields()
        .Where(f => f.FieldType == typeof(float) || f.FieldType == typeof(float[])).ToArray();

    private readonly ConcurrentDictionary<string, float> _eased = [];
    private DateTime _lastHistory = DateTime.MinValue;

    /// <summary>Stores a reading, smoothed against the previous one; history graphs take one sample per second.</summary>
    public void Push(Snapshot s)
    {
        Blend(Now, s);
        Now = s;
        if (DateTime.UtcNow - _lastHistory < TimeSpan.FromSeconds(1)) return;
        _lastHistory = DateTime.UtcNow;
        GpuLoad.Add(s.GpuLoad);
        GpuTemp.Add(s.GpuTemp);
        GpuPower.Add(s.GpuPower);
        CpuLoad.Add(s.CpuLoad);
        NetDown.Add(s.NetDown);
        Fps.Add(Game?.Fps ?? float.NaN);
    }

    /// <summary>Pulls every numeric field of <paramref name="next"/> toward <paramref name="prev"/> (exponential smoothing).</summary>
    private static void Blend(Snapshot prev, Snapshot next)
    {
        foreach (var f in FloatFields)
        {
            if (f.FieldType == typeof(float))
                f.SetValue(next, Mix((float)f.GetValue(prev)!, (float)f.GetValue(next)!));
            else if (f.GetValue(prev) is float[] a && f.GetValue(next) is float[] b && a.Length == b.Length)
                for (int i = 0; i < b.Length; i++) b[i] = Mix(a[i], b[i]);
        }

        static float Mix(float old, float cur) =>
            float.IsNaN(old) || float.IsNaN(cur) ? cur : old + (cur - old) * Smoothing;
    }

    /// <summary>Moves a displayed fraction toward its target a little each frame.</summary>
    public float Ease(string key, float target)
    {
        if (float.IsNaN(target)) target = 0;
        float cur = _eased.TryGetValue(key, out var v) ? v : target;
        cur += (target - cur) * 0.3f;
        _eased[key] = cur;
        return cur;
    }
}
