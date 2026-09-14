using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace PDM10.App.Common;

// ui.pdf userC_DT: btn으로 시작하는 토글은 '1'이면 컬러(ConverterParameter 색상), '0'이면 그레이 표시
public class OnOffColorConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var isOn = value is bool b && b;
        if (!isOn) return new SolidColorBrush(Color.FromRgb(0xAA, 0xAA, 0xAA));
        var colorStr = parameter as string ?? "#2255CC";
        return new SolidColorBrush((Color)ColorConverter.ConvertFromString(colorStr));
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
