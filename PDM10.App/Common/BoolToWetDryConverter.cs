using System.Globalization;
using System.Windows.Data;

namespace PDM10.App.Common;

// recipe.rcp 원본 텍스트("Dry"/"Wet")와 동일한 표기로 m_bMotDir 상태를 보여준다.
public class BoolToWetDryConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is bool b && b ? "Wet" : "Dry";

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
