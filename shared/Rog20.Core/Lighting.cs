namespace Rog20Monitor;

/// <summary>
/// RGB lighting, driven by the engine through the OpenRGB service's SDK server (OpenRGB stays as the headless
/// device driver; its GUI and plugins aren't needed). Off until switched on.
///
/// Effects: <c>off</c>, <c>static</c> (<see cref="Color"/>), <c>breathing</c> (<see cref="Color"/> fading),
/// <c>spectrum</c> (every LED cycling the hue together), <c>wave</c> (a rainbow travelling across the rig),
/// <c>temperature</c> (<see cref="Color2"/> when <see cref="TempSensor"/> is at <see cref="TempLow"/>,
/// <see cref="Color"/> at <see cref="TempHigh"/>, blended between) and <c>profile</c> (load the OpenRGB profile
/// <see cref="Profile"/> once and leave the devices in its hardware modes) and <c>custom</c> (each LED its own
/// colour from <see cref="RgbDevice.Leds"/>).
/// </summary>
public sealed class RgbSettings
{
    public static readonly string[] Effects = ["off", "static", "breathing", "spectrum", "wave", "temperature", "profile", "custom"];

    public bool Enabled { get; set; }
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 6742;
    public string Effect { get; set; } = "static";

    /// <summary>#RRGGBB.</summary>
    public string Color { get; set; } = "#00FF00";
    public string Color2 { get; set; } = "#0040FF";

    /// <summary>Master brightness 0-100, applied by scaling the colours (most devices have no brightness of their own in Direct mode).</summary>
    public int Brightness { get; set; } = 100;

    /// <summary>Effect speed multiplier, 0.1-10 (1 = a cycle in about 10 s).</summary>
    public double Speed { get; set; } = 1;

    public string Profile { get; set; } = "rig-green";
    public string TempSensor { get; set; } = "/amdcpu/0/temperature/2";
    public double TempLow { get; set; } = 45;
    public double TempHigh { get; set; } = 85;

    /// <summary>Per-device overrides, matched by OpenRGB device name. Devices not listed: on, brightness 100.</summary>
    public List<RgbDevice> Devices { get; set; } = [];

    public RgbDevice For(string deviceName) =>
        Devices.FirstOrDefault(d => string.Equals(d.Name, deviceName, StringComparison.OrdinalIgnoreCase)) ?? new RgbDevice { Name = deviceName };

    public RgbSettings Normalize()
    {
        Devices ??= [];
        Devices.RemoveAll(d => d == null || string.IsNullOrWhiteSpace(d.Name));
        foreach (var d in Devices)
        {
            d.Brightness = Math.Clamp(d.Brightness, 0, 100);
            d.Leds ??= [];
        }
        if (!Effects.Contains(Effect)) Effect = "static";
        Brightness = Math.Clamp(Brightness, 0, 100);
        Speed = double.IsNaN(Speed) ? 1 : Math.Clamp(Speed, 0.1, 10);
        Port = Port is > 0 and < 65536 ? Port : 6742;
        if (string.IsNullOrWhiteSpace(Host)) Host = "127.0.0.1";
        return this;
    }
}

public sealed class RgbDevice
{
    public string Name { get; set; } = "";
    public bool Enabled { get; set; } = true;

    /// <summary>0-100, multiplied with the master brightness (RAM is far brighter than everything else).</summary>
    public int Brightness { get; set; } = 100;

    /// <summary>null = follow the engine effect; otherwise an OpenRGB hardware mode of the device ("Static"), left running on the device.</summary>
    public string? Mode { get; set; }

    /// <summary>#RRGGBB for the hardware mode, if it takes a colour.</summary>
    public string? ModeColor { get; set; }

    public int? ModeSpeed { get; set; }
    public int? ModeBrightness { get; set; }

    /// <summary>The custom effect: #RRGGBB per LED index across the device; missing entries use <see cref="RgbSettings.Color"/>.</summary>
    public List<string> Leds { get; set; } = [];
}
