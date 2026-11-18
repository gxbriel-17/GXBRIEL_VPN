using System;
using System.Globalization;
using System.Windows.Data;

namespace GXBRIEL.VPN.App.Converters;

public class ConcurrencyToTextConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is int count)
        {
            return count switch
            {
                1 => "1 поток (последовательно)",
                2 => "2 потока",
                4 => "4 потока",
                6 => "6 потоков",
                8 => "8 потоков",
                10 => "10 потоков (v2rayN)",
                12 => "12 потоков",
                16 => "16 потоков",
                _ => $"{count} потоков"
            };
        }
        return value?.ToString() ?? string.Empty;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        throw new NotSupportedException();
    }
}
