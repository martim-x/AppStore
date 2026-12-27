using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace Project.Converters;

public sealed class InstallationArcConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not double progress || !double.IsFinite(progress) || progress <= 0)
            return Geometry.Empty;

        const double center = 18, radius = 15;
        if (progress >= 100)
            return new EllipseGeometry(new Point(center, center), radius, radius);

        double angle = progress / 100 * 2 * Math.PI;
        var end = new Point(center + radius * Math.Sin(angle), center - radius * Math.Cos(angle));
        var arc = new ArcSegment(end, new Size(radius, radius), 0, progress > 50,
            SweepDirection.Clockwise, true);
        return new PathGeometry(new[] { new PathFigure(new Point(center, center - radius),
            new[] { arc }, false) });
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
