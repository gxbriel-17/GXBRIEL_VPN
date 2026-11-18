using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace GXBRIEL.VPN.App.Converters;

public class ScreenToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value == null || parameter == null) return Visibility.Collapsed;
        var currentScreen = value.ToString();
        var targetScreen = parameter.ToString();
        return string.Equals(currentScreen, targetScreen, StringComparison.OrdinalIgnoreCase)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        return System.Windows.Data.Binding.DoNothing;
    }
}
