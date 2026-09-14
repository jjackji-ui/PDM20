using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using PDM10.App.ViewModels;

namespace PDM10.App.Views;

public partial class HstView : UserControl
{
    private readonly HstViewModel _vm = new();

    public HstView()
    {
        InitializeComponent();
        Root.DataContext = _vm;
        _vm.SeriesUpdated += OnSeriesUpdated;
        // userC_Hst는 미리 생성 후 Visibility로만 전환되므로(ui.md), 화면에 다시 보일 때마다
        // Work Start로 새로 쌓였을 수 있는 실험 목록을 갱신한다.
        IsVisibleChanged += (_, e) => { if ((bool)e.NewValue) _vm.ReloadList(); };
    }

    // 범례(레시피 이름) 배치 상수 - MainHomeView.xaml.cs(cht_Main)와 동일하게 플롯 우측 상단에 고정
    // 박스로 쌓아 그린다. 사용자 요청으로 "Recipe {번호}"를 온도 앞에 붙였다.
    private const double LegendSwatchWidth = 28;
    private const double LegendTextOffset = LegendSwatchWidth + 6;
    private const double LegendRowHeight = 18;
    private const double LegendTop = 4;
    private const double ResultFontSize = 12; // 사용자 요청 : 범례와 같은 12px로 통일
    private const double RowGap = 5; // 사용자 요청 : 결과값-범례, 범례-값 사이는 항상 5px

    // 사용자 요청 : Main 화면(cht_Main)처럼 Dry는 점선으로 표기하고, 우측 상단에 범례를 표시한다.
    // 범례 각 줄은 "Recipe {블록번호}"(N번째 블록 = N번째 줄로 그대로 매칭) + 온도/압력 라벨.
    // 사용자 요청 : 값(온도/압력)의 오른쪽 끝을 플롯 오른쪽 경계(640, C지점)에 고정하고, 범례(Recipe N)와
    // 결과값(Flux/Permeance/Permeability)은 그 왼쪽에 5px 간격으로 붙여 나열한다 - 즉 한 줄 전체
    // (결과값+범례+값)를 오른쪽 끝 기준으로 붙여서 배치한다.
    private void OnSeriesUpdated()
    {
        SeriesCanvas.Children.Clear();

        int row = 0;
        for (int i = 0; i < _vm.Series.Count; i++)
        {
            var series = _vm.Series[i];
            var brush = new SolidColorBrush(series.Color);
            var polyline = new Polyline
            {
                Points = new PointCollection(series.Points),
                Stroke = brush,
                StrokeThickness = 2,
            };
            if (!series.IsWet) polyline.StrokeDashArray = new DoubleCollection { 4, 3 }; // Dry=점선, Wet=실선
            SeriesCanvas.Children.Add(polyline);

            double rowTop = LegendTop + row * LegendRowHeight;

            var valueLabel = new TextBlock
            {
                Text = series.Label,
                FontSize = 12,
                FontWeight = FontWeights.Bold,
                Foreground = brush,
            };
            valueLabel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double valueLeft = HstViewModel.PlotWidth - valueLabel.DesiredSize.Width;
            Canvas.SetLeft(valueLabel, valueLeft);
            Canvas.SetTop(valueLabel, rowTop);
            SeriesCanvas.Children.Add(valueLabel);

            var recipeLabel = new TextBlock
            {
                Text = $"Recipe {series.BlockNo}",
                FontSize = 12,
                FontWeight = FontWeights.Bold,
                Foreground = brush,
            };
            recipeLabel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double recipeLeft = valueLeft - RowGap - recipeLabel.DesiredSize.Width;
            Canvas.SetLeft(recipeLabel, recipeLeft);
            Canvas.SetTop(recipeLabel, rowTop);
            SeriesCanvas.Children.Add(recipeLabel);

            double swatchLeft = recipeLeft - LegendTextOffset;
            var swatch = new Line
            {
                X1 = 0,
                Y1 = 0,
                X2 = LegendSwatchWidth,
                Y2 = 0,
                Stroke = brush,
                StrokeThickness = 2,
            };
            if (!series.IsWet) swatch.StrokeDashArray = new DoubleCollection { 4, 3 };
            Canvas.SetLeft(swatch, swatchLeft);
            Canvas.SetTop(swatch, rowTop + LegendRowHeight / 2);
            SeriesCanvas.Children.Add(swatch);

            // 블록별 결과값(Flux/Permeance/Permeability) - "블록N" 표기 없이, 같은 줄의 범례("Recipe N")
            // 바로 왼쪽에 5px 간격으로 붙인다.
            string resultText = _vm.ResultsByBlock.TryGetValue(series.BlockNo, out var r)
                ? $"Flux {r.Flux:0.0} Permeance {r.Permeance:0.000} Permeability {r.Permeability:0.0}"
                : "결과없음";
            var resultLabel = new TextBlock
            {
                Text = resultText,
                FontSize = ResultFontSize,
                Foreground = new SolidColorBrush(Color.FromRgb(0x44, 0x44, 0x44)),
            };
            resultLabel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(resultLabel, swatchLeft - RowGap - resultLabel.DesiredSize.Width);
            Canvas.SetTop(resultLabel, rowTop);
            SeriesCanvas.Children.Add(resultLabel);

            row++;
        }
    }
}
