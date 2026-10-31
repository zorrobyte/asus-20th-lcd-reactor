using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using Rog20Monitor;

namespace Rog20Control;

/// <summary>
/// The FANS page: edits <see cref="EngineSettings.Fans"/> in place (the wrappers hold the settings' own objects)
/// and shows the engine's <see cref="FanStatus"/>. Live values are matched onto the rows, never rebuilt, so a
/// field being typed in keeps its focus while the status ticks.
/// </summary>
public sealed class FansModel : Observable
{
    private readonly AppModel _app;
    private FanSettings _fans = new();
    private FanStatus? _status;
    private FanCurveModel? _selected;

    public FansModel(AppModel app)
    {
        _app = app;
        AddCurve = new Command(DoAddCurve);
        ResetToRig = new Command(DoResetToRig);
    }

    public ObservableCollection<FanChannelModel> Channels { get; } = [];
    public ObservableCollection<FanCurveModel> Curves { get; } = [];
    public Command AddCurve { get; }
    public Command ResetToRig { get; }

    public bool Enabled
    {
        get => _fans.Enabled;
        set
        {
            if (value == _fans.Enabled) return;
            _fans.Enabled = value;
            Changed();
            Raise(nameof(Enabled));
            RaiseState();
        }
    }

    public FanCurveModel? Selected
    {
        get => _selected;
        set
        {
            if (!Set(ref _selected, value)) return;
            foreach (var c in Curves) c.IsSelected = c == value;
            Raise(nameof(HasSelected));
        }
    }

    public bool HasSelected => _selected != null;
    public bool HasChannels => Channels.Count > 0;
    public bool HasCurves => Curves.Count > 0;

    // ---------------------------------------------------------------- state banner
    /// <summary>The engine reports fan status (it is connected and has the feature).</summary>
    public bool HasStatus => _status != null;
    public bool Active => _status?.Active == true;
    public string? Error => _status?.Error;
    public bool HasError => !string.IsNullOrEmpty(_status?.Error);
    /// <summary>Fan control runs, but a curve's sensor is missing or failed (see FanStatus.Warning).</summary>
    public string? Warning => _status?.Warning;
    public bool HasWarning => !string.IsNullOrEmpty(_status?.Warning);

    /// <summary>Why there are no live values, or empty when there are.</summary>
    public string EmptyText =>
        !_app.IsRunning ? "The engine isn't connected, so there are no live readings. Edits are still saved and apply when it starts."
        : _status == null ? "This engine build has no fan control yet. The curves here are saved and wait for an engine that has it."
        : "";
    public bool HasEmptyText => EmptyText.Length > 0;

    public string StateText =>
        _status == null ? (_fans.Enabled ? "WAITING FOR THE ENGINE" : "OFF")
        : _status.Active ? "DRIVING THE FANS"
        : _fans.Enabled ? "NOT DRIVING" : "OFF";

    /// <summary>The Live page's tile.</summary>
    public string Summary =>
        !_fans.Enabled ? "OFF" : _status == null ? "WAITING" : HasError ? "PROBLEM" : _status.Active ? "ON" : "WAITING";

    public string SummaryDetail =>
        !_fans.Enabled ? "The BIOS runs the fans"
        : _status == null ? "Starts with the engine"
        : HasError ? Error!
        : $"{Channels.Count} fans on curves";

    private void RaiseState() => Raise(nameof(HasStatus), nameof(Active), nameof(Error), nameof(HasError), nameof(Warning), nameof(HasWarning), nameof(EmptyText),
        nameof(HasEmptyText), nameof(StateText), nameof(Summary), nameof(SummaryDetail));

    // ---------------------------------------------------------------- load / status
    public void Load(FanSettings fans)
    {
        _fans = fans;
        string? keep = _selected?.Name;
        Curves.Clear();
        foreach (var c in fans.Curves) Curves.Add(new FanCurveModel(this, c));
        Channels.Clear();
        foreach (var ch in fans.Channels) Channels.Add(new FanChannelModel(this, ch));
        Selected = Curves.FirstOrDefault(c => c.Name == keep) ?? Curves.FirstOrDefault();
        ApplyStatus();
        Raise(nameof(Enabled), nameof(HasChannels), nameof(HasCurves));
        RaiseState();
    }

