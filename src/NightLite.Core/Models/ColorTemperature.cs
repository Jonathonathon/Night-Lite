namespace NightLite.Core.Models;

/// <summary>
/// Helpers for Windows Night Light color temperature (1200K–6500K) and RGB preview conversion.
/// </summary>
public static class ColorTemperature
{
    public const int MinKelvin = 1200;
    public const int MaxKelvin = 6500;
    public const int DefaultWarmKelvin = 3300;

    public static int ClampKelvin(int kelvin) => Math.Clamp(kelvin, MinKelvin, MaxKelvin);

    /// <summary>
    /// Converts Windows Night Light strength percentage (0 = daylight 6500K, 100 = warmest 1200K) to Kelvin.
    /// </summary>
    public static int StrengthPercentToKelvin(double strengthPercent)
    {
        double clamped = Math.Clamp(strengthPercent, 0.0, 100.0);
        double kelvin = MaxKelvin - (clamped / 100.0) * (MaxKelvin - MinKelvin);
        return ClampKelvin((int)Math.Round(kelvin));
    }

    /// <summary>
    /// Converts Kelvin (1200K–6500K) to Windows Night Light strength percentage (0–100%).
    /// </summary>
    public static double KelvinToStrengthPercent(int kelvin)
    {
        int clamped = ClampKelvin(kelvin);
        return Math.Round(((MaxKelvin - clamped) / (double)(MaxKelvin - MinKelvin)) * 100.0, 1);
    }

    /// <summary>
    /// Converts a color temperature in Kelvin to an approximate RGB color for UI glow previews.
    /// Based on Tanner Helland's blackbody approximation.
    /// </summary>
    public static (byte R, byte G, byte B) KelvinToRgb(int kelvin)
    {
        double temp = Math.Clamp(kelvin, 1000, 10000) / 100.0;
        double red, green, blue;

        if (temp <= 66)
        {
            red = 255;
            green = 99.4708025861 * Math.Log(temp) - 161.1195681661;
            blue = temp <= 19
                ? 0
                : 138.5177312231 * Math.Log(temp - 10) - 305.0447927307;
        }
        else
        {
            red = 329.698727446 * Math.Pow(temp - 60, -0.1332047592);
            green = 288.1221695283 * Math.Pow(temp - 60, -0.0755148492);
            blue = 255;
        }

        return (
            (byte)Math.Clamp(Math.Round(red), 0, 255),
            (byte)Math.Clamp(Math.Round(green), 0, 255),
            (byte)Math.Clamp(Math.Round(blue), 0, 255)
        );
    }

    public static string DescribeWarmth(int kelvin, bool enabled)
    {
        if (!enabled) return "Off · Daylight";
        return kelvin switch
        {
            >= 5600 => "Crisp Daylight",
            >= 4500 => "Soft Neutral",
            >= 3400 => "Warm Focus",
            >= 2400 => "Amber Evening",
            >= 1700 => "Deep Sunset",
            _ => "Candlelight"
        };
    }
}
