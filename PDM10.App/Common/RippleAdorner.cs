using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace PDM10.App.Common;

// 터치 클릭 지점에서 원이 커지며 사라지는 리플 효과. 애니메이션이 끝나면 스스로 AdornerLayer에서 제거된다.
public class RippleAdorner : Adorner
{
    private readonly Ellipse _ellipse;
    private readonly Canvas _host;

    public RippleAdorner(UIElement adornedElement, Point origin, double diameter) : base(adornedElement)
    {
        IsHitTestVisible = false;
        // 리플이 버튼 영역을 벗어나 화면 전체를 덮지 않도록 대상 요소 크기로 직접 잘라낸다
        // (IsClipEnabled만으로는 클리핑이 적용되지 않는 경우가 있었다).
        Clip = new RectangleGeometry(new Rect(new Point(0, 0), adornedElement.RenderSize));

        // Fill은 불투명하게 두고 투명도는 Opacity 애니메이션 하나로만 제어한다
        // (Brush alpha와 Opacity를 같이 쓰면 곱해져서 거의 안 보일 정도로 옅어진다).
        _ellipse = new Ellipse
        {
            Width = diameter,
            Height = diameter,
            Fill = new SolidColorBrush(Color.FromRgb(0x22, 0x55, 0xCC)),
            Opacity = 0,
            IsHitTestVisible = false,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new ScaleTransform(0.05, 0.05),
        };
        Canvas.SetLeft(_ellipse, origin.X - diameter / 2);
        Canvas.SetTop(_ellipse, origin.Y - diameter / 2);

        _host = new Canvas { IsHitTestVisible = false };
        _host.Children.Add(_ellipse);
        AddVisualChild(_host);

        var scaleAnim = new DoubleAnimation(0.05, 1.0, TimeSpan.FromMilliseconds(420))
        { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } };
        var fadeInAnim = new DoubleAnimation(0.0, 0.45, TimeSpan.FromMilliseconds(90));
        var fadeOutAnim = new DoubleAnimation(0.45, 0.0, TimeSpan.FromMilliseconds(330))
        { BeginTime = TimeSpan.FromMilliseconds(90) };
        fadeOutAnim.Completed += (_, _) => RemoveSelf();

        var fadeStoryboard = new Storyboard();
        Storyboard.SetTarget(fadeInAnim, _ellipse);
        Storyboard.SetTargetProperty(fadeInAnim, new PropertyPath(UIElement.OpacityProperty));
        Storyboard.SetTarget(fadeOutAnim, _ellipse);
        Storyboard.SetTargetProperty(fadeOutAnim, new PropertyPath(UIElement.OpacityProperty));
        fadeStoryboard.Children.Add(fadeInAnim);
        fadeStoryboard.Children.Add(fadeOutAnim);

        var scaleTransform = (ScaleTransform)_ellipse.RenderTransform;
        scaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty, scaleAnim);
        scaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty, scaleAnim);
        fadeStoryboard.Begin();
    }

    private void RemoveSelf()
    {
        var layer = AdornerLayer.GetAdornerLayer(AdornedElement);
        layer?.Remove(this);
    }

    protected override Size MeasureOverride(Size constraint)
    {
        _host.Measure(constraint);
        return AdornedElement.RenderSize;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        _host.Arrange(new Rect(0, 0, finalSize.Width, finalSize.Height));
        return finalSize;
    }


    protected override int VisualChildrenCount => 1;
    protected override Visual GetVisualChild(int index) => _host;
}