    public void UpdateStatus(FanStatus? status)
    {
        _status = status;
        ApplyStatus();
        RaiseState();
    }

    private void ApplyStatus()
    {
        foreach (var ch in Channels)
            ch.Update(_status?.Channels.FirstOrDefault(s => s.Control == ch.Control) ?? _status?.Channels.FirstOrDefault(s => s.Name == ch.Name));
        foreach (var c in Curves) c.Update(_status?.Curves.FirstOrDefault(s => s.Name == c.Name));
    }

    // ---------------------------------------------------------------- editing
    /// <summary>Schedules a save through the app's debounced writer.</summary>
    public void Changed() => _app.SettingsChanged();

    public IEnumerable<string> CurveNames => Curves.Select(c => c.Name);

    private void DoAddCurve()
    {
        string name = "New curve";
        for (int i = 2; Curves.Any(c => c.Name == name); i++) name = $"New curve {i}";
        var curve = new FanCurve
        {
            Name = name, Sensor = Selected?.Sensor ?? "/amdcpu/0/temperature/2",
            Points = [new(40, 20), new(60, 40), new(75, 70), new(85, 100)],
        };
        _fans.Curves.Add(curve);
        var model = new FanCurveModel(this, curve);
        Curves.Add(model);
        Selected = model;
        CurvesChanged();
        Changed();
    }

