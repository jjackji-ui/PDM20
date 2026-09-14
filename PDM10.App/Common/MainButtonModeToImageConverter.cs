using System.Globalization;
using System.Windows.Data;
using PDM10.App.ViewModels;

namespace PDM10.App.Common;

public class MainButtonModeToImageConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => (MainButtonMode?)value switch
        {
            MainButtonMode.Start => "/img/btn_Start.png",
            MainButtonMode.Stop => "/img/btn_Stop.png",
            _ => "/img/btn_Main.png",
        };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
