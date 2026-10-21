namespace Rog20Monitor;

/// <summary>
/// Local time as the scenes should show it. On the PC that's the system clock; the screens' own clocks are
/// unreliable (they drift and boot with stale dates), so the screen app points <see cref="Source"/> at the PC
/// time carried in each <see cref="ScreenUpdate"/>.
/// </summary>
public static class SceneClock
{
    public static Func<DateTime> Source { get; set; } = () => DateTime.Now;

    public static DateTime Now => Source();
}
