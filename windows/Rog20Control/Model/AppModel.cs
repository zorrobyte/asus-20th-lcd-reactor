using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Rog20Monitor;

namespace Rog20Control;

public enum EngineState
{
    /// <summary>No engine process.</summary>
    Offline,

    /// <summary>Just launched from here; waiting for its control channel.</summary>
    Starting,

    /// <summary>Connected.</summary>
    Running,

    /// <summary>A Rog20Monitor process runs but offers no control channel (an older build, or another user's).</summary>
    Unreachable,
}

/// <summary>Everything the window binds to. Lives on the UI thread.</summary>
public sealed class AppModel : Observable
{
    private readonly DispatcherTimer _tick, _save;
    private EngineStatus? _status;
    private EngineState _state = EngineState.Offline;
    private int[] _processes = [];
    private DateTime _launchedAt = DateTime.MinValue;
    private string _settingsPath, _saveText = "", _notice = "";
    private bool _engineAtLogon, _appAtLogon;
    private int _tickCount;

    public AppModel()
    {
        Prefs = UiPrefs.Load();
        _settingsPath = EngineSettings.DefaultPath;
        Settings = EngineSettings.Load(_settingsPath, out var error);
        if (error != null) _notice = $"settings.json could not be read ({error}); showing defaults.";
        Scenes = SceneRegistry.All.Select(s => new SceneInfo(s)).ToArray();
        Live = new LiveData(() => Settings);
        Gpu = new ScreenModel(this, "gpu");
        Aio = new ScreenModel(this, "aio");
        Gpu.Load(Settings.Gpu);
        Aio.Load(Settings.Aio);
        Fans = new FansModel(this);
        Rgb = new RgbModel(this);
        Fans.Load(Settings.Fans);
        Rgb.Load(Settings.Rgb);

        Client = new EngineClient(Environment.GetEnvironmentVariable("ROG20_PIPE") is { Length: > 0 } p ? p : ControlProtocol.PipeName);
        Client.Message += m => Ui(() => OnMessage(m));
        Client.ConnectionChanged += _ => Ui(RefreshState);

        StartEngine = new Command(DoStartEngine, _ => State is EngineState.Offline);
        StopEngine = new Command(() => Client.Send(new ControlMessage { Type = "quit" }), _ => State == EngineState.Running);
        RestartEngine = new Command(DoRestartEngine, _ => State == EngineState.Running);
        ReplaceEngine = new Command(DoReplaceEngine, _ => State == EngineState.Unreachable && !Client.AccessDenied);
        OpenSettingsFolder = new Command(() => Process.Start("explorer.exe", $"/select,\"{_settingsPath}\""));
        ResetSettings = new Command(DoResetSettings);
        SetHold = new Command(s => HoldSeconds = int.Parse((string)s!));

        _tick = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) => Tick(), Dispatcher.CurrentDispatcher);
        _save = new DispatcherTimer(TimeSpan.FromMilliseconds(400), DispatcherPriority.Background, (_, _) => SaveNow(), Dispatcher.CurrentDispatcher);
        _save.Stop();
        _engineAtLogon = Launcher.TaskEnabled();
        _appAtLogon = Launcher.AppAutostart;
    }

    public void Start()
    {
        Client.Start();
        _tick.Start();
        RefreshState();
    }

    public UiPrefs Prefs { get; }
    public EngineSettings Settings { get; private set; }
    public EngineClient Client { get; }
    public LiveData Live { get; }
    public SceneInfo[] Scenes { get; }
    public ScreenModel Gpu { get; }
    public ScreenModel Aio { get; }
    public FansModel Fans { get; }
    public RgbModel Rgb { get; }
    public ScreenModel[] ScreenList => [Gpu, Aio];
    public ScreenModel Screen(string target) => target == "aio" ? Aio : Gpu;
    public ObservableCollection<string> Log { get; } = [];

    public Command StartEngine { get; }
    public Command StopEngine { get; }
    public Command RestartEngine { get; }
    public Command ReplaceEngine { get; }
    public Command OpenSettingsFolder { get; }
    public Command ResetSettings { get; }
    public Command SetHold { get; }

    /// <summary>Raised after an engine log line was appended (for auto-scroll).</summary>
    public event Action? LogAppended;

    // ---------------------------------------------------------------- engine state
    public EngineStatus? Status => _status;
    public EngineState State { get => _state; private set { if (Set(ref _state, value)) RaiseStatus(); } }
    public bool IsRunning => State == EngineState.Running;
    public bool IsNotRunning => State != EngineState.Running;
    public bool IsOffline => State == EngineState.Offline;
    public bool IsUnreachable => State == EngineState.Unreachable && !Client.AccessDenied;

    public string StateTitle => State switch
    {
        EngineState.Running => _status is { Bench: true } ? "Test engine" : "Engine running",
        EngineState.Starting => "Engine starting",
        EngineState.Unreachable => "Engine unreachable",
        _ => "Engine stopped",
    };

    public string StateDetail => State switch
    {
        EngineState.Running when _status != null =>
            _status.Bench ? "Bench mode: no screens are driven" :
            _status.Screens.Length == 0 ? "No screens found over USB" :
            $"{_status.Screens.Length} of 3 screens connected",
        EngineState.Starting => "Waiting for the engine's control channel…",
        EngineState.Unreachable => Client.AccessDenied
            ? "It runs as another user; this app can't connect to it."
            : $"Rog20Monitor (pid {string.Join(", ", _processes)}) runs without a control channel: probably an older build. Stop it and start this one.",
        _ => "The screens aren't being driven. Previews show demo data and your playlists.",
    };

    public string RendererText => _status?.Renderer is { Length: > 0 } r ? ShortRenderer(r) : "—";
    public string ScreensText => _status == null ? "—" : _status.Screens.Length == 0 ? "none" : string.Join(" · ", _status.Screens);
    public string CpuText => _status == null ? "—" : $"{_status.CpuPercent:0.0} %";
    public string GameText => _status?.Game is { Length: > 0 } g ? g : _status == null ? "—" : "NONE";
    public string GameDetail => _status?.Game is { Length: > 0 } ? (Gpu.GameAuto || Aio.GameAuto ? "Screens in Game mode" : "Game mode is off") : "Playlists are running";
    public string BrightnessText => _status is { Brightness: >= 0 } s ? (s.ScreensOn ? $"{s.Brightness} %" : "dark") : "—";
    public string GpuFpsText => _status?.Targets.GetValueOrDefault("gpu") is { } t ? $"{t.Fps:0.0} fps" : "—";
    public string AioFpsText => _status?.Targets.GetValueOrDefault("aio") is { } t ? $"{t.Fps:0.0} fps" : "—";
    public string UptimeText => _status == null ? "—" : Uptime(DateTime.UtcNow - _status.StartedUtc);
    public string PidText => _status == null ? "—" : _status.ProcessId.ToString();
    public string ExeText => _status?.ExePath is { Length: > 0 } exe ? exe : Launcher.FindEngine(Prefs.EnginePath) ?? "Rog20Monitor.exe not found";
    public string SettingsPathText => _settingsPath;
    public bool HasScreen(string name) => _status?.Screens.Contains(name) == true;
    public bool GpuConnected => HasScreen("gpu");
    public bool AioTopConnected => HasScreen("aio-top");
    public bool AioBottomConnected => HasScreen("aio-bottom");
    public string NativeText => _status == null ? "—" : _status.Native.Length == 0 ? "off" : string.Join(" · ", _status.Native);

    /// <summary>Warnings worth a banner: settings errors, command-line overrides, restart needed.</summary>
    public string Notice => _status?.SettingsError is { } err ? $"The engine can't read settings.json: {err}" : _notice;
    public bool HasNotice => Notice.Length > 0;

    public string OverridesText => _status is { CliOverrides.Length: > 0 } s
        ? $"The engine was started with command-line flags for {string.Join(", ", s.CliOverrides)}; those win over the values here."
        : "";
    public bool HasOverrides => OverridesText.Length > 0;
    public bool RestartNeeded => _status is { RestartNeeded.Length: > 0 };

    private void RaiseStatus()
    {
        RaiseStatusNames();
        Fans.UpdateStatus(_status?.Fans);
        Rgb.UpdateStatus(_status?.Rgb);
    }

    private void RaiseStatusNames() => Raise(nameof(Status), nameof(State), nameof(IsRunning), nameof(IsNotRunning), nameof(IsOffline), nameof(IsUnreachable), nameof(StateTitle),
        nameof(StateDetail), nameof(RendererText), nameof(ScreensText), nameof(CpuText), nameof(GameText), nameof(GameDetail), nameof(BrightnessText),
        nameof(GpuFpsText), nameof(AioFpsText), nameof(UptimeText), nameof(PidText), nameof(ExeText), nameof(GpuConnected),
        nameof(AioTopConnected), nameof(AioBottomConnected), nameof(NativeText), nameof(Notice), nameof(HasNotice),
        nameof(OverridesText), nameof(HasOverrides), nameof(RestartNeeded), nameof(SettingsPathText));

    private void OnMessage(ControlMessage m)
    {
        switch (m.Type)
        {
            case "update" when m.Target != null && m.Line != null:
                Live.Apply(m.Target, m.Line);
                break;
            case "hello" or "status" when m.Status != null:
                _status = m.Status;
                if (m.Type == "hello") Log.Clear();
                AdoptEngine(m.Status);
                RefreshState();
                RaiseStatus();
                UpdateScreens();
                break;
            case "log" when m.Text != null:
                Log.Add(m.Text);
                while (Log.Count > 600) Log.RemoveAt(0);
                LogAppended?.Invoke();
                break;
        }
    }

    /// <summary>Edit the settings file the engine actually reads, and remember where the engine lives.</summary>
    private void AdoptEngine(EngineStatus s)
    {
        if (!s.Bench && s.ExePath.Length > 0 && Prefs.EnginePath != s.ExePath)
        {
            Prefs.EnginePath = s.ExePath;
            Prefs.Save();
        }
        if (s.SettingsPath.Length > 0 && !string.Equals(Path.GetFullPath(s.SettingsPath), Path.GetFullPath(_settingsPath), StringComparison.OrdinalIgnoreCase))
        {
            SaveNow();
            _settingsPath = s.SettingsPath;
            Settings = EngineSettings.Load(_settingsPath, out _);
            Gpu.Load(Settings.Gpu);
            Aio.Load(Settings.Aio);
            Fans.Load(Settings.Fans);
            Rgb.Load(Settings.Rgb);
            RaiseSettings();
        }
    }

    private void RefreshState()
    {
        if (Client.Connected) { State = EngineState.Running; return; }
        _status = null;
        _processes = Launcher.EngineProcesses();
        State = _processes.Length == 0
            ? (DateTime.UtcNow - _launchedAt < TimeSpan.FromSeconds(20) ? EngineState.Starting : EngineState.Offline)
            : DateTime.UtcNow - _launchedAt < TimeSpan.FromSeconds(20) ? EngineState.Starting : EngineState.Unreachable;
        RaiseStatus();
    }

    private void Tick()
    {
        Live.Tick();
        if (++_tickCount % 4 != 0) return;
        if (!Client.Connected) RefreshState();
        UpdateScreens();
        Raise(nameof(UptimeText));
    }

    private void UpdateScreens()
    {
        foreach (var s in ScreenList) s.UpdateNow(_status?.Targets.GetValueOrDefault(s.Target), Live.Live);
    }

    // ---------------------------------------------------------------- actions
    /// <summary>Shows a scene on a target now, for <see cref="HoldSeconds"/>.</summary>
    public void ShowNow(string target, string scene)
    {
        if (!Client.Connected) return;
        Client.Send(new ControlMessage { Type = "show", Target = target, Scene = scene, Seconds = Prefs.HoldSeconds });
    }

    /// <summary>Keeps <paramref name="scene"/> on a target until the playlist is resumed.</summary>
    public void Pin(string target, string scene)
    {
        if (!Client.Connected) return;
        Client.Send(new ControlMessage { Type = "show", Target = target, Scene = scene, Seconds = 0 });
    }

    /// <summary>Jumps a target's playlist to entry <paramref name="index"/>; it carries on from there.</summary>
    public void GoTo(string target, int index)
    {
        if (!Client.Connected) return;
        Client.Send(new ControlMessage { Type = "goto", Target = target, Index = index });
    }

    public void Resume(string target) => Client.Send(new ControlMessage { Type = "resume", Target = target });

    public int HoldSeconds
    {
        get => Prefs.HoldSeconds;
        set
        {
            Prefs.HoldSeconds = value;
            Prefs.Save();
            Raise(nameof(HoldSeconds));
        }
    }

    private void DoStartEngine()
    {
        if (Launcher.StartEngine(Launcher.FindEngine(Prefs.EnginePath)) is { } why)
        {
            if (why != "cancelled") MessageBox.Show($"Couldn't start the engine: {why}.", "Rog20 Control", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        _launchedAt = DateTime.UtcNow;
        RefreshState();
    }

    /// <summary>Asks the engine to exit, waits for it to go, and starts it again (scale and native apply at start).</summary>
    private async void DoRestartEngine()
    {
        int pid = _status?.ProcessId ?? 0;
        Client.Send(new ControlMessage { Type = "quit" });
        _launchedAt = DateTime.UtcNow;
        State = EngineState.Starting;
        for (int i = 0; i < 40 && (Client.Connected || Launcher.EngineProcesses().Contains(pid)); i++) await Task.Delay(250);
        DoStartEngine();
    }

    /// <summary>Stops an engine without a control channel (an older build; UAC prompt) and starts this one.</summary>
    private async void DoReplaceEngine()
    {
        var pids = _processes;
        if (Launcher.StopEngines(pids) is { } why)
        {
            if (why != "cancelled") MessageBox.Show($"Couldn't stop the old engine: {why}.", "Rog20 Control", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        for (int i = 0; i < 40 && Launcher.EngineProcesses().Intersect(pids).Any(); i++) await Task.Delay(250);
        DoStartEngine();
    }

    // ---------------------------------------------------------------- settings
    public int BrightnessDay { get => Settings.BrightnessDay; set { Settings.BrightnessDay = value; SettingsChanged(); Raise(nameof(BrightnessDay)); } }
    public int BrightnessNight { get => Settings.BrightnessNight; set { Settings.BrightnessNight = value; SettingsChanged(); Raise(nameof(BrightnessNight)); } }
    public int OffAfterMinutes { get => Settings.OffAfterMinutes; set { Settings.OffAfterMinutes = value; SettingsChanged(); Raise(nameof(OffAfterMinutes), nameof(OffAfterText)); } }
    public string OffAfterText => Settings.OffAfterMinutes == 0 ? "With the monitor" : $"{Settings.OffAfterMinutes} min";
    public int Fps { get => Settings.Fps; set { Settings.Fps = value; SettingsChanged(); Raise(nameof(Fps)); } }
    public bool PixelShift { get => Settings.PixelShift; set { Settings.PixelShift = value; SettingsChanged(); Raise(nameof(PixelShift)); } }
    public bool Native { get => Settings.Native; set { Settings.Native = value; SettingsChanged(); Raise(nameof(Native)); } }

    /// <summary>"0.5", "0.6", "0.75" or "1"; the segmented control binds to it as text.</summary>
    public string ScaleText
    {
        get => Settings.Scale.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        set
        {
            Settings.Scale = float.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
            SettingsChanged();
            Raise(nameof(ScaleText), nameof(ScaleDetail));
        }
    }

    public string ScaleDetail => $"{(int)Math.Round(2240 * Settings.Scale)} × {(int)Math.Round(1080 * Settings.Scale)} JPEG per screen";

    public string SaveText { get => _saveText; private set { if (Set(ref _saveText, value)) Raise(nameof(SaveFailed)); } }

    /// <summary>The last save failed; the pages colour the status red.</summary>
    public bool SaveFailed => _saveText.StartsWith("Couldn't save");

    private void RaiseSettings() => Raise(nameof(BrightnessDay), nameof(BrightnessNight), nameof(OffAfterMinutes), nameof(OffAfterText),
        nameof(Fps), nameof(PixelShift), nameof(Native), nameof(ScaleText), nameof(ScaleDetail), nameof(SettingsPathText));

    /// <summary>Saves shortly after the last change; the engine picks the file up by itself.</summary>
    public void SettingsChanged()
    {
        SaveText = "Saving…";
        _save.Stop();
        _save.Start();
    }

    private void SaveNow()
    {
        if (!_save.IsEnabled) return;
        _save.Stop();
        try
        {
            Settings.Save(_settingsPath);
            SaveText = $"Saved {DateTime.Now:HH:mm:ss}";
            Client.Send(new ControlMessage { Type = "reload" });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            SaveText = $"Couldn't save: {e.Message}";
        }
    }

    /// <summary>Flushes a pending save (on exit).</summary>
    public void Flush() => SaveNow();

    private void DoResetSettings()
    {
        if (MessageBox.Show("Reset playlists and all settings to their defaults?", "Rog20 Control",
                MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        Settings = new EngineSettings();
        Gpu.Load(Settings.Gpu);
        Aio.Load(Settings.Aio);
        Fans.Load(Settings.Fans);
        Rgb.Load(Settings.Rgb);
        RaiseSettings();
        SettingsChanged();
    }

    // ---------------------------------------------------------------- startup
    /// <summary>Engine at logon: registers or removes the scheduled task (each asks for admin through UAC).</summary>
    public bool EngineAtLogon
    {
        get => _engineAtLogon;
        set
        {
            if (value == _engineAtLogon) return;
            string? why;
            if (value)
            {
                var exe = Launcher.FindEngine(Prefs.EnginePath);
                why = exe == null ? "Rog20Monitor.exe not found; start the engine once first" : Launcher.RegisterTask(exe);
            }
            else why = Launcher.UnregisterTask();
            if (why != null && why != "cancelled")
                MessageBox.Show($"Couldn't change the scheduled task: {why}.", "Rog20 Control", MessageBoxButton.OK, MessageBoxImage.Warning);
            _engineAtLogon = Launcher.TaskEnabled();
            Raise(nameof(EngineAtLogon));
        }
    }

    public bool AppAtLogon
    {
        get => _appAtLogon;
        set
        {
            Launcher.AppAutostart = value;
            _appAtLogon = Launcher.AppAutostart;
            Raise(nameof(AppAtLogon));
        }
    }

    // ---------------------------------------------------------------- helpers
    private static void Ui(Action a) => Application.Current?.Dispatcher.BeginInvoke(a);

    /// <summary>"GPU (Direct3D 12 on AMD Radeon(TM) Graphics, vendor ...)" -> "Radeon iGPU (D3D12)".</summary>
    private static string ShortRenderer(string r) =>
        r.StartsWith("GPU") ? (r.Contains("Radeon") ? "Radeon iGPU · D3D12" : "GPU · D3D12") : r.StartsWith("CPU") ? "CPU raster" : r;

    private static string Uptime(TimeSpan t) =>
        t.TotalDays >= 1 ? $"{(int)t.TotalDays} d {t.Hours} h" : t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes} min" : $"{t.Minutes} min {t.Seconds} s";
}
