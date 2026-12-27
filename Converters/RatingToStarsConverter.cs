using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace Project.Converters;

/// <summary>Оценка 4.5 → "★★★★☆" (целые звёзды закрашенные, остаток — пустые).</summary>
[ValueConversion(typeof(double), typeof(string))]
public class RatingToStarsConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not double rating)
            return string.Empty;

        // Округляем до ближайшего целого в диапазоне [0;5]
        int full = (int)Math.Clamp(Math.Round(rating), 0, 5);
        int empty = 5 - full;

        return new string('★', full) + new string('☆', empty);
    }

    public object ConvertBack(
        object value,
        Type targetType,
        object parameter,
        CultureInfo culture
    ) => DependencyProperty.UnsetValue;
}
