using System.Globalization;
using System.Windows.Data;

namespace PDM10.App.Common;

// IO 모니터 팝업 : DI/DO/Run 상태를 "ON"/"OFF" 문자열로 보여준다.
public class BoolToOnOffConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is bool b && b ? "ON" : "OFF";

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
