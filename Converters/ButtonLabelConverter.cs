using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace Project.Converters;

/// <summary>Purchase label from final price, availability and current language.</summary>
public class ButtonLabelConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values.Length < 3 || values[1] is not true)
            return Application.Current?.TryFindResource("UnavailableButton") as string ?? "Unavailable";
        string lang = values[2] as string ?? "en";
        return values[0] is decimal price && price > 0m
            ? PriceConverter.FormatPaidPrice(price, lang)
            : Application.Current?.TryFindResource("PurchaseGet") as string
                ?? (lang == "ru" ? "Купить" : "Buy");
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
