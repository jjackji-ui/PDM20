using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;

namespace PDM10.App.Common;

// 앱 전체 Button/ToggleButton에 클릭 지점 리플 효과를 붙인다(터치 피드백).
// 클래스 핸들러 하나로 등록해 개별 버튼/스타일을 건드릴 필요가 없다.
public static class RippleEffect
{
    // 사용자 요청: 버튼 크기에 비례해 커지지 않고, DT 화면 LED 버튼(38x32)에서 보이던 정도의
    // 작은 원으로 모든 버튼에서 동일하게 표시한다.
    private const double Diameter = 60;

    public static void Register()
    {
        EventManager.RegisterClassHandler(typeof(ButtonBase), UIElement.PreviewMouseLeftButtonDownEvent,
            new MouseButtonEventHandler(OnPreviewMouseLeftButtonDown));
    }

    private static void OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement element || !element.IsEnabled) return;
        var layer = AdornerLayer.GetAdornerLayer(element);
        if (layer == null) return;

        double w = element.ActualWidth, h = element.ActualHeight;
        if (w <= 0 || h <= 0) return;

        var origin = e.GetPosition(element);
        layer.Add(new RippleAdorner(element, origin, Diameter));
        // 사용자 요청 : 저장/열기/새로만들기 등 버튼을 눌렀을 때 눌림이 인식되도록 버튼 전체가
        // 한 번 깜빡인다(터치 시 손가락에 가려지는 리플만으로는 부족했음).
        layer.Add(new PressBlinkAdorner(element));
    }
}
