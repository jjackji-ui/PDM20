using System.Globalization;
using System.Windows.Data;

namespace PDM10.App.Common;

// 사용자 요청 : DT 화면의 btn_dtSettings/btn_dtIoMonitor(비밀번호 잠금) - 잠긴 동안(false) 아주
// 흐리게(0.1), 풀리면(true) 완전히 진하게(1.0) 표시한다.
public class OnOffOpacityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is bool b && b ? 1.0 : 0.1;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
