using System.Collections.ObjectModel;
using Rog20Monitor;

namespace Rog20Control;

/// <summary>A registered scene, as the gallery and the playlist editor show it.</summary>
public sealed class SceneInfo(IScene scene)
{
    public IScene Scene { get; } = scene;
    public string Id => Scene.Id;
    public string Name => Scene.Name;
    public string Title => Scene.Name.ToUpperInvariant();
    public string Description => Scene.Description;
    public bool Gpu => Scene.Supports(SceneTargets.Gpu);
    public bool Aio => Scene.Supports(SceneTargets.Aio);
    public bool Both => Gpu && Aio;
    public bool RequiresGame => Scene.RequiresGame;

    /// <summary>The target to preview it on when there's room for only one.</summary>
    public string PrimaryTarget => Gpu ? "gpu" : "aio";

    public string TargetsText => Both ? "5090 panel + AIO pair" : Gpu ? "5090 panel only" : "AIO pair only";
}

/// <summary>One physical screen (the 5090 panel, or the AIO pair) with its playlist and what it shows now.</summary>
public sealed class ScreenModel : Observable
{
    private readonly AppModel _app;
    private bool _gameAuto, _gameBeatsPin;
    private string _nowName = "", _nowSource = "", _fps = "";
    private bool _isOverride;
    private EntryModel? _pinned;

    public ScreenModel(AppModel app, string target)
    {
        _app = app;
        Target = target;
        Kind = target == "aio" ? SceneTargets.Aio : SceneTargets.Gpu;
        Add = new Command(id => AddScene((string)id!));
        ShowNow = new Command(id => _app.ShowNow(Target, (string)id!));
        Resume = new Command(() => _app.Resume(Target));
        Library = _app.Scenes.Where(s => s.Scene.Supports(Kind)).Select(s => new LibraryItem(this, s)).ToArray();
    }

    public string Target { get; }
    public SceneTargets Kind { get; }
    public string Title => Target == "aio" ? "AIO PAIR" : "5090 PANEL";
    public string Eyebrow => Target == "aio" ? "RYUJIN 360 AIO  ·  TOP + BOTTOM" : "ASTRAL RTX 5090";
    public string Resolution => Target == "aio" ? "2 × 2240 × 1080" : "2240 × 1080";

    /// <summary>Scenes this screen can show, in gallery order.</summary>
    public IEnumerable<SceneInfo> Available => _app.Scenes.Where(s => s.Scene.Supports(Kind));

    public ObservableCollection<EntryModel> Entries { get; } = [];

    /// <summary>The scenes this screen can show, each knowing how often the playlist uses it.</summary>
    public LibraryItem[] Library { get; }

    public string LibraryText => $"{Library.Length} scenes for the {(Target == "aio" ? "AIO pair" : "5090 panel")}";

    public Command Add { get; }
    public Command ShowNow { get; }
    public Command Resume { get; }

    public bool GameAuto
    {
        get => _gameAuto;
        set
        {
            if (Set(ref _gameAuto, value)) Changed();
        }
    }

    public bool GameBeatsPin
    {
        get => _gameBeatsPin;
        set
        {
            if (Set(ref _gameBeatsPin, value)) Changed();
        }
    }

    public string CycleText
    {
        get
        {
            int total = Entries.Where(e => e.Enabled).Sum(e => e.Seconds);
            return total == 0 ? "EMPTY: SHOWS THE MONITOR" : $"CYCLE {EntryModel.Duration(total).ToUpperInvariant()}";
        }
    }

    public bool IsEmpty => Entries.Count == 0;

    // ---------------------------------------------------------------- now showing (from the engine, or simulated)
    public string NowName { get => _nowName; private set => Set(ref _nowName, value); }
    public string NowSource { get => _nowSource; private set => Set(ref _nowSource, value); }
    public string FpsText { get => _fps; private set => Set(ref _fps, value); }
    public bool IsOverride { get => _isOverride; private set => Set(ref _isOverride, value); }

    /// <summary>Switches this screen to <paramref name="entry"/> now and lets the playlist carry on from it.</summary>
    public void Jump(EntryModel entry)
    {
        if (!entry.Enabled) return;
        _app.GoTo(Target, Entries.IndexOf(entry));
    }

    /// <summary>Keeps <paramref name="entry"/>'s scene on this screen, with the playlist off, until resumed.</summary>
    public void Pin(EntryModel entry)
    {
        _pinned = entry;
        _app.Pin(Target, entry.SceneId);
    }

