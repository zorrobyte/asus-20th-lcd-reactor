using System.Collections.ObjectModel;
using System.Windows.Media;
using Rog20Monitor;

namespace Rog20Control;

/// <summary>One of <see cref="RgbSettings.Effects"/>, as the effect picker shows it.</summary>
public sealed class RgbEffect(RgbModel rgb, string id, string title, string description, string glyph) : Observable
{
    public string Id { get; } = id;
    public string Title { get; } = title;
    public string Description { get; } = description;
    public string Glyph { get; } = glyph;
    public Command Pick => new(() => rgb.Effect = Id);
    public bool IsSelected => rgb.Effect == Id;
    internal void Refresh() => Raise(nameof(IsSelected));
}

/// <summary>
/// The RGB page: edits <see cref="EngineSettings.Rgb"/> in place and shows the engine's <see cref="RgbStatus"/>.
/// Devices are the union of what OpenRGB reports and the saved overrides, so a device can be dimmed while the
/// engine is away; an override is only written while it differs from the default.
/// </summary>
public sealed class RgbModel : Observable
{
    private readonly AppModel _app;
    private RgbSettings _rgb = new();
    private RgbStatus? _status;
    private string _paintColor = "#E5B544";

    public RgbModel(AppModel app)
    {
        _app = app;
        Effects =
        [
            new(this, "static", "Static", "One colour on every LED.", ""),
            new(this, "breathing", "Breathing", "The colour fades in and out.", ""),
            new(this, "spectrum", "Spectrum", "Every LED cycles through the hues together.", ""),
            new(this, "wave", "Wave", "A rainbow travelling across the rig.", ""),
            new(this, "temperature", "Temperature", "Blends from a cool to a hot colour with a sensor.", ""),
            new(this, "custom", "Custom", "Each LED its own colour, painted below.", ""),
            new(this, "profile", "Profile", "Loads a saved OpenRGB profile and leaves its hardware modes running.", ""),
            new(this, "off", "Off", "All LEDs dark.", ""),
        ];
    }

    public RgbEffect[] Effects { get; }
    public ObservableCollection<RgbDeviceModel> Devices { get; } = [];

    /// <summary>Raised when LED colours may have changed (a paint, a fill, the master colour), for the painters.</summary>
    public event Action? LedsChanged;

    public bool Enabled
    {
        get => _rgb.Enabled;
        set
        {
            if (value == _rgb.Enabled) return;
            _rgb.Enabled = value;
            Changed();
            Raise(nameof(Enabled));
            RaiseState();
        }
    }

    /// <summary>The OpenRGB SDK server the engine talks to.</summary>
    public string Host
    {
        get => _rgb.Host;
        set
        {
            value = value.Trim();
            if (value.Length > 0 && value != _rgb.Host)
            {
                _rgb.Host = value;
                Changed();
                RaiseState();
            }
            Raise(nameof(Host));
        }
    }

    public string PortText
    {
        get => _rgb.Port.ToString();
        set
        {
            if (int.TryParse(value, out int port) && port is > 0 and < 65536 && port != _rgb.Port)
            {
                _rgb.Port = port;
                Changed();
                RaiseState();
            }
            Raise(nameof(PortText));
        }
    }

    public string Effect
    {
        get => _rgb.Effect;
        set
        {
            if (value == _rgb.Effect || !RgbSettings.Effects.Contains(value)) return;
            _rgb.Effect = value;
            Changed();
            RaiseEffect();
            RaiseState();
        }
    }

    // Which option groups the effect uses.
    public bool UsesColor => Effect is "static" or "breathing" or "temperature" or "custom";
    public bool UsesColor2 => Effect == "temperature";
    public bool UsesSpeed => Effect is "breathing" or "spectrum" or "wave";
    public bool UsesTemp => Effect == "temperature";
    public bool UsesProfile => Effect == "profile";
    public bool UsesBrightness => Effect is not ("off" or "profile");
    public bool UsesCustom => Effect == "custom";
    public bool IsOff => Effect == "off";
    public string ColorLabel => Effect switch { "temperature" => "HOT", "custom" => "UNPAINTED LEDS", _ => "COLOUR" };
    public string ColorHint => Effect switch
    {
        "temperature" => $"At {FansModel.Num(_rgb.TempHigh)} °C and above",
        "custom" => "LEDs you haven't painted",
        _ => "",
    };
    public string Color2Hint => $"At {FansModel.Num(_rgb.TempLow)} °C and below";