    public void RemoveCurve(FanCurveModel curve)
    {
        if (MessageBox.Show($"Delete the curve \"{curve.Name}\"? Channels that use it stop following it.", "Rog20 Control",
                MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        int i = Curves.IndexOf(curve);
        _fans.Curves.Remove(curve.Curve);
        Curves.Remove(curve);
        foreach (var ch in _fans.Channels) ch.Curves.RemoveAll(n => n == curve.Name);
        if (Selected == curve) Selected = Curves.Count == 0 ? null : Curves[Math.Clamp(i, 0, Curves.Count - 1)];
        CurvesChanged();
        Changed();
    }

    /// <summary>Renames a curve and the channels' references to it; false if the name is empty or taken.</summary>
    public bool Rename(FanCurveModel curve, string name)
    {
        name = name.Trim();
        if (name.Length == 0 || Curves.Any(c => c != curve && c.Name == name)) return false;
        foreach (var ch in _fans.Channels)
            for (int i = 0; i < ch.Curves.Count; i++)
                if (ch.Curves[i] == curve.Name) ch.Curves[i] = name;
        curve.Curve.Name = name;
        CurvesChanged();
        Changed();
        return true;
    }

    /// <summary>The set of curves changed: the channels' pickers follow.</summary>
    private void CurvesChanged()
    {
        foreach (var ch in Channels) ch.RebuildToggles();
        ApplyStatus();
        Raise(nameof(HasCurves));
    }

    private void DoResetToRig()
    {
        if (MessageBox.Show("Replace every curve and channel with this rig's tuning? Your edits here are lost.",
                "Rog20 Control", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        var rig = FanSettings.Rig();
        rig.Enabled = _fans.Enabled; // a reset restores the tuning, it doesn't hand the fans to or from the engine
        _app.Settings.Fans = rig;
        Load(rig);
        Changed();
    }

    // ---------------------------------------------------------------- formatting
    public static string Pct(float v) => float.IsNaN(v) ? "—" : $"{v:0} %";
    public static string Num(double v) => v.ToString("0.#", CultureInfo.InvariantCulture);

    /// <summary>Accepts "35", "35.5", "35,5" and "35 %".</summary>
    public static double? Parse(string? text)
    {
        text = text?.Replace("%", "").Replace("°C", "").Replace("°", "").Replace("s", "").Trim().Replace(',', '.');
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && !double.IsNaN(v) ? v : null;
    }
}

/// <summary>A fan header (or the 5090's fans) with its live readings and its editor.</summary>
public sealed class FanChannelModel : Observable
{
    private readonly FansModel _fans;
    private FanChannelStatus? _status;
    private bool _isExpanded;

    public FanChannelModel(FansModel fans, FanChannel channel)
    {
        _fans = fans;
        Channel = channel;
        Toggle = new Command(() => IsExpanded = !IsExpanded);
        RebuildToggles();
    }

    public FanChannel Channel { get; }
    public string Name => Channel.Name;
    public string Control => Channel.Control;
    public Command Toggle { get; }
    public ObservableCollection<CurveToggle> CurveToggles { get; } = [];

    public bool IsExpanded { get => _isExpanded; set => Set(ref _isExpanded, value); }

    public string CurvesText => Channel.Curves.Count == 0 ? "No curves: runs at full speed" : string.Join("  ·  ", Channel.Curves);

    // Live
    public string TargetText => FansModel.Pct(_status?.Target ?? float.NaN);
    public string DutyText => FansModel.Pct(_status?.Duty ?? float.NaN);
    public string ReportedText => FansModel.Pct(_status?.Reported ?? float.NaN);
    public string RpmText => _status is { } s && !float.IsNaN(s.Rpm) ? $"{s.Rpm:0}" : "—";

    /// <summary>0-1 for the duty bar.</summary>
    public double DutyFraction => _status is { } s && !float.IsNaN(s.Duty) ? Math.Clamp(s.Duty / 100, 0, 1) : 0;

    public void Update(FanChannelStatus? s)
    {
        _status = s;
        Raise(nameof(TargetText), nameof(DutyText), nameof(ReportedText), nameof(RpmText), nameof(DutyFraction));
    }

    // Editor
    public string MinText { get => FansModel.Num(Channel.MinPercent); set => Edit(value, 0, 100, v => Channel.MinPercent = v, nameof(MinText)); }
    public string StartText { get => FansModel.Num(Channel.StartPercent); set => Edit(value, 0, 100, v => Channel.StartPercent = v, nameof(StartText)); }
    public string StopText { get => FansModel.Num(Channel.StopPercent); set => Edit(value, 0, 100, v => Channel.StopPercent = v, nameof(StopText)); }
    public string StepUpText { get => FansModel.Num(Channel.StepUp); set => Edit(value, 1, 100, v => Channel.StepUp = v, nameof(StepUpText)); }
    public string StepDownText { get => FansModel.Num(Channel.StepDown); set => Edit(value, 1, 100, v => Channel.StepDown = v, nameof(StepDownText)); }

    private void Edit(string text, double min, double max, Action<double> set, string name)
    {
        if (FansModel.Parse(text) is { } v)
        {
            set(Math.Clamp(v, min, max));
            _fans.Changed();
        }
        Raise(name); // shows the clamped value, or puts back the old one after a typo
    }

    /// <summary>One chip per curve; on = this channel takes that curve into its maximum.</summary>
    public void RebuildToggles()
    {
        CurveToggles.Clear();
        foreach (var name in _fans.CurveNames) CurveToggles.Add(new CurveToggle(this, name, Channel.Curves.Contains(name)));
        // References to curves that no longer exist (hand-edited JSON) show too, so they can be switched off.
        foreach (var name in Channel.Curves.Where(n => !_fans.CurveNames.Contains(n)).ToArray())
            CurveToggles.Add(new CurveToggle(this, name, true) { Missing = true });
        Raise(nameof(CurvesText));
    }

    internal void SetCurve(string name, bool on)
    {
        Channel.Curves.RemoveAll(n => n == name);
        if (on)
        {
            // Keep the curve order of the list, so the JSON reads the same way the page does.
            var order = _fans.CurveNames.ToList();
            Channel.Curves.Add(name);
            Channel.Curves.Sort((a, b) => Index(order, a).CompareTo(Index(order, b)));
        }
        Raise(nameof(CurvesText));
        _fans.Changed();
    }

    private static int Index(List<string> order, string name) => order.IndexOf(name) is var i and >= 0 ? i : int.MaxValue;
}

public sealed class CurveToggle(FanChannelModel channel, string name, bool on) : Observable
{
    private bool _on = on;
    public string Name { get; } = name;

    /// <summary>Referenced by the channel but not defined.</summary>
    public bool Missing { get; init; }

    public bool IsOn
    {
        get => _on;
        set
        {
            if (Set(ref _on, value)) channel.SetCurve(Name, value);
        }
    }
}

/// <summary>A curve with its points, live reading and editor fields.</summary>
public sealed class FanCurveModel : Observable
{
    private readonly FansModel _fans;
    private FanCurveStatus? _status;
    private bool _isSelected;

    public FanCurveModel(FansModel fans, FanCurve curve)
    {
        _fans = fans;
        Curve = curve;
        foreach (var p in curve.Points) Points.Add(new CurvePointModel(this, p));
        Select = new Command(() => _fans.Selected = this);
        RemoveMe = new Command(() => _fans.RemoveCurve(this));
    }

    public FanCurve Curve { get; }
    public ObservableCollection<CurvePointModel> Points { get; } = [];
    public Command Select { get; }
    public Command RemoveMe { get; }

    /// <summary>Raised when the chart needs a repaint: points moved, or a new live reading.</summary>
    public event Action? Redraw;

    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }

    public string Name
    {
        get => Curve.Name;
        set
        {
            if (value != Curve.Name) _fans.Rename(this, value);
            Raise(nameof(Name));
        }
    }

    public string Sensor
    {
        get => Curve.Sensor;
        set
        {
            value = value.Trim();
            if (value.Length > 0 && value != Curve.Sensor)
            {
                Curve.Sensor = value;
                _fans.Changed();
            }
            Raise(nameof(Sensor), nameof(SensorShort));
        }
    }

    /// <summary>The sensor's kind, for the curve list: CPU, GPU, NVME 4; RAM ×4 or NVME 2+3 for the hottest of a list.</summary>
    public string SensorShort
    {
        get
        {
            var ids = Curve.Sensor.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            var kinds = ids.Select(Kind).Distinct().ToList();
            if (ids.Length <= 1) return kinds.FirstOrDefault() ?? "NO SENSOR";
            if (kinds.All(k => k.StartsWith("NVME "))) return "NVME " + string.Join("+", kinds.Select(k => k[5..]));
            return kinds.Count == 1 ? $"{kinds[0]} ×{ids.Length}" : $"MAX OF {ids.Length}";
        }
    }

    private static string Kind(string id) => id.Split('/', StringSplitOptions.RemoveEmptyEntries) switch
    {
        ["amdcpu" or "intelcpu", ..] => "CPU",
        ["gpu-nvidia" or "gpu-amd" or "gpu-intel", ..] => "GPU",
        ["nvme", var n, ..] when n.StartsWith("sn:", StringComparison.OrdinalIgnoreCase) => $"NVME …{(n.Length > 7 ? n[^4..] : n[3..])}",
        ["nvme", var n, ..] when n.StartsWith("slot:", StringComparison.OrdinalIgnoreCase) => "NVME SLOT",
        ["nvme", var n, ..] => $"NVME {n}",
        ["memory", "dimm", ..] => "RAM",
        [var kind, ..] => kind.ToUpperInvariant(),
        _ => "NO SENSOR",
    };

    public string HysteresisText { get => FansModel.Num(Curve.HysteresisDown); set => Edit(value, 0, 30, v => Curve.HysteresisDown = v, nameof(HysteresisText)); }
    public string ResponseUpText { get => FansModel.Num(Curve.ResponseUp); set => Edit(value, 0, 600, v => Curve.ResponseUp = v, nameof(ResponseUpText)); }
    public string ResponseDownText { get => FansModel.Num(Curve.ResponseDown); set => Edit(value, 0, 600, v => Curve.ResponseDown = v, nameof(ResponseDownText)); }

    private void Edit(string text, double min, double max, Action<double> set, string name)
    {
        if (FansModel.Parse(text) is { } v)
        {
            set(Math.Clamp(v, min, max));
            _fans.Changed();
        }
        Raise(name);
    }

    // ---------------------------------------------------------------- live
    public float Temp => _status?.Temp ?? float.NaN;
    public float Used => _status?.Used ?? float.NaN;
    public float Output => _status?.Output ?? float.NaN;
    public bool HasLive => _status != null && !float.IsNaN(_status.Temp);
    public string TempText => float.IsNaN(Temp) ? "—" : $"{Temp:0.0} °C";
    public string OutputText => FansModel.Pct(Output);
    public string LiveText => _status?.Health switch
    {
        "missing" => "no such sensor: left out",
        "failed" => "sensor stopped: full speed",
        "held" => $"{TempText} (held)  →  {OutputText}",
        _ => HasLive ? $"{TempText}  →  {OutputText}" : "no reading",
    };

    public void Update(FanCurveStatus? s)
    {
        _status = s;
        Raise(nameof(Temp), nameof(Used), nameof(Output), nameof(HasLive), nameof(TempText), nameof(OutputText), nameof(LiveText));
        Redraw?.Invoke();
    }

    // ---------------------------------------------------------------- points
    /// <summary>Adds a point (from the chart or the table) and keeps the list sorted by temperature.</summary>
    public CurvePointModel AddPoint(double t, double p)
    {
        var point = new CurvePoint(Math.Round(t), Math.Clamp(Math.Round(p), 0, 100));
        int i = Curve.Points.FindIndex(q => q.T > point.T);
        if (i < 0) i = Curve.Points.Count;
        Curve.Points.Insert(i, point);
        var model = new CurvePointModel(this, point);
        Points.Insert(i, model);
        PointsChanged();
        return model;
    }

    public void RemovePoint(CurvePointModel point)
    {
        if (Points.Count <= 1) return; // a curve without points means 100 %: never leave one empty by accident
        Curve.Points.Remove(point.Point);
        Points.Remove(point);
        PointsChanged();
    }

    /// <summary>
    /// Moves a point, keeping it between its neighbours so the order (and the chart's drag) stays stable.
    /// From the table a temperature may jump past a neighbour; then the list is re-sorted instead.
    /// </summary>
    public void MovePoint(CurvePointModel point, double t, double p, bool clampToNeighbours)
    {
        int i = Points.IndexOf(point);
        if (i < 0) return;
        if (clampToNeighbours)
        {
            double lo = i > 0 ? Points[i - 1].Point.T : 0, hi = i < Points.Count - 1 ? Points[i + 1].Point.T : 120;
            t = Math.Clamp(t, lo, hi);
        }
        point.Point.T = Math.Round(Math.Clamp(t, 0, 120));
        point.Point.P = Math.Round(Math.Clamp(p, 0, 100));
        if (!clampToNeighbours) Sort();
        point.Refresh();
        PointsChanged();
    }

    private void Sort()
    {
        Curve.Points.Sort((a, b) => a.T.CompareTo(b.T));
        for (int i = 0; i < Curve.Points.Count; i++)
        {
            int from = Points.ToList().FindIndex(m => m.Point == Curve.Points[i]);
            if (from != i) Points.Move(from, i);
        }
    }

    private void PointsChanged()
    {
        Redraw?.Invoke();
        _fans.Changed();
    }
}

public sealed class CurvePointModel(FanCurveModel curve, CurvePoint point) : Observable
{
    public CurvePoint Point { get; } = point;
    public Command RemoveMe => new(() => curve.RemovePoint(this));

    public string TText
    {
        get => FansModel.Num(Point.T);
        set
        {
            if (FansModel.Parse(value) is { } t) curve.MovePoint(this, t, Point.P, clampToNeighbours: false);
            Raise(nameof(TText));
        }
    }

    public string PText
    {
        get => FansModel.Num(Point.P);
        set
        {
            if (FansModel.Parse(value) is { } p) curve.MovePoint(this, Point.T, p, clampToNeighbours: false);
            Raise(nameof(PText));
        }
    }

    public void Refresh() => Raise(nameof(TText), nameof(PText));
}
