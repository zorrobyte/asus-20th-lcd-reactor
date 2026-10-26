using System.Runtime.InteropServices;

namespace Rog20Monitor;

/// <summary>
/// Turns one device's mouse wheel into media keys (<see cref="InputSettings"/>), leaving every other mouse alone.
///
/// A low-level mouse hook can swallow a wheel event but doesn't say which device sent it; raw input names the
/// device but can't swallow anything. Windows posts the raw input message for an event before it calls the hook
/// (measured: the WM_INPUT is in our queue when the hook runs, or was already handled a moment earlier), so the
/// hook drains pending WM_INPUT, pairs the event with the oldest unclaimed raw wheel event of the same direction,
/// and swallows it only if that came from the device. Nothing is re-injected, so other mice behave exactly as
/// before, games included. Raw-input readers (games) still see the device's own wheel: only a driver could hide that.
///
/// Hook and window live on one dedicated thread with its own message loop, at high priority: Windows silently drops
/// a low-level hook that keeps missing its timeout.
/// </summary>
public sealed class WheelRemap : IDisposable
{
    private volatile InputSettings _settings;
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _ready = new();
    private uint _threadId;
    private IntPtr _hwnd, _hook;
    private readonly HookProc _hookProc;   // kept alive: native code holds the delegates
    private readonly WndProc _wndProc;
    private readonly Queue<(bool Match, bool Horizontal, long Tick)> _raw = new();
    private readonly Dictionary<IntPtr, bool> _devices = [];
    private int _remapped;

    public WheelRemap(InputSettings settings)
    {
        _settings = settings;
        _hookProc = OnHook;
        _wndProc = OnMessage;
        _thread = new Thread(Run) { IsBackground = true, Name = "wheel-remap", Priority = ThreadPriority.Highest };
        _thread.Start();
        _ready.Wait(TimeSpan.FromSeconds(5));
        Log($"wheel remap: {Describe(settings)}");
    }

    /// <summary>Live settings change; a new device string drops the cached device matches.</summary>
    public void Apply(InputSettings settings)
    {
        var old = _settings;
        _settings = settings;
        if (!string.Equals(old.Device, settings.Device, StringComparison.OrdinalIgnoreCase)) PostMessage(_hwnd, WmClearDevices, 0, 0);
        if (Describe(old) != Describe(settings)) Log($"wheel remap: {Describe(settings)}");
    }

    private static string Describe(InputSettings s) =>
        s.Enabled ? $"{s.Device}: roller -> {s.Vertical}, dial -> {s.Horizontal}" : "off";

    private void Run()
    {
        _threadId = GetCurrentThreadId();
        var hInstance = GetModuleHandle(null);
        var wc = new WndClassEx
        {
            cbSize = (uint)Marshal.SizeOf<WndClassEx>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = hInstance,
            lpszClassName = "Rog20WheelRemap",
        };
        RegisterClassEx(ref wc);
        _hwnd = CreateWindowEx(0, wc.lpszClassName, "", 0, 0, 0, 0, 0, HwndMessage, 0, hInstance, 0);
        var rid = new[] { new RawInputDevice { UsagePage = 1, Usage = 2, Flags = RidevInputSink, Target = _hwnd } }; // mice
        bool ok = _hwnd != 0 && RegisterRawInputDevices(rid, 1, (uint)Marshal.SizeOf<RawInputDevice>());
        if (ok) _hook = SetWindowsHookEx(WhMouseLl, _hookProc, hInstance, 0);
        if (!ok || _hook == 0) Log($"wheel remap: couldn't start (error {Marshal.GetLastWin32Error()})");
        _ready.Set();
        if (_hook == 0) return;

        while (GetMessage(out var msg, 0, 0, 0) > 0)
        {
            TranslateMessage(ref msg);
            DispatchMessage(ref msg);
        }
        UnhookWindowsHookEx(_hook);
        DestroyWindow(_hwnd);
    }

    private IntPtr OnHook(int code, IntPtr wParam, IntPtr lParam)
    {
        int msg = (int)wParam;
        if (code >= 0 && (msg == WmMouseWheel || msg == WmMouseHWheel) && _settings is { Enabled: true } s)
        {
            var info = Marshal.PtrToStructure<MsLlHookStruct>(lParam);
            bool horizontal = msg == WmMouseHWheel;
            if ((info.Flags & LlmhfInjected) == 0)
            {
                // Pending raw input first, so this event's own record is in the queue.
                while (PeekMessage(out var m, _hwnd, WmInput, WmInput, PmRemove))
                {
                    OnRawInput(m.lParam);
                    DefWindowProc(_hwnd, WmInput, m.wParam, m.lParam);
                }
                if (TakeRaw(horizontal))
                {
                    string action = horizontal ? s.Horizontal : s.Vertical;
                    if (action != "pass")
                    {
                        if (action != "off") PostMessage(_hwnd, WmAction, action == "tracks" ? 1 : 0, (short)(info.MouseData >> 16));
                        return 1;
                    }
                }
            }
        }
        return CallNextHookEx(_hook, code, wParam, lParam);
    }

    /// <summary>Removes the oldest raw wheel record of this direction; true if it came from the device.</summary>
    private bool TakeRaw(bool horizontal)
    {
        long now = Environment.TickCount64;
        while (_raw.Count > 0 && now - _raw.Peek().Tick > 250) _raw.Dequeue(); // never claimed: stale
        int n = _raw.Count;
        bool found = false, match = false;
        for (int i = 0; i < n; i++)
        {
            var r = _raw.Dequeue();
            if (!found && r.Horizontal == horizontal) (found, match) = (true, r.Match);
            else _raw.Enqueue(r);
        }
        return match;
    }

