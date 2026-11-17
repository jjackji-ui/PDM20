using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using PDM10.App.Services;

namespace PDM10.App.Views;

public partial class MainHomeView : UserControl
{
    public MainHomeView()
    {
        InitializeComponent();
        Root.DataContext = AppState.Instance;
        AppState.Instance.ChartUpdated += OnChartUpdated;
    }

    // 범례(레시피 이름) 배치 상수 - 플롯 우측 상단에 고정 박스로 쌓아 그린다. 곡선 끝을 따라가면
    // 여러 곡선의 마지막 점이 시간축 끝(우하단)에 몰려 서로 겹치거나 플롯 밖으로 나갈 수 있어,
    // 항상 PlotWidth x PlotHeight 안에만 위치하는 고정 범례 방식으로 대신한다.
    // 사용자 요청 : Hst 화면(HstView.xaml.cs)의 범례/텍스트와 간격·크기·색을 완전히 동일하게 맞춘다.
    private const double LegendSwatchWidth = 28;
    private const double LegendTextOffset = LegendSwatchWidth + 6;
    private const double LegendRowHeight = 18;
    // 사용자 요청 : 범례/결과값 블록을 플롯 맨 위가 아니라 세로 중간 위치부터 그린다.
    private const double LegendTop = AppState.PlotHeight / 2;
    private const double LegendFontSize = 12; // 사용자 요청 : Main/Hst 범례+결과값 글자 모두 12px로 통일
    private const double RowGap = 5; // 사용자 요청 : 결과값-범례, 범례-값 사이는 항상 5px

