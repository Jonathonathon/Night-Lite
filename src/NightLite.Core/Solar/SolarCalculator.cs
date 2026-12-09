namespace NightLite.Core.Solar;

public sealed record SolarTimes(TimeSpan Sunrise, TimeSpan Sunset);

/// <summary>
/// Offline astronomical sunrise/sunset calculator (NOAA approximation).
/// Zero network access, zero location tracking.
/// </summary>
public static class SolarCalculator
{
    public static SolarTimes? Calculate(DateOnly date, double latitude, double longitude, TimeSpan utcOffset)
    {
        if (latitude is < -66.5 or > 66.5)
            return null;

        int dayOfYear = date.DayOfYear;
        double gamma = 2.0 * Math.PI / 365.0 * (dayOfYear - 1);

        double eqTime = 229.18 * (0.000075
            + 0.001868 * Math.Cos(gamma)
            - 0.032077 * Math.Sin(gamma)
            - 0.014615 * Math.Cos(2 * gamma)
            - 0.040849 * Math.Sin(2 * gamma));

        double decl = 0.006918
            - 0.399912 * Math.Cos(gamma)
            + 0.070257 * Math.Sin(gamma)
            - 0.006758 * Math.Cos(2 * gamma)
            + 0.000907 * Math.Sin(2 * gamma)
            - 0.002697 * Math.Cos(3 * gamma)
            + 0.00148 * Math.Sin(3 * gamma);

        double latRad = latitude * Math.PI / 180.0;
        double zenithRad = 90.833 * Math.PI / 180.0;
        double cosHa = (Math.Cos(zenithRad) / (Math.Cos(latRad) * Math.Cos(decl))) - Math.Tan(latRad) * Math.Tan(decl);

        if (cosHa is < -1.0 or > 1.0)
            return null;

        double haDeg = Math.Acos(cosHa) * 180.0 / Math.PI;
        double offsetMinutes = utcOffset.TotalMinutes;

        double sunriseMinutes = 720.0 - 4.0 * (longitude + haDeg) - eqTime + offsetMinutes;
        double sunsetMinutes = 720.0 - 4.0 * (longitude - haDeg) - eqTime + offsetMinutes;

        sunriseMinutes = ((sunriseMinutes % 1440.0) + 1440.0) % 1440.0;
        sunsetMinutes = ((sunsetMinutes % 1440.0) + 1440.0) % 1440.0;

        return new SolarTimes(
            TimeSpan.FromMinutes(Math.Round(sunriseMinutes)),
            TimeSpan.FromMinutes(Math.Round(sunsetMinutes)));
    }
}
