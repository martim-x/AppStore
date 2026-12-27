using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace Project.Converters;

/// <summary>Возвращает размер в человекочитаемом виде: "186.3 MB" или "12.5 GB".</summary>
[ValueConversion(typeof(double), typeof(string))]
public class SizeConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not double sizeMB)
            return string.Empty;

        return sizeMB >= 1024 ? $"{sizeMB / 1024.0:0.#} GB" : $"{sizeMB:0.#} MB";
    }

    public object ConvertBack(
        object value,
        Type targetType,
        object parameter,
        CultureInfo culture
    ) => DependencyProperty.UnsetValue;
}
