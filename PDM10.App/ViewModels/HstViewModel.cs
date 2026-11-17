using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using ClosedXML.Excel;
using Microsoft.Win32;
using PDM10.App.Common;
using PDM10.App.Data;
using PDM10.App.IO;
using PDM10.App.Services;
using PDM10.App.Views;

namespace PDM10.App.ViewModels;

// 사용자 요청 : USB로 복사 창의 파일 목록 한 줄. 클릭할 때마다 IsSelected가 토글된다(멀티 선택).
public class UsbCopyFileItem : ViewModelBase
{
    public string FileName { get; init; } = "";
    public string FullPath { get; init; } = "";
    private bool _isSelected;
    public bool IsSelected { get => _isSelected; set => SetField(ref _isSelected, value); }
}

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
    public double ChartMaxPressureBar
    {
        get => _chartMaxPressureBar;
        set
        {
            if (SetField(ref _chartMaxPressureBar, value))
            {
                OnPropertyChanged(nameof(ChartMidPressureBar1));
                OnPropertyChanged(nameof(ChartMidPressureBar2));
            }
        }
    }
    // 사용자 요청(Main 화면과 동일하게) : 가로(압력) 점선 격자(1/3, 2/3 높이)에도 각각의 값을 표시한다.
    public double ChartMidPressureBar1 => ChartMaxPressureBar * 2.0 / 3.0;
    public double ChartMidPressureBar2 => ChartMaxPressureBar * 1.0 / 3.0;
    private double _chartMaxTimeSec = 1;
    public double ChartMaxTimeSec
    {
        get => _chartMaxTimeSec;
        set { if (SetField(ref _chartMaxTimeSec, value)) OnPropertyChanged(nameof(ChartMaxTimeLabel)); }
    }
    // 사용자 요청 : 가로축(시간) 값을 초 단위 숫자 대신 시:분:초로 표시.
    public string ChartMaxTimeLabel => TimeSpan.FromSeconds(ChartMaxTimeSec).ToString(@"h\:mm\:ss");

    public ICommand ReloadCommand { get; }
    public ICommand FileOpenCommand { get; }
    public ICommand OpenSelectedPdfCommand { get; }
    public ICommand OpenUsbCopyDialogCommand { get; }
    public ICommand ToggleUsbCopyFileCommand { get; }
    public ICommand ExecuteUsbCopyCommand { get; }
    public ICommand CloseUsbCopyDialogCommand { get; }

    // 사용자 요청 : 왼쪽 패널 상단 A(Data)/B(History-Log) 토글 - A는 기존 실험 목록+차트/엑셀 보기,
    // B는 날짜 목록+그 날짜의 History/Log 보기로 왼쪽 목록과 오른쪽 메인 패널 내용이 함께 바뀐다.
    private bool _isDataMode = true;
    public bool IsDataMode
    {
        get => _isDataMode;
        set
        {
            if (!SetField(ref _isDataMode, value)) return;
            OnPropertyChanged(nameof(IsLogMode));
            OnPropertyChanged(nameof(LeftPanelTitle));
            OnPropertyChanged(nameof(ShowChart));
            OnPropertyChanged(nameof(ShowExcel));
            if (!value) ReloadEventDates();
            else RaiseExcelViewIfNeeded();
        }
    }
    public bool IsLogMode => !IsDataMode;
    public string LeftPanelTitle => IsDataMode ? "History" : "Log";

    // 사용자 요청 : 오른쪽 메인 패널 C(Chart)/D(Excel) 토글 - Data 모드에서만 의미가 있다. Log 모드일
    // 때는 ShowChart/ShowExcel 둘 다 false가 되어(HstView.xaml의 세 영역이 서로 배타적으로) 겹쳐 보이지 않는다.
    private bool _isChartView = true;
    public bool IsChartView
    {
        get => _isChartView;
        set
        {
            if (!SetField(ref _isChartView, value)) return;
            OnPropertyChanged(nameof(IsExcelView));
            OnPropertyChanged(nameof(ShowChart));
            OnPropertyChanged(nameof(ShowExcel));
            RaiseExcelViewIfNeeded();
        }
    }
    public bool IsExcelView => !IsChartView;
    public bool ShowChart => IsDataMode && IsChartView;
    public bool ShowExcel => IsDataMode && IsExcelView;

    public ICommand ShowDataModeCommand { get; }
    public ICommand ShowLogModeCommand { get; }
    public ICommand ShowChartViewCommand { get; }
    public ICommand ShowExcelViewCommand { get; }

    // 사용자 요청 : Excel 보기(D)는 기존에 구현한 XlsxViewerWindow(팝업)와 같은 방식(시트별 DataGrid)을
    // 재사용하되 chart 크기에 맞게 화면 안에 임베드한다 - 실제 TabControl 구성은 HstView.xaml.cs가
    // XlsxSheetViewerBuilder로 수행하므로, 여기서는 "지금 보여줘야 할 경로"만 이벤트로 알려준다.
    public event Action<string?>? ExcelViewRequested;
    private string? _currentXlsxPath;
    private void RaiseExcelViewIfNeeded()
    {
        if (IsDataMode && IsExcelView) ExcelViewRequested?.Invoke(_currentXlsxPath);
    }

    // 사용자 요청 : History/Log(B) - 왼쪽은 이벤트가 있었던 날짜 목록, 오른쪽은 그 날짜의 이벤트를
    // 시간순으로 "HH:mm:ss  내용" 형식으로 보여준다.
    public ObservableCollection<string> EventDates { get; } = new();
    private string? _selectedEventDate;
    public string? SelectedEventDate
    {
        get => _selectedEventDate;
        set { if (SetField(ref _selectedEventDate, value)) LoadEventsForDate(); }
    }
    public ObservableCollection<string> EventLogLines { get; } = new();

    // 사용자 요청 : D:\Result의 xlsx/pdf 파일을 USB(C/D를 제외한 드라이브)로 복사하는 화면 - 파일은
    // 클릭할 때마다 선택/해제가 토글된다(멀티 선택). USB가 꽂히면(UsbWatcher) 자동으로도 이 창이 뜬다.
    private bool _usbCopyDialogVisible;
    public bool UsbCopyDialogVisible { get => _usbCopyDialogVisible; set => SetField(ref _usbCopyDialogVisible, value); }
    public ObservableCollection<UsbCopyFileItem> UsbCopyFiles { get; } = new();
    private string _usbCopyStatusText = "";
    public string UsbCopyStatusText { get => _usbCopyStatusText; set => SetField(ref _usbCopyStatusText, value); }

    public HstViewModel()
    {
        ReloadCommand = new RelayCommand(_ => { if (IsDataMode) ReloadList(); else ReloadEventDates(); });
        FileOpenCommand = new RelayCommand(_ => OnFileOpen());
        OpenSelectedPdfCommand = new RelayCommand(_ => OnOpenSelectedPdf());
        OpenUsbCopyDialogCommand = new RelayCommand(_ => OpenUsbCopyDialog());
        ToggleUsbCopyFileCommand = new RelayCommand(p => { if (p is UsbCopyFileItem item) item.IsSelected = !item.IsSelected; });
        ExecuteUsbCopyCommand = new RelayCommand(_ => _ = ExecuteUsbCopyAsync());
        CloseUsbCopyDialogCommand = new RelayCommand(_ => UsbCopyDialogVisible = false);
        ShowDataModeCommand = new RelayCommand(_ => IsDataMode = true);
        ShowLogModeCommand = new RelayCommand(_ => IsDataMode = false);
        ShowChartViewCommand = new RelayCommand(_ => IsChartView = true);
        ShowExcelViewCommand = new RelayCommand(_ => IsChartView = false);
        // 사용자 요청 : USB가 꽂히면 자동으로 이 창을 띄운다(복사 아이콘을 누른 것과 같은 효과) -
        // 화면 전환 자체는 MainViewModel이 같은 이벤트를 구독해 담당한다.
        AppState.Instance.UsbInserted += OpenUsbCopyDialog;
        ReloadList();
    }

    // ui.pdf btn_hstUsbCopy : D:\Result의 xlsx/pdf 파일 목록을 보여주고 선택한 파일을 USB로 복사한다.
    private void OpenUsbCopyDialog()
    {
        FilePaths.EnsureFolders();
        UsbCopyFiles.Clear();
        if (Directory.Exists(FilePaths.OutputDir))
        {
            var files = Directory.EnumerateFiles(FilePaths.OutputDir)
                .Where(f => f.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(f => f); // 파일명 앞자리가 날짜(yyMMdd)라 최신이 위로 온다.
            foreach (var f in files)
                UsbCopyFiles.Add(new UsbCopyFileItem { FileName = Path.GetFileName(f), FullPath = f });
        }
        UsbCopyStatusText = "";
        UsbCopyDialogVisible = true;
    }

    // 사용자 요청 : USB = C/D를 제외한 드라이브. 여러 개가 꽂혀 있으면 먼저 찾은 것을 쓴다.
    private static DriveInfo? FindUsbDrive() => DriveInfo.GetDrives().FirstOrDefault(d =>
        d.IsReady && d.DriveType == DriveType.Removable &&
        char.ToUpperInvariant(d.Name[0]) != 'C' && char.ToUpperInvariant(d.Name[0]) != 'D');

    // 사용자 요청 : 선택한 파일들을 USB 루트의 "Result" 하위 폴더로 복사한다(실제 파일 복사는 백그라운드
    // 스레드에서 - UI 스레드가 멈추지 않도록).
    private async Task ExecuteUsbCopyAsync()
    {
        var selected = UsbCopyFiles.Where(f => f.IsSelected).ToList();
        if (selected.Count == 0)
        {
            Views.CustomMessageBox.Show("복사할 파일을 선택하세요.", "USB로 복사", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var drive = FindUsbDrive();
        if (drive == null)
        {
            Views.CustomMessageBox.Show("USB 드라이브를 찾을 수 없습니다.", "USB로 복사", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        UsbCopyStatusText = "복사 중...";
        string destDir = Path.Combine(drive.RootDirectory.FullName, "Result");
        int okCount = 0, failCount = 0;
        await Task.Run(() =>
        {
            try { Directory.CreateDirectory(destDir); } catch { /* 아래 개별 복사에서 실패로 집계 */ }
            foreach (var item in selected)
            {
                try { File.Copy(item.FullPath, Path.Combine(destDir, item.FileName), overwrite: true); okCount++; }
                catch { failCount++; }
            }
        });
        UsbCopyStatusText = failCount == 0
            ? $"{okCount}개 파일을 {drive.Name} Result 폴더에 복사했습니다."
            : $"{okCount}개 복사 완료, {failCount}개 실패.";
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

    private void OnOpenSelectedPdf()
    {
        var exp = SelectedExperiment;
        if (exp == null)
        {
            Views.CustomMessageBox.Show("Select a measurement first.", "PDF Result", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        string pdfPath = FilePaths.OutputPdfPath(exp.RawFile);
        if (!File.Exists(pdfPath))
        {
            Views.CustomMessageBox.Show(
                $"The PDF result for this measurement was not found:\n{pdfPath}",
                "PDF Result", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try { new PdfViewerWindow(pdfPath).Show(); }
        catch (Exception ex)
        {
            Views.CustomMessageBox.Show($"Could not open the PDF result: {ex.Message}", "PDF Result", MessageBoxButton.OK, MessageBoxImage.Error);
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
        _currentXlsxPath = path;
        RaiseExcelViewIfNeeded();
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
            _currentXlsxPath = null;
            RaiseExcelViewIfNeeded();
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
        _currentXlsxPath = FilePaths.OutputXlsxPath(exp.RawFile);
        RaiseExcelViewIfNeeded();

        SeriesUpdated?.Invoke();
    }

    // 사용자 요청 : History/Log(B) 왼쪽 목록 - 이벤트가 기록된 날짜만 최신순으로 보여준다.
    private void ReloadEventDates()
    {
        var keepDate = SelectedEventDate;
        EventDates.Clear();
        foreach (var d in MeasurementRepository.GetEventDates()) EventDates.Add(d);
        SelectedEventDate = keepDate != null && EventDates.Contains(keepDate) ? keepDate : EventDates.FirstOrDefault();
    }

    // 사용자 요청 : 기록은 맨 앞에 시간을, 그 뒤에 내용을 표시한다.
    private void LoadEventsForDate()
    {
        EventLogLines.Clear();
        if (SelectedEventDate == null) return;
        foreach (var e in MeasurementRepository.GetEventsByDate(SelectedEventDate))
            EventLogLines.Add($"{e.OccurredAt:HH:mm:ss}  {e.Message}");
    }

}