    public void UpdateNow(TargetStatus? status, bool live)
    {
        string id = status?.Scene is { Length: > 0 } s ? s : _app.Live.SceneFor(Target);
        var scene = SceneRegistry.Lookup(id, Kind);
        NowName = (status?.Source == "off" ? "Screens dark" : scene?.Name ?? id).ToUpperInvariant();
        IsOverride = status?.Source == "override";
        NowSource = status?.Source switch
        {
            "override" => status.SecondsLeft > 0 ? $"SHOWN FROM HERE  ·  {Clock(status.SecondsLeft)} LEFT" : "SHOWN FROM HERE  ·  UNTIL RESUMED",
            "game" => "A GAME IS IN FRONT",
            "off" => "PC LOCKED, ASLEEP OR IDLE",
            "playlist" => $"PLAYLIST  ·  NEXT IN {Clock(status.SecondsLeft)}",
            _ => live ? "" : "ENGINE OFFLINE  ·  PLAYLIST PREVIEW",
        };
        FpsText = status != null ? $"{status.Fps:0.0} FPS" : "";
        var list = Entries.Select(e => e.Entry).ToList();
        var (entry, _) = Playlist.At(list, DateTime.Now);
        if (status is { Source: "playlist" } && entry?.Scene != status.Scene)
        {
            // The engine's position can differ from the wall clock after a jump; find the entry it is on.
            entry = list.FirstOrDefault(e => e.Enabled && e.Scene == status.Scene && e.Seconds >= status.SecondsLeft - 0.5) ?? entry;
        }
        bool playlist = status == null || status.Source == "playlist";
        foreach (var e in Entries) e.IsNow = playlist && e.Entry == entry;

        // Pinned = the engine holds a scene until resumed. Mark the row that was pinned, or the first row with that scene.
        var pinned = status is { Source: "override", SecondsLeft: <= 0 }
            ? (_pinned is { } p && Entries.Contains(p) && p.SceneId == status.Scene ? p : Entries.FirstOrDefault(e => e.SceneId == status.Scene))
            : null;
        foreach (var e in Entries) e.IsPinned = e == pinned;
    }

    private static string Clock(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Ceiling(Math.Max(0, seconds)));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }

    // ---------------------------------------------------------------- playlist editing
    public void Load(ScreenSettings s)
    {
        _gameAuto = s.GameAuto;
        _gameBeatsPin = s.GameBeatsPin;
        Entries.Clear();
        foreach (var e in s.Playlist) Entries.Add(new EntryModel(this, e));
        Renumber();
        Raise(nameof(GameAuto));
        Raise(nameof(GameBeatsPin));
    }

    public void AddScene(string id)
    {
        Entries.Add(new EntryModel(this, new PlaylistEntry { Scene = id, Seconds = 30 }));
        Renumber();
        Changed();
    }

    public void Move(EntryModel e, int delta)
    {
        int i = Entries.IndexOf(e), j = i + delta;
        if (i < 0 || j < 0 || j >= Entries.Count) return;
        Entries.Move(i, j);
        Renumber();
        Changed();
    }

    public void Remove(EntryModel e)
    {
        Entries.Remove(e);
        Renumber();
        Changed();
    }

    private void Renumber()
    {
        for (int i = 0; i < Entries.Count; i++) Entries[i].SetPosition(i, Entries.Count);
        foreach (var item in Library) item.Count = Entries.Count(e => e.SceneId == item.Id);
        Raise(nameof(IsEmpty), nameof(CycleText));
    }

    /// <summary>Writes the playlist back into the settings and schedules a save.</summary>
    public void Changed()
    {
        var s = _app.Settings.For(Target);
        s.GameAuto = _gameAuto;
        s.GameBeatsPin = _gameBeatsPin;
        s.Playlist = Entries.Select(e => e.Entry).ToList();
        Raise(nameof(CycleText));
        _app.SettingsChanged();
    }
}

/// <summary>A scene in a screen's library, with how many times that screen's playlist has it.</summary>
public sealed class LibraryItem : Observable
{
    private int _count;

    public LibraryItem(ScreenModel screen, SceneInfo scene)
    {
        Screen = screen;
        Scene = scene;
        Add = new Command(() => screen.AddScene(scene.Id));
        Show = new Command(() => screen.ShowNow.Execute(scene.Id));
    }

    public ScreenModel Screen { get; }
    public SceneInfo Scene { get; }
    public string Id => Scene.Id;
    public string Target => Screen.Target;
    public string Title => Scene.Title;
    public string Description => Scene.Description;
    public bool RequiresGame => Scene.RequiresGame;
    public Command Add { get; }
    public Command Show { get; }

    public int Count
    {
        get => _count;
        set { if (Set(ref _count, value)) Raise(nameof(InPlaylist), nameof(CountText)); }
    }

    public bool InPlaylist => _count > 0;
    public string CountText => _count > 1 ? $"IN PLAYLIST ×{_count}" : "IN PLAYLIST";
}

