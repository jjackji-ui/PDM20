using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace PDM10.App.Common;

// 사용자 요청 : 버튼(저장/열기/새로만들기 등)을 눌렀을 때 눌림이 인식되도록 버튼 전체가 한 번 밝게
// 반짝였다가 사라지는 클릭 피드백. 터치 시 손가락에 가려지는 RippleAdorner(클릭 지점의 작은 원)와
// 달리 버튼 전체 영역을 덮어서 손가락 밖에서도 반짝임이 보인다. 애니메이션이 끝나면 스스로
// AdornerLayer에서 제거된다.
public class PressBlinkAdorner : Adorner
{
    private readonly Rectangle _overlay;

    public PressBlinkAdorner(UIElement adornedElement) : base(adornedElement)
    {
        IsHitTestVisible = false;
        _overlay = new Rectangle
        {
            Fill = new SolidColorBrush(Colors.White),
            Opacity = 0,
            IsHitTestVisible = false,
        };
        AddVisualChild(_overlay);

        var fadeInAnim = new DoubleAnimation(0.0, 0.55, TimeSpan.FromMilliseconds(40));
        var fadeOutAnim = new DoubleAnimation(0.55, 0.0, TimeSpan.FromMilliseconds(160))
        { BeginTime = TimeSpan.FromMilliseconds(40) };
        fadeOutAnim.Completed += (_, _) => RemoveSelf();

        var storyboard = new Storyboard();
        Storyboard.SetTarget(fadeInAnim, _overlay);
        Storyboard.SetTargetProperty(fadeInAnim, new PropertyPath(UIElement.OpacityProperty));
        Storyboard.SetTarget(fadeOutAnim, _overlay);
        Storyboard.SetTargetProperty(fadeOutAnim, new PropertyPath(UIElement.OpacityProperty));
        storyboard.Children.Add(fadeInAnim);
        storyboard.Children.Add(fadeOutAnim);
        storyboard.Begin();
    }

    private void RemoveSelf()
    {
        var layer = AdornerLayer.GetAdornerLayer(AdornedElement);
        layer?.Remove(this);
    }

    protected override Size MeasureOverride(Size constraint)
    {
        _overlay.Measure(constraint);
        return AdornedElement.RenderSize;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        _overlay.Arrange(new Rect(0, 0, finalSize.Width, finalSize.Height));
        return finalSize;
    }

    protected override int VisualChildrenCount => 1;
    protected override Visual GetVisualChild(int index) => _overlay;
}
