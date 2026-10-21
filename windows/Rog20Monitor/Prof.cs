using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Rog20Monitor;

/// <summary>
/// Lightweight per-component profiler for --bench. CPU time is the calling thread's cycle count
/// (QueryThreadCycleTime: precise, includes kernel time spent in driver calls on this thread),
/// converted to milliseconds with a calibrated cycle rate. Disabled unless <see cref="Enabled"/>.
/// </summary>
public static partial class Prof
{
    public static bool Enabled;

    private sealed class Stat
    {
        public long Calls, Cycles, WallTicks;
    }

    private static readonly ConcurrentDictionary<string, Stat> Stats = new();
    private static double _cyclesPerMs = 1;

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryThreadCycleTime(IntPtr thread, out ulong cycles);

    [LibraryImport("kernel32.dll")]
    private static partial IntPtr GetCurrentThread();

    public static ulong ThreadCycles()
    {
        QueryThreadCycleTime(GetCurrentThread(), out var c);
        return c;
    }

    /// <summary>Measures the thread cycle rate by spinning for ~200 ms.</summary>
    public static void Calibrate()
    {
        var best = 0.0;
        for (int i = 0; i < 3; i++)
        {
            var sw = Stopwatch.StartNew();
            ulong c0 = ThreadCycles();
            while (sw.ElapsedMilliseconds < 70) { }
            double rate = (ThreadCycles() - c0) / sw.Elapsed.TotalMilliseconds;
            best = Math.Max(best, rate); // the run least disturbed by preemption
        }
        _cyclesPerMs = best;
    }

    public readonly struct Scope : IDisposable
    {
        private readonly string? _key;
        private readonly ulong _c0;
        private readonly long _t0;

        public Scope(string key)
        {
            if (!Enabled) { _key = null; _c0 = 0; _t0 = 0; return; }
            _key = key;
            _c0 = ThreadCycles();
            _t0 = Stopwatch.GetTimestamp();
        }

        public void Dispose()
        {
            if (_key == null) return;
            long cycles = (long)(ThreadCycles() - _c0), wall = Stopwatch.GetTimestamp() - _t0;
            var s = Stats.GetOrAdd(_key, _ => new Stat());
            Interlocked.Increment(ref s.Calls);
            Interlocked.Add(ref s.Cycles, cycles);
            Interlocked.Add(ref s.WallTicks, wall);
        }
    }

    public static Scope Measure(string key) => new(key);

    public static void Reset() => Stats.Clear();

    /// <summary>Prints one line per component: calls, CPU ms per call, wall ms per call, share of one core.</summary>
    public static void Report(TimeSpan elapsed)
    {
        double secs = elapsed.TotalSeconds;
        Console.WriteLine($"{"component",-26}{"calls",8}{"cpu ms/call",13}{"wall ms/call",14}{"cpu % core",12}");
        foreach (var (key, s) in Stats.OrderBy(kv => kv.Key))
        {
            double cpuMs = s.Cycles / _cyclesPerMs, wallMs = s.WallTicks * 1000.0 / Stopwatch.Frequency;
            Console.WriteLine($"{key,-26}{s.Calls,8}{cpuMs / s.Calls,13:0.00}{wallMs / s.Calls,14:0.00}{cpuMs / 10 / secs,11:0.0}%");
        }
    }
}