/// <summary>One row of a playlist.</summary>
public sealed class EntryModel : Observable
{
    private readonly ScreenModel _screen;
    private bool _isNow, _isPinned, _isFirst, _isLast;
    private string _number = "";

    public EntryModel(ScreenModel screen, PlaylistEntry entry)
    {
        _screen = screen;
        Entry = entry;
        Up = new Command(() => _screen.Move(this, -1), _ => !_isFirst);
        Down = new Command(() => _screen.Move(this, 1), _ => !_isLast);
        RemoveMe = new Command(() => _screen.Remove(this));
        Pin = new Command(() => _screen.Pin(this));
        Longer = new Command(() => Seconds += Step(Seconds, up: true));
        Shorter = new Command(() => Seconds -= Step(Seconds, up: false), _ => Seconds > EngineSettings.MinSeconds);
    }

    public PlaylistEntry Entry { get; }
    public void Jump() => _screen.Jump(this);
    public string Target => _screen.Target;
    public string SceneId => Entry.Scene;
    private IScene? Scene => SceneRegistry.Lookup(Entry.Scene, _screen.Kind);
    public string Name => (Scene?.Name ?? $"Unknown scene \"{Entry.Scene}\"").ToUpperInvariant();
    /// <summary>Only set when something's off: the scene is missing, or stands in for an old id.</summary>
    public string Detail => Scene == null ? "Not available on this screen; shows the monitor" : Scene.Id == Entry.Scene ? "" : $"Shows {Scene.Name} (was \"{Entry.Scene}\")";
    public string Number { get => _number; private set => Set(ref _number, value); }

    public Command Up { get; }
    public Command Down { get; }
    public Command RemoveMe { get; }
    public Command Pin { get; }
    public Command Longer { get; }
    public Command Shorter { get; }

    public int Seconds
    {
        get => Entry.Seconds;
        set
        {
            value = Math.Clamp(value, EngineSettings.MinSeconds, EngineSettings.MaxSeconds);
            if (value == Entry.Seconds) return;
            Entry.Seconds = value;
            Raise(nameof(Seconds), nameof(SecondsText));
            _screen.Changed();
        }
    }

    /// <summary>"30 s", "2 min", "1 min 30 s"; typing accepts "90", "90s", "2m", "1:30" or "1h".</summary>
    public string SecondsText
    {
        get => Duration(Entry.Seconds);
        set
        {
            if (ParseDuration(value) is { } s) Seconds = s;
            else Raise(nameof(SecondsText));
        }
    }

    public bool Enabled
    {
        get => Entry.Enabled;
        set
        {
            if (value == Entry.Enabled) return;
            Entry.Enabled = value;
            Raise(nameof(Enabled));
            _screen.Changed();
        }
    }

    /// <summary>The entry the playlist is on right now.</summary>
    public bool IsNow { get => _isNow; set => Set(ref _isNow, value); }
    public bool IsPinned { get => _isPinned; set => Set(ref _isPinned, value); }

    internal void SetPosition(int index, int count)
    {
        Number = (index + 1).ToString("00");
        _isFirst = index == 0;
        _isLast = index == count - 1;
    }

    private static int Step(int s, bool up) => (up ? s : s - 1) switch { < 30 => 5, < 120 => 15, < 600 => 60, < 3600 => 300, _ => 900 };

    public static string Duration(int seconds)
    {
        var t = TimeSpan.FromSeconds(seconds);
        if (seconds < 60) return $"{seconds} s";
        if (t.TotalHours >= 1) return t.Minutes == 0 ? $"{(int)t.TotalHours} h" : $"{(int)t.TotalHours} h {t.Minutes} min";
        return t.Seconds == 0 ? $"{(int)t.TotalMinutes} min" : $"{(int)t.TotalMinutes} min {t.Seconds} s";
    }

    public static int? ParseDuration(string? text)
    {
        text = text?.Trim().ToLowerInvariant().Replace(" ", "");
        if (string.IsNullOrEmpty(text)) return null;
        if (text.Contains(':'))
        {
            var parts = text.Split(':');
            return parts.All(p => int.TryParse(p, out _)) ? parts.Aggregate(0, (acc, p) => acc * 60 + int.Parse(p)) : null;
        }
        int unit = 1;
        if (text.EndsWith("min")) (text, unit) = (text[..^3], 60);
        else if (text.EndsWith('m')) (text, unit) = (text[..^1], 60);
        else if (text.EndsWith('h')) (text, unit) = (text[..^1], 3600);
        else if (text.EndsWith('s')) text = text[..^1];
        return double.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out var v) && v > 0 ? (int)Math.Round(v * unit) : null;
    }
}