    private void RaiseEffect()
    {
        foreach (var e in Effects) e.Refresh();
        Raise(nameof(Effect), nameof(UsesColor), nameof(UsesColor2), nameof(UsesSpeed), nameof(UsesTemp), nameof(UsesProfile),
            nameof(UsesBrightness), nameof(UsesCustom), nameof(IsOff), nameof(ColorLabel), nameof(ColorHint), nameof(Color2Hint));
    }

    public string Color
    {
        get => _rgb.Color;
        set
        {
            SetColor(value, c => _rgb.Color = c, nameof(Color));
            LedsChanged?.Invoke(); // unpainted LEDs show the master colour
        }
    }

    public string Color2 { get => _rgb.Color2; set => SetColor(value, c => _rgb.Color2 = c, nameof(Color2)); }

    private void SetColor(string value, Action<string> set, string name)
    {
        if (ColorPicker.ParseHex(value) is { } c)
        {
            set(ColorPicker.Hex(c));
            Changed();
        }
        Raise(name);
    }

    public int Brightness
    {
        get => _rgb.Brightness;
        set
        {
            if (value == _rgb.Brightness) return;
            _rgb.Brightness = Math.Clamp(value, 0, 100);
            Changed();
            Raise(nameof(Brightness));
        }
    }

    /// <summary>The speed slider is logarithmic (-1..1 = 0.1×..10×), so 1× sits in the middle.</summary>
    public double SpeedPosition
    {
        get => Math.Log10(_rgb.Speed);
        set
        {
            double speed = Math.Round(Math.Pow(10, value), value < 0 ? 2 : 1);
            if (Math.Abs(speed - _rgb.Speed) < 1e-9) return;
            _rgb.Speed = Math.Clamp(speed, 0.1, 10);
            Changed();
            Raise(nameof(SpeedPosition), nameof(SpeedText));
        }
    }

    public string SpeedText => $"{_rgb.Speed:0.0#}×";

    public string Profile
    {
        get => _rgb.Profile;
        set
        {
            value = value.Trim();
            if (value.Length > 0 && value != _rgb.Profile)
            {
                _rgb.Profile = value;
                Changed();
            }
            Raise(nameof(Profile));
        }
    }

    public string[] Profiles => _status?.Profiles ?? [];
    public bool HasProfiles => Profiles.Length > 0;

    public string TempSensor
    {
        get => _rgb.TempSensor;
        set
        {
            value = value.Trim();
            if (value.Length > 0 && value != _rgb.TempSensor)
            {
                _rgb.TempSensor = value;
                Changed();
            }
            Raise(nameof(TempSensor));
        }
    }

    public string TempLowText { get => FansModel.Num(_rgb.TempLow); set => EditTemp(value, v => _rgb.TempLow = v, nameof(TempLowText)); }
    public string TempHighText { get => FansModel.Num(_rgb.TempHigh); set => EditTemp(value, v => _rgb.TempHigh = v, nameof(TempHighText)); }

    private void EditTemp(string text, Action<double> set, string name)
    {
        if (FansModel.Parse(text) is { } v)
        {
            set(Math.Clamp(v, 0, 120));
            Changed();
        }
        Raise(name, nameof(ColorHint), nameof(Color2Hint));
    }

    /// <summary>The LED painter's brush (not saved: it's a tool, not a setting).</summary>
    public string PaintColor
    {
        get => _paintColor;
        set
        {
            if (ColorPicker.ParseHex(value) is { } c) _paintColor = ColorPicker.Hex(c);
            Raise(nameof(PaintColor));
        }
    }

    // ---------------------------------------------------------------- state
    public bool HasStatus => _status != null;
    public bool Connected => _status?.Connected == true;
    public bool HasError => !string.IsNullOrEmpty(_status?.Error);
    public string? Error => _status?.Error;
    public bool HasDevices => Devices.Count > 0;

    public string EmptyText =>
        !_app.IsRunning ? "The engine isn't connected, so OpenRGB's devices can't be listed. Edits are still saved and apply when it starts."
        : _status == null ? "This engine build has no RGB control yet. The settings here are saved and wait for an engine that has it."
        : "";
    public bool HasEmptyText => EmptyText.Length > 0;

    public string StateText =>
        _status == null ? (_rgb.Enabled ? "WAITING FOR THE ENGINE" : "OFF")
        : !_rgb.Enabled ? "OFF"
        : _status.Connected ? $"RUNNING {(_status.Effect is { Length: > 0 } e ? e : _rgb.Effect).ToUpperInvariant()}"
        : "NOT CONNECTED TO OPENRGB";

