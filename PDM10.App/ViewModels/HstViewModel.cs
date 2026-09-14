using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using ClosedXML.Excel;
using Microsoft.Win32;
using PDM10.App.Common;
using PDM10.App.Data;
using PDM10.App.IO;
using PDM10.App.Reports;
using PDM10.App.Views;

namespace PDM10.App.ViewModels;

// userC_Hst : cht_Hst(과거 결과 그래프) + 실험 목록 + PDF 재출력 (ui.md userC_Hst 절)
public class HstViewModel : ViewModelBase
{
    // HstView.xaml의 cht_Hst 내부 차트 Canvas(SeriesCanvas)와 반드시 일치해야 함.
    // 사용자 요청으로 측정 이력 목록 폭을 줄인 만큼 cht_Hst를 넓히면서 차트 폭도 800->680으로, 이후
    // cht_Hst 카드 안에 여유있게 들어오도록 680->660으로 줄였다가, 다시 가로 20px/세로 10px 줄였다
    // (660x480 -> 640x470).
    public const double PlotWidth = 640;
    public const double PlotHeight = 470;

    private static readonly Color[] Palette =
    {
        Color.FromRgb(0x25, 0x63, 0xeb), Color.FromRgb(0x22, 0x8b, 0x22),
        Color.FromRgb(0xe6, 0x8a, 0x00), Color.FromRgb(0xb0, 0x30, 0x60),
    };

    // 사용자 요청 : Main 화면(cht_Main)처럼 Dry는 점선으로 표기(HstView.xaml.cs에서 IsWet 참고).
    // BlockNo는 범례에 "Recipe {BlockNo}"를 온도 앞에 표시하는 데 쓰인다(N번째 블록 = N번째 줄).
    public record ChartSeries(int BlockNo, string Label, Color Color, List<Point> Points, bool IsWet);

    public ObservableCollection<ExperimentRecord> Experiments { get; } = new();
    public List<ChartSeries> Series { get; private set; } = new();
    // 사용자 요청 : 블록별 결과값(Flux/Permeance/Permeability)을 범례("Recipe N")와 같은 줄(Y좌표)에
    // 맞춰 표시하기 위해, HstView.xaml.cs가 Series를 순회하며 같은 행에서 BlockNo로 조회해 쓴다.
    public Dictionary<int, (double Flux, double Permeance, double Permeability)> ResultsByBlock { get; private set; } = new();
    public event Action? SeriesUpdated;

    private ExperimentRecord? _selectedExperiment;
    public ExperimentRecord? SelectedExperiment
    {
        get => _selectedExperiment;
        set { if (SetField(ref _selectedExperiment, value)) LoadSelected(); }
    }

    private string _summaryText = "실험을 선택하세요.";
    public string SummaryText { get => _summaryText; set => SetField(ref _summaryText, value); }

    // 사용자 요청 : Main 화면(cht_Main)처럼 차트 가로선(압력)/세로선(시간) 축에 값을 표시한다.
    // LoadSelected/LoadFromXlsxFile에서 그래프 스케일 계산에 쓰는 max값과 같은 값을 그대로 노출한다.
    private double _chartMaxPressureBar = 1;
    public double ChartMaxPressureBar { get => _chartMaxPressureBar; set => SetField(ref _chartMaxPressureBar, value); }
    private double _chartMaxTimeSec = 1;
    public double ChartMaxTimeSec
    {
        get => _chartMaxTimeSec;
        set { if (SetField(ref _chartMaxTimeSec, value)) OnPropertyChanged(nameof(ChartMaxTimeLabel)); }
    }
    // 사용자 요청 : 가로축(시간) 값을 초 단위 숫자 대신 시:분:초로 표시.
    public string ChartMaxTimeLabel => TimeSpan.FromSeconds(ChartMaxTimeSec).ToString(@"h\:mm\:ss");

    public ICommand ReloadCommand { get; }
    public ICommand ReprintPdfCommand { get; }
    public ICommand FileOpenCommand { get; }

    public HstViewModel()
    {
        ReloadCommand = new RelayCommand(_ => ReloadList());
        ReprintPdfCommand = new RelayCommand(_ => ReprintPdf(), _ => SelectedExperiment != null);
        FileOpenCommand = new RelayCommand(_ => OnFileOpen());
        ReloadList();
    }

