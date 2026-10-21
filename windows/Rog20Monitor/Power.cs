using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Rog20Monitor;

/// <summary>
/// Darkens the screens while the PC is locked or asleep, or after an idle timeout without
/// keyboard/mouse input (not while a game runs: controller input doesn't count as input to Windows).
/// While inactive the stream loops send an all-black frame (OLED pixels off) and brightness drops to 0;
/// on wake the daylight brightness is restored.
///
/// Darkness is done with black frames plus <c>brightness</c> 0 rather than the screens' <c>power</c>
/// events, which keeps the behaviour identical on every firmware.
/// </summary>
public sealed class ScreenPower : IDisposable
{
    private readonly Func<bool> _busy;
    private readonly Action<int?> _setBrightness; // null = current daylight level
    private readonly Timer _idleTimer;
    private readonly object _gate = new();
    private bool _locked, _idleOff;

    /// <summary>False while the PC is locked or asleep, or the screens are dark for idleness.</summary>
    public bool Active { get { lock (_gate) return !_locked && !_idleOff; } }

    /// <summary>Idle timeout; zero = never. Settable so a settings change applies without a restart.</summary>
    public TimeSpan OffAfter { get; set; }

    public ScreenPower(TimeSpan offAfter, Func<bool> busy, Action<int?> setBrightness)
    {
        OffAfter = offAfter;
        _busy = busy;
        _setBrightness = setBrightness;
        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        _idleTimer = new Timer(_ => CheckIdle(), null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
    }

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionLock) Set(locked: true, why: "PC locked");
        else if (e.Reason == SessionSwitchReason.SessionUnlock) Set(locked: false, why: "PC unlocked");
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend) Set(locked: true, why: "PC suspending");
        else if (e.Mode == PowerModes.Resume) Set(locked: false, why: "PC resumed");
    }

    private void CheckIdle()
    {
        var offAfter = OffAfter;
        bool idle = offAfter > TimeSpan.Zero && IdleTime() >= offAfter && !_busy();
        Set(idleOff: idle, why: idle ? $"idle for {offAfter.TotalMinutes:0} min" : "input again");
    }

    /// <summary>Updates one reason for darkness and switches the screens when the overall state changes.</summary>
    private void Set(bool? locked = null, bool? idleOff = null, string why = "")
    {
        lock (_gate)
        {
            bool wasActive = !_locked && !_idleOff;
            _locked = locked ?? _locked;
            _idleOff = idleOff ?? _idleOff;
            bool active = !_locked && !_idleOff;
            if (active == wasActive) return;
            Log($"{why}: screens {(active ? "on" : "dark")}");
            _setBrightness(active ? null : 0);
        }
    }

    private static void Log(string msg) => Console.WriteLine($"{DateTime.Now:HH:mm:ss} {msg}");

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo { public uint cbSize, dwTime; }

    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInputInfo info);

    private static TimeSpan IdleTime()
    {
        var info = new LastInputInfo { cbSize = (uint)Marshal.SizeOf<LastInputInfo>() };
        return GetLastInputInfo(ref info) ? TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - info.dwTime)) : TimeSpan.Zero;
    }

    public void Dispose()
    {
        _idleTimer.Dispose();
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
    }
}
