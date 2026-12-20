using System;
using System.Globalization;
using System.Windows.Data;
using Project.Services;

namespace Project.Converters;

// Invalid text stays in the editor. FormFields checks the actual text before saving.
public sealed class FormNumberConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value;

    public object? ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var text = value as string ?? string.Empty;
        if (targetType == typeof(double?) && string.IsNullOrWhiteSpace(text)) return null;
        return ValidationService.TryNumber(text, out var number) ? number : Binding.DoNothing;
    }
}
