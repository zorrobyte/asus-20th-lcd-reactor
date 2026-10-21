namespace Rog20Monitor;

/// <summary>
/// Screen brightness that follows daylight: <see cref="Day"/> between sunrise and sunset,
/// <see cref="Night"/> otherwise, with a linear fade of <see cref="Fade"/> centred on each.
/// With a location, sunrise/sunset come from the NOAA solar equations; without one they default
/// to 07:00 and 19:00 local time.
/// </summary>
public sealed class Daylight(int day, int night, (double Lat, double Lon)? location)
{
    public int Day { get; } = day;
    public int Night { get; } = night;
    private static readonly TimeSpan Fade = TimeSpan.FromMinutes(45);

    public int BrightnessAt(DateTime local)
    {
        var (rise, set) = SunTimes(local.Date);
        double daylight = Ramp(local - rise) * (1 - Ramp(local - set)); // 0 = night, 1 = full day
        return (int)Math.Round(Night + (Day - Night) * daylight);
    }

    /// <summary>0 well before <paramref name="sinceEdge"/> = 0, 1 well after, linear across the fade.</summary>
    private static double Ramp(TimeSpan sinceEdge) =>
        Math.Clamp(sinceEdge.TotalMinutes / Fade.TotalMinutes + 0.5, 0, 1);

    public (DateTime Rise, DateTime Set) SunTimes(DateTime date)
    {
        if (location is not var (lat, lon)) return (date.AddHours(7), date.AddHours(19));

        // NOAA general solar position equations (accurate to a few minutes).
        double g = 2 * Math.PI / 365 * (date.DayOfYear - 1);
        double eqTime = 229.18 * (0.000075 + 0.001868 * Math.Cos(g) - 0.032077 * Math.Sin(g)
                                  - 0.014615 * Math.Cos(2 * g) - 0.040849 * Math.Sin(2 * g));
        double decl = 0.006918 - 0.399912 * Math.Cos(g) + 0.070257 * Math.Sin(g) - 0.006758 * Math.Cos(2 * g)
                      + 0.000907 * Math.Sin(2 * g) - 0.002697 * Math.Cos(3 * g) + 0.00148 * Math.Sin(3 * g);
        double latR = lat * Math.PI / 180;
        double cosHa = Math.Cos(90.833 * Math.PI / 180) / (Math.Cos(latR) * Math.Cos(decl)) - Math.Tan(latR) * Math.Tan(decl);
        if (cosHa >= 1) return (date.AddHours(12), date.AddHours(12));  // polar night
        if (cosHa <= -1) return (date, date.AddDays(1));                // midnight sun
        double ha = Math.Acos(cosHa) * 180 / Math.PI;

        var utcMidnight = new DateTimeOffset(date.Year, date.Month, date.Day, 0, 0, 0, TimeSpan.Zero);
        DateTime ToLocal(double utcMinutes) => TimeZoneInfo.ConvertTime(utcMidnight.AddMinutes(utcMinutes), TimeZoneInfo.Local).DateTime;
        return (ToLocal(720 - 4 * (lon + ha) - eqTime), ToLocal(720 - 4 * (lon - ha) - eqTime));
    }
}