    private IntPtr OnMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case WmInput:
                OnRawInput(lParam);
                break; // DefWindowProc below does the WM_INPUT cleanup
            case WmAction:
                int delta = (int)lParam, notches = Math.Max(1, Math.Abs(delta) / 120);
                ushort vk = wParam == 1 ? (delta > 0 ? VkMediaNext : VkMediaPrev) : (delta > 0 ? VkVolumeUp : VkVolumeDown);
                for (int i = 0; i < notches; i++) Tap(vk);
                if (_remapped++ == 0) Log("wheel remap: first remapped notch");
                return 0;
            case WmClearDevices:
                _devices.Clear();
                return 0;
        }
        return DefWindowProc(hwnd, msg, wParam, lParam);
    }

    private void OnRawInput(IntPtr hRawInput)
    {
        int header = Marshal.SizeOf<RawInputHeader>();
        uint size = 0;
        GetRawInputData(hRawInput, RidInput, null, ref size, (uint)header);
        if (size == 0 || size > 256) return;
        var buf = new byte[size];
        if (GetRawInputData(hRawInput, RidInput, buf, ref size, (uint)header) != size) return;
        if (BitConverter.ToUInt32(buf, 0) != RimTypeMouse) return;
        ushort buttons = BitConverter.ToUInt16(buf, header + 4); // RAWMOUSE: usFlags, padding, usButtonFlags
        if ((buttons & (RiMouseWheel | RiMouseHWheel)) == 0) return;
        var device = (IntPtr)(IntPtr.Size == 8 ? BitConverter.ToInt64(buf, 8) : BitConverter.ToInt32(buf, 8));
        if (_raw.Count >= 64) _raw.Dequeue();
        _raw.Enqueue((IsDevice(device), (buttons & RiMouseHWheel) != 0, Environment.TickCount64));
    }

    private bool IsDevice(IntPtr device)
    {
        if (device == 0) return false; // injected input
        if (_devices.TryGetValue(device, out bool match)) return match;
        uint chars = 0;
        GetRawInputDeviceInfo(device, RidiDeviceName, null, ref chars);
        var name = new char[chars + 1];
        GetRawInputDeviceInfo(device, RidiDeviceName, name, ref chars);
        match = new string(name).Contains(_settings.Device, StringComparison.OrdinalIgnoreCase);
        return _devices[device] = match;
    }

    private static void Tap(ushort vk)
    {
        var inputs = new Input[2];
        inputs[0] = new Input { Type = InputKeyboard, Ki = new KeybdInput { Vk = vk } };
        inputs[1] = new Input { Type = InputKeyboard, Ki = new KeybdInput { Vk = vk, Flags = KeyeventfKeyUp } };
        SendInput(2, inputs, Marshal.SizeOf<Input>());
    }

    private static void Log(string msg) => Console.WriteLine($"{DateTime.Now:HH:mm:ss} {msg}");

    public void Dispose()
    {
        if (_threadId != 0) PostThreadMessage(_threadId, WmQuit, 0, 0);
        _thread.Join(TimeSpan.FromSeconds(2));
        _ready.Dispose();
    }

    // ---------------------------------------------------------------- Win32
    private const int WhMouseLl = 14, WmMouseWheel = 0x020A, WmMouseHWheel = 0x020E;
    private const uint WmInput = 0x00FF, WmQuit = 0x0012, WmAction = 0x8001, WmClearDevices = 0x8002, PmRemove = 1;
    private const uint LlmhfInjected = 1, RidevInputSink = 0x100, RidInput = 0x10000003, RidiDeviceName = 0x20000007, RimTypeMouse = 0;
    private const ushort RiMouseWheel = 0x0400, RiMouseHWheel = 0x0800;
    private const ushort VkVolumeDown = 0xAE, VkVolumeUp = 0xAF, VkMediaNext = 0xB0, VkMediaPrev = 0xB1;
    private const uint InputKeyboard = 1, KeyeventfKeyUp = 2;
    private static readonly IntPtr HwndMessage = -3;

    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);
    private delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct MsLlHookStruct { public int X, Y; public uint MouseData, Flags, Time; public IntPtr ExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputDevice { public ushort UsagePage, Usage; public uint Flags; public IntPtr Target; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputHeader { public uint Type, Size; public IntPtr Device, WParam; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClassEx
    {
        public uint cbSize, style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeybdInput { public ushort Vk, Scan; public uint Flags, Time; public IntPtr ExtraInfo; }

    // INPUT is a union whose largest member (MOUSEINPUT) is 32 bytes on x64; pad the keyboard variant to match.
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct Input { [FieldOffset(0)] public uint Type; [FieldOffset(8)] public KeybdInput Ki; }

    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr mod, uint threadId);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterRawInputDevices(RawInputDevice[] devices, uint count, uint size);
    [DllImport("user32.dll")] private static extern uint GetRawInputData(IntPtr hRawInput, uint command, byte[]? data, ref uint size, uint headerSize);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint GetRawInputDeviceInfo(IntPtr device, uint command, char[]? data, ref uint size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern ushort RegisterClassEx(ref WndClassEx wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(uint exStyle, string className, string title, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr DefWindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern int GetMessage(out Msg msg, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool PeekMessage(out Msg msg, IntPtr hwnd, uint min, uint max, uint remove);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref Msg msg);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessage(ref Msg msg);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint threadId, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, Input[] inputs, int size);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
}
