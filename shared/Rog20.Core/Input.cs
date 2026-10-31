namespace Rog20Monitor;

/// <summary>
/// Wheel remapping for a keyboard whose roller and dial reach Windows as a plain mouse wheel. The BlackWidow V4 Pro
/// does: its firmware ignores the key map for the roller (keys 204/206) and always sends vertical wheel from its
/// mouse interface (MI_02); the Command Dial sends horizontal wheel. Synapse turned that into volume in software.
/// The engine does the same (WheelRemap.cs): wheel events from <see cref="Device"/> get <see cref="Vertical"/> /
/// <see cref="Horizontal"/>, every other mouse is left alone.
/// </summary>
public sealed class InputSettings
{
    /// <summary>"pass" = leave as wheel, "volume" = volume up/down, "tracks" = next/previous track, "off" = swallow.</summary>
    public static readonly string[] Actions = ["pass", "volume", "tracks", "off"];

    public bool Enabled { get; set; } = true;

    /// <summary>Matched (case-insensitive) against the raw input device path.</summary>
    public string Device { get; set; } = "VID_1532&PID_028D";

    /// <summary>The roller.</summary>
    public string Vertical { get; set; } = "volume";

    /// <summary>The Command Dial in its horizontal-scroll mode.</summary>
    public string Horizontal { get; set; } = "pass";

    public InputSettings Normalize()
    {
        if (string.IsNullOrWhiteSpace(Device)) Device = "VID_1532&PID_028D";
        if (!Actions.Contains(Vertical)) Vertical = "volume";
        if (!Actions.Contains(Horizontal)) Horizontal = "pass";
        return this;
    }
}