    public string ConnectionText =>
        _status == null ? "No status from the engine."
        : _status.Connected ? $"OpenRGB SDK server at {_rgb.Host}:{_rgb.Port}  ·  {_status.Devices.Count} device{(_status.Devices.Count == 1 ? "" : "s")}"
        : $"Not connected to {_rgb.Host}:{_rgb.Port}. Is the OpenRGB service running with its SDK server on?";

    public string DevicesText => _status is { Connected: true }
        ? "From OpenRGB. Brightness scales the engine effect. A hardware mode runs on the device itself and survives sleep."
        : "Saved device settings. OpenRGB's full list shows while the engine is connected to it.";

    /// <summary>The Live page's tile.</summary>
    public string Summary =>
        !_rgb.Enabled ? "OFF" : _status == null ? "WAITING" : !_status.Connected ? "NO OPENRGB"
        : (Effects.FirstOrDefault(e => e.Id == _rgb.Effect)?.Title ?? _rgb.Effect).ToUpperInvariant();

    public string SummaryDetail =>
        !_rgb.Enabled ? "Lighting is left as it is"
        : _status == null ? "Starts with the engine"
        : !_status.Connected ? $"Can't reach {_rgb.Host}:{_rgb.Port}"
        : $"{_status.Devices.Count} device{(_status.Devices.Count == 1 ? "" : "s")}";

    /// <summary>Under the server fields in Settings: whether the engine reaches it.</summary>
    public string ServerText =>
        !_rgb.Enabled || _status == null ? ""
        : _status.Connected ? $"Connected: {_status.Devices.Count} device{(_status.Devices.Count == 1 ? "" : "s")}."
        : "Not connected. Is the OpenRGB service running with its SDK server on?";

    private void RaiseState() => Raise(nameof(Summary), nameof(SummaryDetail), nameof(ServerText), nameof(HasStatus), nameof(Connected), nameof(HasError), nameof(Error), nameof(EmptyText),
        nameof(HasEmptyText), nameof(StateText), nameof(ConnectionText), nameof(DevicesText), nameof(Profiles), nameof(HasProfiles),
        nameof(HasDevices));

    // ---------------------------------------------------------------- load / status
    public void Load(RgbSettings rgb)
    {
        _rgb = rgb;
        _paintColor = rgb.Color;
        Devices.Clear();
        SyncDevices();
        RaiseEffect();
        Raise(nameof(Enabled), nameof(Color), nameof(Color2), nameof(Brightness), nameof(SpeedPosition), nameof(SpeedText),
            nameof(Profile), nameof(TempSensor), nameof(TempLowText), nameof(TempHighText), nameof(PaintColor), nameof(Host), nameof(PortText));
        RaiseState();
        LedsChanged?.Invoke();
    }

    public void UpdateStatus(RgbStatus? status)
    {
        _status = status;
        SyncDevices();
        RaiseState();
    }

