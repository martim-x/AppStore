using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace Project.Converters;

/// <summary>
/// Форматирует цену в строку в зависимости от текущего языка.
/// Получает итоговую цену и текущий язык интерфейса.
/// Расчёт остаётся в виртуальных долларах; BYN используется только в подписи.
/// </summary>
public class PriceConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values.Length < 2 || values[0] is not decimal price)
            return string.Empty;

        if (price <= 0 && parameter as string != "IncludeZero")
            return GetString("Free") ?? "Free";

        return FormatPaidPrice(price, values[1] as string ?? "en");
    }

    internal static string FormatPaidPrice(decimal price, string lang) => lang == "ru"
        ? $"{(price * 2.97m).ToString("F2", CultureInfo.GetCultureInfo("ru-RU"))} BYN"
        : $"${price.ToString("F2", CultureInfo.GetCultureInfo("en-US"))}";

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    private static string? GetString(string key)
    {
        try
        {
            return Application.Current?.Resources[key] as string;
        }
        catch
        {
            return null;
        }
    }
}
