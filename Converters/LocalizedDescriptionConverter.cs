using System;
using System.Globalization;
using System.Windows.Data;

namespace Project.Converters;

/// <summary>
/// Описание приложения на языке интерфейса.
/// values[0] = App — модель с Description (русский) и DescriptionEn;
/// values[1] = CurrentLanguage ("en" | "ru") — триггер пересчёта при смене
/// языка: карточка, уже открытая в этот момент, обновляется на лету.
/// Логика выбора/fallback живёт в Core (App.GetDescriptionByLang).
/// </summary>
public class LocalizedDescriptionConverter : IMultiValueConverter
{
    public object Convert(
        object[] values,
        Type targetType,
        object parameter,
        CultureInfo culture
    )
    {
        if (values is not { Length: >= 2 } || values[0] is not AppStore.Core.Data.App app)
            return string.Empty;

        return app.GetDescriptionByLang(values[1] as string);
    }

    public object[] ConvertBack(
        object value,
        Type[] targetTypes,
        object parameter,
        CultureInfo culture
    ) => throw new NotSupportedException();
}
