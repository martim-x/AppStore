using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace Project.Converters;

public sealed class PackageSizeConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values[0] is not long bytes || bytes <= 0 || values[1] is not string language)
            return string.Empty;

        const double bytesPerKb = 1024;
        const double bytesPerMb = bytesPerKb * 1024;
        culture = CultureInfo.GetCultureInfo(language);
        var inKb = bytes < bytesPerMb;
        var number = (bytes / (inKb ? bytesPerKb : bytesPerMb)).ToString(inKb ? "0.###" : "0.##", culture);
        var unit = Application.Current.FindResource(inKb ? "PackageSizeKB" : "PackageSizeMB");
        return $"{number} {unit}";
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
