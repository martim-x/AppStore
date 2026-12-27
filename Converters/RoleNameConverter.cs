using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace Project.Converters;

/// <summary>bool IsAdmin → "Admin" / "User".</summary>
[ValueConversion(typeof(bool), typeof(string))]
public class RoleNameConverter : IValueConverter
{
    public object Convert(
        object value,
        Type targetType,
        object parameter,
        CultureInfo culture
    ) => value is bool b && b ? "Admin" : "User";

    public object ConvertBack(
        object value,
        Type targetType,
        object parameter,
        CultureInfo culture
    ) => DependencyProperty.UnsetValue;
}
