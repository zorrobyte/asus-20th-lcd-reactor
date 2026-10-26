namespace Rog20Monitor;

/// <summary>
/// RGB lighting, driven by the engine through the OpenRGB service's SDK server (OpenRGB stays as the headless
/// device driver; its GUI and plugins aren't needed). Off until switched on.
///
/// Effects: <c>off</c>, <c>static</c> (<see cref="Color"/>), <c>breathing</c> (<see cref="Color"/> fading),
/// <c>spectrum</c> (every LED cycling the hue together), <c>wave</c> (a rainbow travelling across the rig),
/// <c>temperature</c> (<see cref="Color2"/> when <see cref="TempSensor"/> is at <see cref="TempLow"/>,
/// <see cref="Color"/> at <see cref="TempHigh"/>, blended between) and <c>profile</c> (load the OpenRGB profile
/// <see cref="Profile"/> once and leave the devices in its hardware modes) and <c>custom</c> (each LED its own colour,
/// from <see cref="RgbDevice.Leds"/>).
///
/// Every device runs in its per-LED "Direct" mode by default; <see cref="RgbDevice.Mode"/> optionally puts one in an
/// onboard hardware mode instead (which then survives sleep and reconnects with nothing re-sending).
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

    /// <summary>
    /// Per-device overrides, matched by OpenRGB device name. Devices not listed: on, brightness 100. The RAM defaults to
    /// off, as its onboard Static mode at brightness 0: it can only take a few per-LED frames a second over SMBus, so
    /// it can't animate with the rest, and a hardware mode is written once and costs the bus nothing after.
    /// </summary>
    public List<RgbDevice> Devices { get; set; } = [new() { Name = "Kingston Fury DDR5 DRAM", Mode = "Static", ModeColor = "#000000", ModeBrightness = 0 }];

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
            if (string.IsNullOrWhiteSpace(d.Mode)) d.Mode = null;
            if (d.ModeSpeed is { } sp) d.ModeSpeed = Math.Clamp(sp, 0, 100);
            if (d.ModeBrightness is { } br) d.ModeBrightness = Math.Clamp(br, 0, 100);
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

    /// <summary>
    /// Null: follow the engine effect (in Direct mode). Otherwise the OpenRGB mode name to put the device in
    /// ("Static", "Breathing", "Spectrum Cycle", ...; see <see cref="RgbDeviceStatus.Modes"/>). The mode is sent once
    /// (and again after a reconnect or device-list change) and the effect loop then leaves the device alone.
    /// </summary>
    public string? Mode { get; set; }

    /// <summary>#RRGGBB for a <see cref="Mode"/> with mode-specific colours (all of them get this colour).</summary>
    public string? ModeColor { get; set; }

    /// <summary>The <see cref="Mode"/>'s speed, 0 (slowest) to 100 (fastest), mapped onto that mode's own range; null keeps it.</summary>
    public int? ModeSpeed { get; set; }

    /// <summary>The <see cref="Mode"/>'s brightness 0-100, mapped onto that mode's own range, if it has one; null keeps it.</summary>
    public int? ModeBrightness { get; set; }

    /// <summary>
    /// The <c>custom</c> effect: #RRGGBB per LED, by LED index across the whole device (as
    /// <see cref="RgbDeviceStatus.LedNames"/> lists them). Missing, unparsable or beyond-the-end LEDs get
    /// <see cref="RgbSettings.Color"/>.
    /// </summary>
    public List<string> Leds { get; set; } = [];
}
