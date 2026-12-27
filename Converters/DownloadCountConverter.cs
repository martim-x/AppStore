using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace Project.Converters;

/// <summary>Форматирует большие числа: 1234 → "1.2K", 1234567 → "1.2M".</summary>
[ValueConversion(typeof(int), typeof(string))]
public class DownloadCountConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        long n = value switch
        {
            int i => i,
            long l => l,
            double d => (long)d,
            _ => 0,
        };

        return n switch
        {
            >= 1_000_000 => $"{n / 1_000_000.0:0.#}M",
            >= 1_000 => $"{n / 1_000.0:0.#}K",
            _ => n.ToString(),
        };
    }

    public object ConvertBack(
        object value,
        Type targetType,
        object parameter,
        CultureInfo culture
    ) => DependencyProperty.UnsetValue;
}