    /// <summary>Adds and removes rows only when the set of devices changes, so a slider being dragged survives a status tick.</summary>
    private void SyncDevices()
    {
        var live = _status?.Devices ?? [];
        var names = live.Select(d => d.Name).Concat(_rgb.Devices.Select(d => d.Name)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        // RAM first: it's much brighter than everything else, so its slider is the one most often wanted.
        names = names.OrderBy(n => live.FirstOrDefault(d => Same(d.Name, n))?.Type == "DRAM" ? 0 : 1).ThenBy(names.IndexOf).ToList();
        if (!names.SequenceEqual(Devices.Select(d => d.Name), StringComparer.OrdinalIgnoreCase))
        {
            Devices.Clear();
            foreach (var n in names) Devices.Add(new RgbDeviceModel(this, n));
        }
        foreach (var d in Devices) d.Update(live.FirstOrDefault(s => Same(s.Name, d.Name)));
        Raise(nameof(HasDevices));
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>A copy of the device's settings (the defaults when it has no override), to edit and hand back to <see cref="SetDevice"/>.</summary>
    public RgbDevice For(string name)
    {
        var d = _rgb.For(name);
        return new RgbDevice
        {
            Name = name, Enabled = d.Enabled, Brightness = d.Brightness, Mode = d.Mode, ModeColor = d.ModeColor,
            ModeSpeed = d.ModeSpeed, ModeBrightness = d.ModeBrightness, Leds = [.. d.Leds],
        };
    }

    public void SetDevice(RgbDevice device)
    {
        SetOverride(_rgb, device);
        Changed();
    }

    /// <summary>
    /// Writes a device override, or removes it when the device is back to the default: on, 100 %, following the
    /// engine effect, nothing painted. The mode's colour, speed and brightness only mean something with a mode.
    /// </summary>
    public static void SetOverride(RgbSettings rgb, RgbDevice device)
    {
        rgb.Devices.RemoveAll(d => Same(d.Name, device.Name));
        if (string.IsNullOrWhiteSpace(device.Mode)) (device.Mode, device.ModeColor, device.ModeSpeed, device.ModeBrightness) = (null, null, null, null);
        device.Brightness = Math.Clamp(device.Brightness, 0, 100);
        if (!device.Enabled || device.Brightness != 100 || device.Mode != null || device.Leds.Count > 0) rgb.Devices.Add(device);
    }

    internal void RaiseLeds() => LedsChanged?.Invoke();

    public void Changed() => _app.SettingsChanged();
}

/// <summary>A run of a device's LEDs, as OpenRGB groups them (a fan, a stick of RAM, the keyboard's keys).</summary>
public sealed record LedZone(RgbDeviceModel Device, string Name, int Start, int Count)
{
    public string Title => Name.ToUpperInvariant();
    public string CountText => $"{Count} LED{(Count == 1 ? "" : "s")}";
    public Command Fill => new(() => Device.Paint(Enumerable.Range(Start, Count)));
}

/// <summary>One OpenRGB device: what it is, what it shows now, and its override.</summary>
public sealed class RgbDeviceModel(RgbModel rgb, string name) : Observable
{
    private RgbDeviceStatus? _status;
    private bool _isPainting;

    public string Name { get; } = name;
    public RgbModel Rgb => rgb;
    public bool IsLive => _status != null;
    public string Type => _status?.Type is { Length: > 0 } t ? t.ToUpperInvariant() : "SAVED";
    public string Detail => _status == null ? "Not reported by OpenRGB right now"
        : $"{_status.Leds} LED{(_status.Leds == 1 ? "" : "s")}" + (_status.Zones.Length > 0 ? $"  ·  {string.Join(", ", _status.Zones)}" : "");

    /// <summary>The device's current colours as a strip.</summary>
    public Brush Sample { get; private set; } = Brushes.Transparent;
    public bool HasSample { get; private set; }

    private RgbDevice D => rgb.For(Name);

    private void Edit(Action<RgbDevice> change, params string[] names)
    {
        var d = D;
        change(d);
        rgb.SetDevice(d);
        Raise(names);
    }

    public bool Enabled { get => D.Enabled; set { if (value != Enabled) Edit(d => d.Enabled = value, nameof(Enabled)); } }

    /// <summary>Scales the engine effect; a hardware mode has its own brightness.</summary>
    public int Brightness { get => D.Brightness; set { if (value != Brightness) Edit(d => d.Brightness = value, nameof(Brightness)); } }

    // ---------------------------------------------------------------- hardware mode
    /// <summary>The OpenRGB modes the device offers, plus a saved one it doesn't report right now.</summary>
    public string[] Modes => (_status?.Modes ?? []).Concat(D.Mode is { } m ? [m] : []).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    public bool HasModes => Modes.Length > 0;
    public bool UsesMode => D.Mode != null;
    public bool UsesEffect => D.Mode == null;
    public string ModeText => D.Mode ?? "Engine effect";

    public void PickMode(string? mode) => Edit(d =>
    {
        d.Mode = mode;
        if (mode != null) d.ModeColor ??= rgb.Color;
    }, ModeNames);

    public string ModeColor
    {
        get => D.ModeColor ?? rgb.Color;
        set => Edit(d => d.ModeColor = ColorPicker.ParseHex(value) is { } c ? ColorPicker.Hex(c) : d.ModeColor, nameof(ModeColor));
    }

    /// <summary>The hardware mode's speed and brightness, 0-100 (the engine maps them onto the mode's own range); unset = the device's default.</summary>
    public int ModeSpeed { get => D.ModeSpeed ?? 50; set => Edit(d => d.ModeSpeed = value, nameof(ModeSpeed), nameof(ModeSpeedText), nameof(HasModeTuning)); }
    public int ModeBrightness { get => D.ModeBrightness ?? 100; set => Edit(d => d.ModeBrightness = value, nameof(ModeBrightness), nameof(ModeBrightnessText), nameof(HasModeTuning)); }
    public string ModeSpeedText => D.ModeSpeed is { } v ? $"{v} %" : "default";
    public string ModeBrightnessText => D.ModeBrightness is { } v ? $"{v} %" : "default";
    public bool HasModeTuning => D.ModeSpeed != null || D.ModeBrightness != null;
    public Command ResetModeTuning => new(() => Edit(d => (d.ModeSpeed, d.ModeBrightness) = (null, null), ModeNames));

    private static readonly string[] ModeNames = [nameof(UsesMode), nameof(UsesEffect), nameof(ModeText), nameof(ModeColor), nameof(ModeSpeed),
        nameof(ModeBrightness), nameof(ModeSpeedText), nameof(ModeBrightnessText), nameof(HasModeTuning), nameof(Modes), nameof(HasModes)];

    // ---------------------------------------------------------------- LEDs (the custom effect)
    /// <summary>OpenRGB's LED count, or as many as are painted while the device isn't reported.</summary>
    public int LedCount => _status?.Leds ?? D.Leds.Count;
    public bool HasLeds => LedCount > 0;
    public List<LedZone> Zones { get; private set; } = [];

    /// <summary>The device's painter is open in its row (it can always be painted, whatever the effect).</summary>
    public bool IsPainting { get => _isPainting; set => Set(ref _isPainting, value); }
    public Command TogglePainter => new(() => IsPainting = !IsPainting);
    public Command FillAll => new(() => Paint(Enumerable.Range(0, LedCount)));
    public Command ClearLeds => new(() => { Edit(d => d.Leds = [], nameof(PaintedText)); rgb.RaiseLeds(); });
    public string PaintedText => D.Leds.Count == 0 ? "Nothing painted: shows the master colour" : $"{D.Leds.Count} of {LedCount} LEDs painted";

    public string LedName(int i) => _status?.LedNames is { } n && i < n.Length && n[i].Length > 0 ? n[i] : $"LED {i + 1}";

    public Color ColorAt(int i, IReadOnlyList<string> leds) =>
        (i < leds.Count ? ColorPicker.ParseHex(leds[i]) : null) ?? ColorPicker.ParseHex(rgb.Color) ?? Colors.Black;

    /// <summary>The saved colours, for a painter's redraw (one copy per frame, not per LED).</summary>
    public IReadOnlyList<string> Leds => rgb.For(Name).Leds;

    /// <summary>Paints LEDs with the brush colour. Gaps before them are filled with the master colour, which is what they showed.</summary>
    public void Paint(IEnumerable<int> indices) => Paint(indices, rgb.PaintColor);

    public void Paint(IEnumerable<int> indices, string hex)
    {
        Edit(d =>
        {
            foreach (int i in indices)
            {
                if (i < 0 || i >= Math.Max(LedCount, 1)) continue;
                while (d.Leds.Count <= i) d.Leds.Add(rgb.Color);
                d.Leds[i] = hex;
            }
        }, nameof(PaintedText));
        rgb.RaiseLeds();
    }

    public void Update(RgbDeviceStatus? s)
    {
        bool zonesChanged = Zones.Count == 0 || s?.Leds != _status?.Leds || !(s?.ZoneSizes ?? []).SequenceEqual(_status?.ZoneSizes ?? []);
        _status = s;
        var colors = (s?.Sample ?? []).Select(ColorPicker.ParseHex).OfType<Color>().ToArray();
        HasSample = colors.Length > 0;
        if (colors.Length == 1) Sample = new SolidColorBrush(colors[0]);
        else if (colors.Length > 1)
        {
            // Hard stops: each sampled LED gets its own segment, like the strip it came from.
            var stops = new GradientStopCollection();
            for (int i = 0; i < colors.Length; i++)
            {
                stops.Add(new GradientStop(colors[i], i / (double)colors.Length));
                stops.Add(new GradientStop(colors[i], (i + 1) / (double)colors.Length));
            }
            Sample = new LinearGradientBrush(stops, 0);
        }
        Sample.Freeze();
        if (zonesChanged) Zones = BuildZones();
        Raise(nameof(IsLive), nameof(Type), nameof(Detail), nameof(Sample), nameof(HasSample), nameof(Modes), nameof(HasModes),
            nameof(LedCount), nameof(HasLeds), nameof(PaintedText));
        if (zonesChanged) Raise(nameof(Zones));
    }

    /// <summary>OpenRGB's zones when their sizes add up; one run of every LED otherwise.</summary>
    private List<LedZone> BuildZones()
    {
        int count = LedCount;
        if (count == 0) return [];
        var sizes = _status?.ZoneSizes ?? [];
        var names = _status?.Zones ?? [];
        if (sizes.Length == 0 || sizes.Any(z => z < 0) || sizes.Sum() != count) return [new LedZone(this, "All LEDs", 0, count)];
        var zones = new List<LedZone>();
        for (int i = 0, start = 0; i < sizes.Length; start += sizes[i], i++)
            if (sizes[i] > 0) zones.Add(new LedZone(this, i < names.Length && names[i].Length > 0 ? names[i] : $"Zone {i + 1}", start, sizes[i]));
        return zones;
    }
}