    // ui.pdf btn_hstFileOpen : \Output 폴더에서 출력.xlsx를 직접 열어 raw 데이터를 조회(DB 목록과 별개의 보조 경로).
    // DB에 없는(다른 장비/백업 등) 결과 파일도 열람할 수 있도록 하되, xlsx에는 org_name/operator 같은
    // 실험 헤더 정보가 없어(sw.md 3시트 구성) 요약문은 파일명/레시피 조건/결과값만으로 구성한다.
    private void OnFileOpen()
    {
        FilePaths.EnsureFolders();
        var dlg = new OpenFileDialog
        {
            InitialDirectory = FilePaths.OutputDir,
            Filter = "출력 파일 (*.xlsx)|*.xlsx",
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            LoadFromXlsxFile(dlg.FileName);
        }
        catch (Exception ex)
        {
            Views.CustomMessageBox.Show($"파일을 여는 중 오류가 발생했습니다: {ex.Message}", "btn_hstFileOpen", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void LoadFromXlsxFile(string path)
    {
        using var wb = new XLWorkbook(path);
        var recipeWs = wb.Worksheet("recipe");
        var rawWs = wb.Worksheet("raw");
        var resultWs = wb.Worksheet("result");

        // recipe 시트 : 사용자 요청으로 1~6행에 Rcp 화면 라벨(Recipe Name~Manufacturer, 1열=라벨/2열=값),
        // 7행 공백, 8행=블록 테이블 헤더, 9행부터 블록 데이터, 마지막 행 1열=EOF(OutputWorkbook.Save 참고).
        if (recipeWs.Cell(4, 2).IsEmpty()) throw new InvalidDataException("recipe 시트가 비어 있습니다.");
        int intervalSec = recipeWs.Cell(4, 2).GetValue<int>(); // Interval Time = 4행
        var blocks = new List<(int BlockNo, int TempC, double PressureBar, bool IsWet)>();
        int rr = 9;
        while (true)
        {
            var idxCell = recipeWs.Cell(rr, 1);
            if (idxCell.IsEmpty() || idxCell.GetString().Equals("EOF", StringComparison.OrdinalIgnoreCase)) break;
            blocks.Add((idxCell.GetValue<int>(), recipeWs.Cell(rr, 2).GetValue<int>(), recipeWs.Cell(rr, 3).GetValue<double>(),
                recipeWs.Cell(rr, 4).GetString() == "Wet"));
            rr++;
        }

        // raw 시트 : 블록 경계 표시가 없어(sw.md) index가 0으로 되돌아가는 지점을 블록 구분으로 사용
        var rawRows = new List<(int Index, double Pressure)>();
        int r2 = 2;
        while (true)
        {
            var idxCell = rawWs.Cell(r2, 1);
            if (idxCell.IsEmpty()) break;
            rawRows.Add((idxCell.GetValue<int>(), rawWs.Cell(r2, 4).GetValue<double>()));
            r2++;
        }
        var rawByBlock = new List<List<(int Index, double Pressure)>>();
        List<(int, double)>? current = null;
        foreach (var row in rawRows)
        {
            if (row.Index == 0 || current == null) { current = new List<(int, double)>(); rawByBlock.Add(current); }
            current.Add(row);
        }

        // result 시트 : 사용자 요청으로 1열에 index가 추가되어 나머지 컬럼이 한 칸씩 밀렸다
        // (block_no는 9번째 컬럼). OutputWorkbook.Save 참고.
        var resultByBlock = new Dictionary<int, (double Flux, double Permeance, double Permeability)>();
        int r3 = 2;
        while (true)
        {
            var idxCell = resultWs.Cell(r3, 1);
            if (idxCell.IsEmpty()) break;
            int blockNo = resultWs.Cell(r3, 9).GetValue<int>();
            resultByBlock[blockNo] = (resultWs.Cell(r3, 2).GetValue<double>(), resultWs.Cell(r3, 3).GetValue<double>(), resultWs.Cell(r3, 4).GetValue<double>());
            r3++;
        }

        double maxTimeSec = 1, maxPressureBar = 1;
        foreach (var series in rawByBlock)
        {
            if (series.Count == 0) continue;
            maxTimeSec = Math.Max(maxTimeSec, (series.Count - 1) * (double)intervalSec);
            maxPressureBar = Math.Max(maxPressureBar, series.Max(p => p.Pressure));
        }
        maxPressureBar *= 1.1;
        ChartMaxTimeSec = maxTimeSec;
        ChartMaxPressureBar = maxPressureBar;

        Series = new List<ChartSeries>();
        for (int i = 0; i < blocks.Count && i < rawByBlock.Count; i++)
        {
            var rows = rawByBlock[i];
            if (rows.Count == 0) continue;
            var pts = new List<Point>(rows.Count);
            for (int k = 0; k < rows.Count; k++)
            {
                double x = Math.Clamp(k * intervalSec / maxTimeSec, 0, 1) * PlotWidth;
                double y = PlotHeight - Math.Clamp(rows[k].Pressure / maxPressureBar, 0, 1) * PlotHeight;
                pts.Add(new Point(x, y));
            }
            Series.Add(new ChartSeries(blocks[i].BlockNo, $"{blocks[i].TempC}℃/{blocks[i].PressureBar:0.#}bar", Palette[i % Palette.Length], pts, blocks[i].IsWet));
        }

        ResultsByBlock = resultByBlock;
        SummaryText = $"[파일에서 열람] {Path.GetFileNameWithoutExtension(path)}";
        SeriesUpdated?.Invoke();
    }

    public void ReloadList()
    {
        var keepExpId = SelectedExperiment?.ExpId;
        Experiments.Clear();
        foreach (var e in ExperimentRepository.ListAll()) Experiments.Add(e);
        // 사용자 요청 : Hst 화면을 시작할 때(선택된 실험이 없으면) 가장 최근(마지막) 작업 결과를
        // 자동으로 보여준다. ExperimentRepository.ListAll()이 rowid DESC(삽입 순서 역순)로 정렬해
        // 반환하므로 첫 항목이 최신이다.
        SelectedExperiment = keepExpId == null
            ? Experiments.FirstOrDefault()
            : Experiments.FirstOrDefault(e => e.ExpId == keepExpId);
    }

    private void LoadSelected()
    {
        Series = new List<ChartSeries>();
        var exp = SelectedExperiment;
        if (exp == null)
        {
            SummaryText = "실험을 선택하세요.";
            ResultsByBlock = new();
            ChartMaxTimeSec = 1;
            ChartMaxPressureBar = 1;
            SeriesUpdated?.Invoke();
            return;
        }

        var blocks = MeasurementRepository.GetRecipeBlocks(exp.ExpId);
        var results = MeasurementRepository.GetResults(exp.ExpId);
        var rawByBlock = MeasurementRepository.GetRawLog(exp.ExpId)
            .GroupBy(r => r.BlockNo)
            .ToDictionary(g => g.Key, g => g.OrderBy(r => r.SeqIndex).ToList());

        double maxTimeSec = 1, maxPressureBar = 1;
        foreach (var b in blocks)
        {
            if (!rawByBlock.TryGetValue(b.BlockNo, out var rows) || rows.Count == 0) continue;
            maxTimeSec = Math.Max(maxTimeSec, (rows.Count - 1) * (double)exp.IntervalS);
            maxPressureBar = Math.Max(maxPressureBar, rows.Max(r => r.PressureBar));
        }
        maxPressureBar *= 1.1;
        ChartMaxTimeSec = maxTimeSec;
        ChartMaxPressureBar = maxPressureBar;

        for (int i = 0; i < blocks.Count; i++)
        {
            var b = blocks[i];
            if (!rawByBlock.TryGetValue(b.BlockNo, out var rows) || rows.Count == 0) continue;
            var pts = new List<Point>(rows.Count);
            for (int k = 0; k < rows.Count; k++)
            {
                double x = Math.Clamp(k * exp.IntervalS / maxTimeSec, 0, 1) * PlotWidth;
                double y = PlotHeight - Math.Clamp(rows[k].PressureBar / maxPressureBar, 0, 1) * PlotHeight;
                pts.Add(new Point(x, y));
            }
            Series.Add(new ChartSeries(b.BlockNo, $"{b.TempC}℃/{b.PressureBar:0.#}bar", Palette[i % Palette.Length], pts, b.IsWet));
        }

        ResultsByBlock = results.ToDictionary(r => r.BlockNo, r => (r.FluxUmolM2S, r.PermeanceGpu, r.PermeabilityBarrer));
        SummaryText = $"{exp.RecipeName} ({exp.MembraneName}) | {exp.OrgName} | {exp.Operator} | {exp.ExpDate}";

        SeriesUpdated?.Invoke();
    }

    // ui.md userC_Hst : "선택한 실험의 PDF 리포트를 다시 생성/출력(재출력)하는 기능"
    private void ReprintPdf()
    {
        var exp = SelectedExperiment;
        if (exp == null) return;
        try
        {
            var blocks = MeasurementRepository.GetRecipeBlocks(exp.ExpId);
            var results = MeasurementRepository.GetResults(exp.ExpId);
            var rawByBlock = MeasurementRepository.GetRawLog(exp.ExpId)
                .GroupBy(r => r.BlockNo)
                .ToDictionary(g => g.Key, g => g.OrderBy(r => r.SeqIndex).ToList());

            var recipe = new RecipeData
            {
                Name = exp.RecipeName,
                ThicknessUm = exp.ThicknessUm,
                IntervalSec = exp.IntervalS,
                MaterialType = exp.MaterialType,
                Manufacturer = exp.Manufacturer,
                Blocks = blocks.Select(b => new RecipeBlockData { Index = b.BlockNo, Temperature = b.TempC, Pressure = b.PressureBar, IsWet = b.IsWet }).ToList(),
            };

            var series = new List<BlockSeries>();
            foreach (var b in blocks)
            {
                var t = new List<double>();
                var p = new List<double>();
                if (rawByBlock.TryGetValue(b.BlockNo, out var rows))
                    foreach (var row in rows) { t.Add(row.SeqIndex * (double)exp.IntervalS); p.Add(row.PressureBar); }
                series.Add(new BlockSeries(b.BlockNo, b.TempC, t, p));
            }

            var pdfPath = FilePaths.OutputPdfPath(exp.RawFile);
            PdfReportBuilder.Build(pdfPath, exp, recipe, results, series);
            // 사용자 요청 : PDF 리더가 없는 PC에서도 볼 수 있도록 외부 프로그램 대신 앱 안의 뷰어 창을 연다.
            new PdfViewerWindow(pdfPath).Show();
        }
        catch (Exception ex)
        {
            Views.CustomMessageBox.Show($"PDF 재출력 중 오류가 발생했습니다: {ex.Message}", "PDF 재출력", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