    // 레시피 블록을 누적해서 겹쳐 그린다 - 블록마다 Polyline 1개(Dry=점선/Wet=실선) + 우측 상단
    // 고정 범례에 "Recipe {블록번호}"(N번째 블록 = N번째 줄로 그대로 매칭) + 온도 라벨을 새로 만들어
    // 채운다(과거 블록은 AppState.ChartBlockSeries.Opacity=0.4). Hst 화면과 동일하게, 값(온도)의
    // 오른쪽 끝을 플롯 오른쪽 경계에 고정하고 그 왼쪽에 범례, 다시 그 왼쪽에 결과값(Flux/Permeance/
    // Permeability)을 5px 간격으로 붙여 나열한다 - 블록이 아직 진행 중이라 결과가 없으면(사용자 요청:
    // "블록이 끝나면") 결과값 텍스트는 표시하지 않는다.
    // 값이 바뀔 때마다 전부 다시 그리는 방식이라 단순하지만, 갱신 주기가 sw.md Interval Time
    // (수 초~수십 초) 단위라 성능에 문제되지 않는다.
    private void OnChartUpdated()
    {
        ChtMainSeriesLayer.Children.Clear();
        int row = 0;

        foreach (var series in AppState.Instance.ChartBlocks)
        {
            if (series.RawPoints.Count == 0) continue;
            var pixelPoints = series.RawPoints.Select(rp => AppState.Instance.ChartPointToPixel(rp.TimeSec, rp.PressureBar)).ToList();

            var polyline = new Polyline
            {
                Points = new PointCollection(pixelPoints),
                Stroke = series.Color,
                StrokeThickness = 2,
                Opacity = series.Opacity,
                Fill = null,
            };
            if (!series.IsWet) polyline.StrokeDashArray = new DoubleCollection { 4, 3 }; // Dry=점선, Wet=실선
            ChtMainSeriesLayer.Children.Add(polyline);

            double rowTop = LegendTop + row * LegendRowHeight;

            var valueLabel = new TextBlock
            {
                Text = series.Label,
                FontSize = LegendFontSize,
                FontWeight = FontWeights.Bold,
                Foreground = series.Color,
                Opacity = series.Opacity,
            };
            valueLabel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            // 사용자 요청 : 범례/결과값 블록 전체를 오른쪽 끝 기준에서 10px 왼쪽으로 이동.
            double valueLeft = AppState.Instance.ChartPlotWidth - 10 - valueLabel.DesiredSize.Width;
            Canvas.SetLeft(valueLabel, valueLeft);
            Canvas.SetTop(valueLabel, rowTop);
            ChtMainSeriesLayer.Children.Add(valueLabel);

            var recipeLabel = new TextBlock
            {
                Text = $"Recipe {series.BlockNo}",
                FontSize = LegendFontSize,
                FontWeight = FontWeights.Bold,
                Foreground = series.Color,
                Opacity = series.Opacity,
            };
            recipeLabel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double recipeLeft = valueLeft - RowGap - recipeLabel.DesiredSize.Width;
            Canvas.SetLeft(recipeLabel, recipeLeft);
            Canvas.SetTop(recipeLabel, rowTop);
            ChtMainSeriesLayer.Children.Add(recipeLabel);

            double swatchLeft = recipeLeft - LegendTextOffset;
            var swatch = new Line
            {
                X1 = 0,
                Y1 = 0,
                X2 = LegendSwatchWidth,
                Y2 = 0,
                Stroke = series.Color,
                StrokeThickness = 2,
                Opacity = series.Opacity,
            };
            if (!series.IsWet) swatch.StrokeDashArray = new DoubleCollection { 4, 3 };
            Canvas.SetLeft(swatch, swatchLeft);
            Canvas.SetTop(swatch, rowTop + LegendRowHeight / 2);
            ChtMainSeriesLayer.Children.Add(swatch);

            // 사용자 요청 : 블록이 끝나면(결과값이 계산되면) 범례 바로 왼쪽에 결과값을 표시한다.
            if (AppState.Instance.ChartResultsByBlock.TryGetValue(series.BlockNo, out var r))
            {
                var resultLabel = new TextBlock
                {
                    Text = $"Flux {r.Flux:0.0} Permeance {r.Permeance:0.000} Permeability {r.Permeability:0.0}",
                    FontSize = LegendFontSize,
                    Foreground = new SolidColorBrush(Color.FromRgb(0x44, 0x44, 0x44)), // 사용자 요청 : Hst 화면과 동일한 색
                    Opacity = series.Opacity,
                };
                resultLabel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                Canvas.SetLeft(resultLabel, swatchLeft - RowGap - resultLabel.DesiredSize.Width);
                Canvas.SetTop(resultLabel, rowTop);
                ChtMainSeriesLayer.Children.Add(resultLabel);
            }

            row++;
        }

        // 사용자 요청 : 측정 중 곡선의 현재 끝점 위치에 그 시점의 시간/압력 값을 x,y축에 표기한다.
        // AddChartPoint가 Interval 간격으로 호출될 때마다(WorkEngine) ChartUpdated가 다시 불려 갱신된다.
        // 끝점의 픽셀 좌표는 그 시점(현재)의 축 기준으로 다시 환산한다(축이 늘어날 수 있으므로).
        if (AppState.Instance.HasChartCurrentPoint && AppState.Instance.ChartBlocks.Count > 0)
        {
            var lastSeries = AppState.Instance.ChartBlocks[^1];
            if (lastSeries.RawPoints.Count > 0)
            {
                var (lastT, lastP) = lastSeries.RawPoints[^1];
                var lastPoint = AppState.Instance.ChartPointToPixel(lastT, lastP);

                // 사용자 요청 : 현재 좌표와 x,y축을 점선으로 연결한다.
                var dropToXAxis = new Line
                {
                    X1 = lastPoint.X, Y1 = lastPoint.Y, X2 = lastPoint.X, Y2 = AppState.PlotHeight,
                    Stroke = lastSeries.Color, StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 2, 2 },
                };
                ChtMainSeriesLayer.Children.Add(dropToXAxis);

                var dropToYAxis = new Line
                {
                    X1 = lastPoint.X, Y1 = lastPoint.Y, X2 = 0, Y2 = lastPoint.Y,
                    Stroke = lastSeries.Color, StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 2, 2 },
                };
                ChtMainSeriesLayer.Children.Add(dropToYAxis);

                // 사용자 요청 : 시간/압력 현재값 라벨을 플롯 바깥 여백이 아니라 그래프를 따라 차트 안에
                // 표시한다 - 현재 지점 바로 옆(오른쪽/위쪽)에 붙여서 곡선을 따라 움직이는 것처럼 보이게 한다.
                var timeLabel = new TextBlock
                {
                    Text = TimeSpan.FromSeconds(AppState.Instance.ChartCurrentTimeSec).ToString(@"h\:mm\:ss"),
                    FontSize = LegendFontSize,
                    FontWeight = FontWeights.Bold,
                    Foreground = lastSeries.Color,
                };
                timeLabel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                Canvas.SetLeft(timeLabel, Math.Min(lastPoint.X + 4, AppState.Instance.ChartPlotWidth - timeLabel.DesiredSize.Width));
                Canvas.SetTop(timeLabel, Math.Max(lastPoint.Y - timeLabel.DesiredSize.Height - 4, 0));
                ChtMainSeriesLayer.Children.Add(timeLabel);

                var pressureLabel = new TextBlock
                {
                    Text = AppState.Instance.ChartCurrentPressureBar.ToString("0.0"),
                    FontSize = LegendFontSize,
                    FontWeight = FontWeights.Bold,
                    Foreground = lastSeries.Color,
                };
                pressureLabel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                Canvas.SetLeft(pressureLabel, Math.Min(lastPoint.X + 4, AppState.Instance.ChartPlotWidth - pressureLabel.DesiredSize.Width));
                Canvas.SetTop(pressureLabel, Math.Min(lastPoint.Y + 4, AppState.PlotHeight - pressureLabel.DesiredSize.Height));
                ChtMainSeriesLayer.Children.Add(pressureLabel);
            }
        }
    }
}
