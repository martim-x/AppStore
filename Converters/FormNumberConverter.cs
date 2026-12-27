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
        return (parameter as string) switch
        {
            "Price" => ValidationService.TryPrice(text, out var price) ? price : Binding.DoNothing,
            "DiscountPercent" => ValidationService.TryDiscountPercent(text, out var discount) ? discount : Binding.DoNothing,
            _ => Binding.DoNothing,
        };
    }
}
