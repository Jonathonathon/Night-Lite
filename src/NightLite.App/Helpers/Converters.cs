using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media.Imaging;
using NightLite.Core.Models;

namespace NightLite.App.Helpers;

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool flag = value is bool b && b;
        if (Invert) flag = !flag;
        return flag ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is Visibility v && (Invert ? v != Visibility.Visible : v == Visibility.Visible);
}

public sealed class NonEmptyStringToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is string s && !string.IsNullOrWhiteSpace(s) ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class EqualityToBoolConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is null || parameter is null) return false;
        return string.Equals(value.ToString(), parameter.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is bool b && b && parameter is not null)
        {
            if (targetType.IsEnum)
                return Enum.Parse(targetType, parameter.ToString()!);
            return parameter;
        }
        return System.Windows.Data.Binding.DoNothing;
    }
}

public sealed class PresetImageConverter : IValueConverter
{
    public object? Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not WarmthPreset preset) return null;

        string file = preset.Id switch
        {
            "p-day" => "mood-daylight.jpg",
            "p-focus" => "mood-focus.jpg",
            "p-evening" => "mood-evening.jpg",
            "p-cinema" => "mood-cinema.jpg",
            "p-asleep" => "mood-sleep.jpg",
            _ => !preset.Enabled || preset.Kelvin >= 5600
                ? "mood-daylight.jpg"
                : preset.Kelvin >= 4000
                    ? "mood-focus.jpg"
                    : preset.Kelvin >= 2900
                        ? "mood-evening.jpg"
                        : preset.Kelvin >= 2200
                            ? "mood-cinema.jpg"
                            : "mood-sleep.jpg"
        };

        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.UriSource = new Uri($"pack://application:,,,/Assets/{file}", UriKind.Absolute);
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>
/// Shows a mood's brightness badge only when BOTH the preset specifies a brightness AND
/// laptop brightness control is enabled.
/// </summary>
public sealed class PresetBrightnessVisibilityConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values.Length < 2) return Visibility.Collapsed;
        bool hasBrightness = values[0] is int;
        bool brightnessEnabled = values[1] is bool b && b;
        return hasBrightness && brightnessEnabled ? Visibility.Visible : Visibility.Collapsed;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
