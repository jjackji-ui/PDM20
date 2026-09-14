using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PDM10.App.Reports;

// report_1~3.pdf 샘플의 라인 차트(Figure)를 WPF DrawingVisual로 직접 그려 PNG로 래스터화한다.
// MigraDoc 내장 Chart 객체는 카테고리 X축만 지원해 블록별로 길이가 다른 압력감쇠 곡선을 그리기 어려워 사용하지 않는다.
public static class ChartRenderer
{
    public record ChartSeries(string Name, Color Color, List<(double X, double Y)> Points, bool ShowMarkers = true, bool ShowValueLabels = false, bool Dashed = false);
    public record HBand(double Lo, double Hi, Color Color);
    public record HLine(double Y, Color Color, string Label);

    public static byte[] RenderLineChart(
        string title, string xAxisLabel, string yAxisLabel,
        List<ChartSeries> series,
        double? xMin = null, double? xMax = null, double? yMin = null, double? yMax = null,
        List<HBand>? bands = null, List<HLine>? hLines = null,
        int widthPx = 760, int heightPx = 440)
    {
        const double marginLeft = 70, marginRight = 30, marginTop = 40, marginBottom = 60;
        double plotW = widthPx - marginLeft - marginRight;
        double plotH = heightPx - marginTop - marginBottom;

        var allPts = series.SelectMany(s => s.Points).ToList();
        double dataXMin = allPts.Count > 0 ? allPts.Min(p => p.X) : 0;
        double dataXMax = allPts.Count > 0 ? allPts.Max(p => p.X) : 1;
        double dataYMin = allPts.Count > 0 ? Math.Min(0, allPts.Min(p => p.Y)) : 0;
        double dataYMax = allPts.Count > 0 ? allPts.Max(p => p.Y) : 1;
        if (bands != null) foreach (var b in bands) { dataYMin = Math.Min(dataYMin, b.Lo); dataYMax = Math.Max(dataYMax, b.Hi); }
        if (hLines != null) foreach (var h in hLines) dataYMax = Math.Max(dataYMax, h.Y);

        double x0 = xMin ?? dataXMin;
        double x1 = xMax ?? dataXMax;
        double y0 = yMin ?? dataYMin;
        double y1 = yMax ?? (dataYMax * 1.15);
        if (x1 - x0 < 1e-9) x1 = x0 + 1;
        if (y1 - y0 < 1e-9) y1 = y0 + 1;

        double MapX(double x) => marginLeft + (x - x0) / (x1 - x0) * plotW;
        double MapY(double y) => marginTop + plotH - (y - y0) / (y1 - y0) * plotH;

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, widthPx, heightPx));

            var axisPen = new Pen(Brushes.Black, 1.2);
            var gridPen = new Pen(new SolidColorBrush(Color.FromRgb(225, 225, 225)), 1);

            // 창(window) 음영 밴드
            if (bands != null)
                foreach (var b in bands)
                {
                    var rect = new Rect(new Point(marginLeft, MapY(b.Hi)), new Point(marginLeft + plotW, MapY(b.Lo)));
                    dc.DrawRectangle(new SolidColorBrush(b.Color) { Opacity = 0.35 }, null, rect);
                }

            // Y축 눈금/그리드
            string yFmt = AxisFormat(y1 - y0);
            int yTicks = 5;
            for (int i = 0; i <= yTicks; i++)
            {
                double y = y0 + (y1 - y0) * i / yTicks;
                double py = MapY(y);
                dc.DrawLine(gridPen, new Point(marginLeft, py), new Point(marginLeft + plotW, py));
                DrawText(dc, y.ToString(yFmt, CultureInfo.InvariantCulture), marginLeft - 8, py, 10, HAlign.Right, VAlign.Middle);
            }
            // X축 눈금
            string xFmt = AxisFormat(x1 - x0);
            // 버그 수정 : series 자체가 비어있으면(레시피 목표 미달성 등으로 결과 0개) .Max()가
            // "Sequence contains no elements"로 죽는다 - 시리즈가 없으면 눈금 개수만 기본값(2)으로 둔다.
            int xTicks = series.Count > 0 ? Math.Min(8, Math.Max(2, series.Max(s => s.Points.Count))) : 2;
            for (int i = 0; i <= xTicks; i++)
            {
                double x = x0 + (x1 - x0) * i / xTicks;
                double px = MapX(x);
                DrawText(dc, x.ToString(xFmt, CultureInfo.InvariantCulture), px, marginTop + plotH + 8, 10, HAlign.Center, VAlign.Top);
            }

            // 기준 수평선 (LFL 등)
            if (hLines != null)
                foreach (var h in hLines)
                {
                    double py = MapY(h.Y);
                    var dashPen = new Pen(new SolidColorBrush(h.Color), 1.4) { DashStyle = new DashStyle(new double[] { 4, 3 }, 0) };
                    dc.DrawLine(dashPen, new Point(marginLeft, py), new Point(marginLeft + plotW, py));
                    DrawText(dc, h.Label, marginLeft + plotW - 4, py - 4, 10, HAlign.Right, VAlign.Bottom, h.Color);
                }

            // 축 테두리
            dc.DrawLine(axisPen, new Point(marginLeft, marginTop), new Point(marginLeft, marginTop + plotH));
            dc.DrawLine(axisPen, new Point(marginLeft, marginTop + plotH), new Point(marginLeft + plotW, marginTop + plotH));

            // 데이터 시리즈
            foreach (var s in series)
            {
                var pts = s.Points.OrderBy(p => p.X).ToList();
                if (pts.Count == 0) continue;
                var brush = new SolidColorBrush(s.Color);
                var pen = new Pen(brush, 2.2);
                if (s.Dashed) pen.DashStyle = new DashStyle(new double[] { 5, 3 }, 0);

                for (int i = 0; i < pts.Count - 1; i++)
                    dc.DrawLine(pen, new Point(MapX(pts[i].X), MapY(pts[i].Y)), new Point(MapX(pts[i + 1].X), MapY(pts[i + 1].Y)));

                if (s.ShowMarkers)
                    foreach (var p in pts)
                        dc.DrawEllipse(brush, null, new Point(MapX(p.X), MapY(p.Y)), 3.5, 3.5);

                if (s.ShowValueLabels)
                    foreach (var p in pts)
                        DrawText(dc, p.Y.ToString("0.##", CultureInfo.InvariantCulture), MapX(p.X), MapY(p.Y) - 10, 10, HAlign.Center, VAlign.Bottom, s.Color);
            }

            // 범례 (2개 이상 시리즈일 때만)
            if (series.Count > 1)
            {
                double lx = marginLeft + 10, ly = marginTop + 6;
                foreach (var s in series)
                {
                    dc.DrawLine(new Pen(new SolidColorBrush(s.Color), 2.2), new Point(lx, ly + 5), new Point(lx + 18, ly + 5));
                    DrawText(dc, s.Name, lx + 22, ly, 10, HAlign.Left, VAlign.Middle);
                    ly += 15;
                }
            }

            // 제목/축 라벨
            DrawText(dc, title, widthPx / 2.0, 8, 13, HAlign.Center, VAlign.Top, Color.FromRgb(0x1f, 0x4e, 0x8c), bold: true);
            DrawText(dc, xAxisLabel, marginLeft + plotW / 2.0, heightPx - 18, 11, HAlign.Center, VAlign.Top);
            DrawRotatedText(dc, yAxisLabel, 14, marginTop + plotH / 2.0, 11);
        }

        var rtb = new RenderTargetBitmap(widthPx, heightPx, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    // 축 범위가 1보다 훨씬 작을 때(예: 시뮬레이션 분/시간 단위 압력감쇠 곡선) "0.#" 고정 포맷은 모든 눈금이 "0"으로 뭉개진다.
    private static string AxisFormat(double range)
    {
        if (range <= 0) return "0.##";
        int decimals = Math.Clamp(2 - (int)Math.Floor(Math.Log10(range)), 0, 4);
        return "0." + new string('#', decimals);
    }

    private enum HAlign { Left, Center, Right }
    private enum VAlign { Top, Middle, Bottom }

    private static void DrawText(DrawingContext dc, string text, double x, double y, double size, HAlign h, VAlign v, Color? color = null, bool bold = false)
    {
        var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal),
            size, new SolidColorBrush(color ?? Colors.Black), 1.0);
        double dx = h == HAlign.Center ? -ft.Width / 2 : h == HAlign.Right ? -ft.Width : 0;
        double dy = v == VAlign.Middle ? -ft.Height / 2 : v == VAlign.Bottom ? -ft.Height : 0;
        dc.DrawText(ft, new Point(x + dx, y + dy));
    }

    private static void DrawRotatedText(DrawingContext dc, string text, double x, double y, double size)
    {
        var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
            size, Brushes.Black, 1.0);
        dc.PushTransform(new RotateTransform(-90, x, y));
        dc.DrawText(ft, new Point(x - ft.Width / 2, y - ft.Height / 2));
        dc.Pop();
    }
}
