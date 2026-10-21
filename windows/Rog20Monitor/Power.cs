using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Rog20Monitor;

/// <summary>
/// Darkens the screens while Windows has the monitor off (they follow the display's own sleep timeout), while
/// the PC is locked or asleep, or after an optional idle timeout without keyboard/mouse input (not while a game
/// runs: controller input doesn't count as input to Windows).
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
    private bool _locked, _idleOff, _displayOff;

    /// <summary>False while the monitor is off, the PC is locked or asleep, or the screens are dark for idleness.</summary>
    public bool Active { get { lock (_gate) return !_locked && !_idleOff && !_displayOff; } }

    /// <summary>Idle timeout; zero = never. Settable so a settings change applies without a restart.</summary>
    public TimeSpan OffAfter { get; set; }

    // Windows' console display state (off / on / dimmed) arrives through a callback; no window is needed.
    private static readonly Guid ConsoleDisplayState = new("6fe69556-704a-47a0-8f24-c28d936fda47");
    private readonly PowerCallback _onDisplay; // kept alive: native code holds the delegate
    private IntPtr _displayRegistration;

    public ScreenPower(TimeSpan offAfter, Func<bool> busy, Action<int?> setBrightness)
    {
        OffAfter = offAfter;
        _busy = busy;
        _setBrightness = setBrightness;
        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        _idleTimer = new Timer(_ => CheckIdle(), null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));

        _onDisplay = OnPowerSetting;
        var subscribe = new DeviceNotifySubscribeParameters { Callback = _onDisplay };
        var guid = ConsoleDisplayState;
        if (PowerSettingRegisterNotification(ref guid, DeviceNotifyCallback, ref subscribe, out _displayRegistration) != 0)
            Log("could not subscribe to the display state; the screens won't follow the monitor");
    }

    /// <summary>Called on registration with the current state, then on every change: 0 = off, 1 = on, 2 = dimmed.</summary>
    private uint OnPowerSetting(IntPtr context, uint type, IntPtr setting)
    {
        const uint PowerSettingChange = 0x8013;
        if (type == PowerSettingChange && setting != IntPtr.Zero)
        {
            // POWERBROADCAST_SETTING: GUID PowerSetting; DWORD DataLength; DWORD Data.
            int state = Marshal.ReadInt32(setting, 16 + 4);
            Set(displayOff: state == 0, why: state == 0 ? "monitor off" : "monitor on");
        }
        return 0;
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
    private void Set(bool? locked = null, bool? idleOff = null, bool? displayOff = null, string why = "")
    {
        lock (_gate)
        {
            bool wasActive = !_locked && !_idleOff && !_displayOff;
            _locked = locked ?? _locked;
            _idleOff = idleOff ?? _idleOff;
            _displayOff = displayOff ?? _displayOff;
            bool active = !_locked && !_idleOff && !_displayOff;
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

    private delegate uint PowerCallback(IntPtr context, uint type, IntPtr setting);

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceNotifySubscribeParameters
    {
        public PowerCallback Callback;
        public IntPtr Context;
    }

    private const uint DeviceNotifyCallback = 2;

    [DllImport("powrprof.dll")]
    private static extern uint PowerSettingRegisterNotification(ref Guid settingGuid, uint flags,
        ref DeviceNotifySubscribeParameters recipient, out IntPtr registrationHandle);

    [DllImport("powrprof.dll")]
    private static extern uint PowerSettingUnregisterNotification(IntPtr registrationHandle);

    public void Dispose()
    {
        if (_displayRegistration != IntPtr.Zero) PowerSettingUnregisterNotification(_displayRegistration);
        _idleTimer.Dispose();
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
    }
}
