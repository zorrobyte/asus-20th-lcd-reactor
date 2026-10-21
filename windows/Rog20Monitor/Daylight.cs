namespace Rog20Monitor;

/// <summary>
/// Screen brightness that follows daylight in Kokomo, Indiana: <see cref="Day"/> between sunrise and
/// sunset, <see cref="Night"/> otherwise, with a linear fade of <see cref="Fade"/> centred on each.
/// </summary>
public sealed class Daylight(int day, int night)
{
    public int Day { get; } = day;
    public int Night { get; } = night;
    private static readonly TimeSpan Fade = TimeSpan.FromMinutes(45);

    // Sunrise/sunset for Kokomo, IN (40.49 N, 86.13 W) on the 1st and 15th of each month, in minutes
    // after midnight Eastern *Standard* Time (DST is applied at lookup). Generated from the NOAA solar
    // equations; accurate to a few minutes, which is plenty for a 45-minute fade.
    private static readonly (int Month, int Day, int Rise, int Set)[] Kokomo =
    [
        ( 1,  1, 488, 1047), ( 1, 15, 486, 1060), ( 2,  1, 475, 1081), ( 2, 15, 460, 1098),
        ( 3,  1, 440, 1115), ( 3, 15, 418, 1130), ( 4,  1, 390, 1148), ( 4, 15, 367, 1162),
        ( 5,  1, 345, 1178), ( 5, 15, 329, 1193), ( 6,  1, 316, 1208), ( 6, 15, 313, 1216),
        ( 7,  1, 317, 1219), ( 7, 15, 326, 1215), ( 8,  1, 341, 1201), ( 8, 15, 354, 1184),
        ( 9,  1, 371, 1159), ( 9, 15, 384, 1136), (10,  1, 399, 1109), (10, 15, 414, 1086),
        (11,  1, 433, 1063), (11, 15, 450, 1049), (12,  1, 468, 1039), (12, 15, 480, 1039),
    ];

    private static readonly TimeZoneInfo Eastern = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");

    public int BrightnessAt(DateTime local)
    {
        var (rise, set) = SunTimes(local.Date);
        double daylight = Ramp(local - rise) * (1 - Ramp(local - set)); // 0 = night, 1 = full day
        return (int)Math.Round(Night + (Day - Night) * daylight);
    }

    /// <summary>0 well before <paramref name="sinceEdge"/> = 0, 1 well after, linear across the fade.</summary>
    private static double Ramp(TimeSpan sinceEdge) =>
        Math.Clamp(sinceEdge.TotalMinutes / Fade.TotalMinutes + 0.5, 0, 1);

    /// <summary>Sunrise and sunset on <paramref name="date"/>, interpolated between table rows, in local clock time.</summary>
    public (DateTime Rise, DateTime Set) SunTimes(DateTime date)
    {
        // Lay the table out over three years so the rows bracketing any date (including late December
        // to early January) are adjacent, then interpolate by day.
        var rows = new[] { date.Year - 1, date.Year, date.Year + 1 }
            .SelectMany(y => Kokomo.Select(r => (Date: new DateTime(y, r.Month, r.Day), r.Rise, r.Set)))
            .ToList();
        int i = rows.FindIndex(r => r.Date > date);
        var (a, b) = (rows[i - 1], rows[i]);
        double t = (date - a.Date).TotalDays / (b.Date - a.Date).TotalDays;

        double dst = Eastern.IsDaylightSavingTime(date.AddHours(12)) ? 60 : 0;
        return (date.AddMinutes(a.Rise + (b.Rise - a.Rise) * t + dst), date.AddMinutes(a.Set + (b.Set - a.Set) * t + dst));
    }
}
