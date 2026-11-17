using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using PDM10.App.Calc;
using PDM10.App.Common;
using PDM10.App.Data;
using PDM10.App.Hardware;
using PDM10.App.IO;
using PDM10.App.ViewModels;

namespace PDM10.App.Services;

// userC_DT LED(스택라이트) 상태 : io.md 기준 DO06=R/DO07=G/DO08=B RGB 조합이라
// Yellow는 별도 채널이 아니라 Red+Green을 동시에 켜서 만든다(AppState.LedStatus 참고).
public enum DtLedStatus { Off, Red, Green, Yellow, Blue }

// 화면 간 공유 상태 (현재 로드된 recipe + Work Start 진행 중 실시간 측정값).
// mainWin의 pn_Rcp/pn_subRcp/cht_Main, userC_Rcp가 모두 이 인스턴스를 참조한다.
public class AppState : ViewModelBase
{
    public static AppState Instance { get; } = new();

    public AppState()
    {
        // 사용자 요청 : 가스 Auto 모드(GasAutoMode)가 켜져 있을 때만 DT 화면에서 N2/H2 밸브를 열면
        // Tank Pressure 입력값(SetTankPressure)을 목표로 WorkEngine의 예측식(recipe 측정과 동일한
        // 캘리브레이션 곡선)이 계산한 시간만큼 열렸다가 자동으로 닫히고, Cell 밸브는 Cell Pressure
        // 입력값(SetCellPressure)을 목표로 Main 화면 recipe 측정과 같은 방식(Tank를 H2로 채우고
        // Cell을 열어 평형)으로 동작한다. Auto 모드가 꺼져 있으면(기본값) 전부 단순 수동 토글 -
        // 눌러서 열리면 열린 상태, 닫히면 닫힌 상태를 그대로 유지한다.
        ToggleN2Command = new RelayCommand(_ => OnToggleN2Predictive());
        ToggleH2Command = new RelayCommand(_ => OnToggleH2Predictive());
        ToggleCellCommand = new RelayCommand(_ => OnToggleCellPredictive());
        ToggleRecipePanelCommand = new RelayCommand(_ => IsRecipePanelExpanded = !IsRecipePanelExpanded);
        ToggleGasAutoModeCommand = new RelayCommand(_ => GasAutoMode = !GasAutoMode);
        ToggleVentCommand = new RelayCommand(_ => VentOn = !VentOn);
        ToggleFanCommand = new RelayCommand(_ => FanOn = !FanOn);
        // IoMonitor 채널별 배선 테스트용 원시 On/Off(R/G/B 독립).
        ToggleRdCommand = new RelayCommand(_ => LedRd = !LedRd);
        ToggleGnCommand = new RelayCommand(_ => LedGn = !LedGn);
        ToggleBlueCommand = new RelayCommand(_ => LedBlue = !LedBlue);
        // 메인화면 3버튼(Red/Green/Yellow) - 같은 걸 다시 누르면 Off, 다른 걸 누르면 그 상태로 전환(상호배타).
        SelectLedRedCommand = new RelayCommand(_ => LedStatus = LedStatus == DtLedStatus.Red ? DtLedStatus.Off : DtLedStatus.Red);
        SelectLedGreenCommand = new RelayCommand(_ => LedStatus = LedStatus == DtLedStatus.Green ? DtLedStatus.Off : DtLedStatus.Green);
        SelectLedYellowCommand = new RelayCommand(_ => LedStatus = LedStatus == DtLedStatus.Yellow ? DtLedStatus.Off : DtLedStatus.Yellow);
        SelectLedBlueCommand = new RelayCommand(_ => LedStatus = LedStatus == DtLedStatus.Blue ? DtLedStatus.Off : DtLedStatus.Blue);
        // ui2.pdf: key_pad는 tb_dtTemp/tb_dtWP 오른쪽에 표시하되, 화면을 벗어나면 위쪽으로 붙인다.
        // tb_dtTemp(529,416,41x25) 오른쪽은 y+25-263(팝업 높이)로 위로 붙여야 626 밑변이 화면(600) 안에 들어온다.
        // 사용자 요청 : 키패드를 열 때 KeypadInput을 빈 문자열로 시작하면 현재값이 순간적으로 사라져
        // 보였다(TempDisplayText 등이 KeypadVisible일 때 KeypadInput을 그대로 보여주므로) - 현재값을
        // 그대로 채워서 열고, 지우고 싶으면 C(clear) 버튼을 쓰도록 한다.
        // 사용자 요청 : 키패드를 열 때 현재값을 미리 채워두지 않고 항상 빈 상태로 시작한다(Enter를
        // 눌러야 반영, 다른 곳을 누르면 반영 없이 닫힘 - CloseKeypadCommand/바깥 클릭 오버레이 참고).
        // 사용자 요청(전체 브랜치 리뷰 반영) : PID 구간 오토튜닝 중에는 DT 화면에서 별도로 온도를
        // 손대지 못하게 막는다(오토튜닝이 SV/RUN을 직접 제어하는 중이라 충돌 방지).
        OpenTempKeypadCommand = new RelayCommand(_ => { KeypadTarget = "Temp"; KeypadInput = ""; KeypadLeft = 578; KeypadTop = 178; KeypadVisible = true; }, _ => !IsPidTuningInProgress);
        OpenPumpKeypadCommand = new RelayCommand(_ => { KeypadTarget = "Pump"; KeypadInput = ""; KeypadLeft = 209; KeypadTop = 309; KeypadVisible = true; });
        OpenKeypadCommand = new RelayCommand(p => { KeypadTarget = (string)p!; KeypadInput = ""; KeypadLeft = 368; KeypadTop = 168; KeypadVisible = true; });
        KeypadDigitCommand = new RelayCommand(p => KeypadInput += (string)p!);
        KeypadClearCommand = new RelayCommand(_ => KeypadInput = "");
        KeypadBackspaceCommand = new RelayCommand(_ => KeypadInput = KeypadInput.Length > 0 ? KeypadInput[..^1] : KeypadInput);
        KeypadEnterCommand = new RelayCommand(_ => OnKeypadEnter());
        CloseKeypadCommand = new RelayCommand(_ => KeypadVisible = false);

        TogglePumpWetCommand = new RelayCommand(_ => PumpIsWet = !PumpIsWet);
        // 사용자 요청 : 잠겨있는 동안은(IsAdvancedUnlocked=false) 원래 팝업 대신 비밀번호 key_pad를 연다.
        OpenSettingsCommand = new RelayCommand(_ => { if (IsAdvancedUnlocked) OnOpenSettings(); else OpenAdvancedUnlockKeypad(); });
        SaveSettingsCommand = new RelayCommand(_ => OnSaveSettings());
        CloseSettingsCommand = new RelayCommand(_ => OnCloseSettingsWithoutSaving());
        // 사용자 요청 : 탭할 때마다 순환 선택하던 방식 대신, 감지된 COM 포트 목록을 보여주고
        // 원하는 포트를 직접 골라 선택하도록 한다.
        OpenComPortPickerCommand = new RelayCommand(_ => OnOpenComPortPicker());
        SelectComPortCommand = new RelayCommand(p => OnSelectComPort((string)p!));
        CloseComPortPickerCommand = new RelayCommand(_ => ComPortPickerVisible = false);

        OpenIoMonitorCommand = new RelayCommand(_ => { if (IsAdvancedUnlocked) IoMonitorVisible = true; else OpenAdvancedUnlockKeypad(); });
        CloseIoMonitorCommand = new RelayCommand(_ => IoMonitorVisible = false);
        OpenTm22cbParamsCommand = new RelayCommand(_ => { if (IsAdvancedUnlocked) OnOpenTm22cbParams(); else OpenAdvancedUnlockKeypad(); });
        CloseTm22cbParamsCommand = new RelayCommand(_ => Tm22cbParamsVisible = false);
        OpenPidZonesCommand = new RelayCommand(_ => { if (IsAdvancedUnlocked) OnOpenPidZones(); else OpenAdvancedUnlockKeypad(); });
        // 사용자 요청(전체 브랜치 리뷰 반영) : 튜닝 중에는 이 팝업이 DT 화면 다른 온도 조작을 막는
        // 유일한 장치이므로, 튜닝이 끝나기 전에는 닫을 수 없게 한다.
        ClosePidZonesCommand = new RelayCommand(_ => PidZonesVisible = false, _ => !IsPidTuningInProgress);
        TuneZoneCommand = new RelayCommand(p => _ = OnTuneZoneAsync(((PidZoneRow)p!).ZoneIndex), _ => !IsMainWorking && !IsPidTuningInProgress);
        TuneAllZonesCommand = new RelayCommand(_ => _ = OnTuneAllZonesAsync(), _ => !IsMainWorking && !IsPidTuningInProgress);
        CancelAllZonesTuneCommand = new RelayCommand(_ => OnCancelAllZonesTune(), _ => IsPidTuningInProgress);
        CancelZoneTuneCommand = new RelayCommand(_ => HardwareCommunicationService.Instance.CancelZoneAutoTune());
        ToggleTempRunCommand = new RelayCommand(_ => OnToggleTempRun(), _ => !IsPidTuningInProgress);
        TogglePumpRunCommand = new RelayCommand(_ => OnTogglePumpRun());

        // 저장 중에 다시 누르면 중지(취소) 요청으로 처리 - CanExecute에서 IsDtSaving을 막지 않는다.
        SaveDtCommand = new RelayCommand(_ => OnSaveDtClicked(), _ => !IsMainWorking);
        _dtSaveBlinkTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _dtSaveBlinkTimer.Tick += (_, _) => { _dtSaveBlinkOn = !_dtSaveBlinkOn; OnPropertyChanged(nameof(DtSaveIconOpacity)); };
        OpenDtSaveFileCommand = new RelayCommand(_ => OnOpenDtSaveFile());
        CloseDtSaveCompletePopupCommand = new RelayCommand(_ => DtSaveCompletePopupVisible = false);
        OpenWorkXlsxCommand = new RelayCommand(_ => OnOpenWorkXlsx());
        OpenWorkPdfCommand = new RelayCommand(_ => OnOpenWorkPdf());
        CloseWorkCompletePopupCommand = new RelayCommand(_ => WorkCompletePopupVisible = false);

        // sol valve(Vent/N2/H2/Cell)와 LED(Rd/Gn/Yl)는 켜져 있는 동안 on/off 아이콘을 1초 간격으로 번갈아 보여준다(점멸).
        _dtBlinkTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _dtBlinkTimer.Tick += (_, _) =>
        {
            _dtBlinkOn = !_dtBlinkOn;
            OnPropertyChanged(nameof(VentImage));
            OnPropertyChanged(nameof(N2Image));
            OnPropertyChanged(nameof(H2Image));
            OnPropertyChanged(nameof(CellImage));
            OnPropertyChanged(nameof(RdImage));
            OnPropertyChanged(nameof(GnImage));
            OnPropertyChanged(nameof(BlImage));
            OnPropertyChanged(nameof(BlueImage));
            OnPropertyChanged(nameof(TempRunButtonOpacity));
            OnPropertyChanged(nameof(PumpRunButtonOpacity));
            OnPropertyChanged(nameof(GasAutoModeOpacity));
        };
        _dtBlinkTimer.Start();

        OpenTankPKeypadCommand = new RelayCommand(_ => { KeypadTarget = "TankP"; KeypadInput = ""; KeypadLeft = 460; KeypadTop = 304; KeypadVisible = true; });
        OpenCellPKeypadCommand = new RelayCommand(_ => { KeypadTarget = "CellP"; KeypadInput = ""; KeypadLeft = 650; KeypadTop = 330; KeypadVisible = true; });
    }

    // cht_Main 내부 플롯 영역 픽셀 크기 (MainHomeView.xaml의 Canvas와 일치시켜야 함, ui2.pdf cht_Main 689x389 기준)
    // 사용자 요청으로 가로 15px, 세로 10px 확대(620x345 -> 635x355) 후, 추가로 가로/세로 10px씩 더 확대(635x355 -> 645x365),
    // 이후 다시 가로/세로 10px씩 확대(645x365 -> 655x375)했다.
    public const double PlotWidth = 675;
    public const double PlotHeight = 360;

    private bool _isRecipePanelExpanded;
    public bool IsRecipePanelExpanded
    {
        get => _isRecipePanelExpanded;
        set
        {
            if (!SetField(ref _isRecipePanelExpanded, value)) return;
            OnPropertyChanged(nameof(ChartContainerWidth));
            OnPropertyChanged(nameof(ChartPlotWidth));
            OnPropertyChanged(nameof(ChartPlotThirdWidth));
            OnPropertyChanged(nameof(ChartPlotTwoThirdWidth));
            OnPropertyChanged(nameof(ChartPlotEndX));
            OnPropertyChanged(nameof(ChartTimeLabelLeft1));
            OnPropertyChanged(nameof(ChartTimeLabelLeft2));
            OnPropertyChanged(nameof(ChartTimeLabelLeft3));
            ChartUpdated?.Invoke();
        }
    }

    public double ChartContainerWidth => IsRecipePanelExpanded ? 700 : 878;
    public double ChartPlotWidth => ChartContainerWidth - 35;
    public double ChartPlotThirdWidth => ChartPlotWidth / 3;
    public double ChartPlotTwoThirdWidth => ChartPlotWidth * 2 / 3;
    public double ChartPlotEndX => ChartPlotWidth - 2;
    public double ChartTimeLabelLeft1 => ChartPlotThirdWidth - 22;
    public double ChartTimeLabelLeft2 => ChartPlotTwoThirdWidth - 22;
    public double ChartTimeLabelLeft3 => ChartPlotWidth - 29;

    private RecipeData? _currentRecipe;
    public RecipeData? CurrentRecipe
    {
        get => _currentRecipe;
        set
        {
            if (SetField(ref _currentRecipe, value))
            {
                SyncBlocksFromRecipe();
                OnPropertyChanged(nameof(RecipeName));
                OnPropertyChanged(nameof(ThicknessUm));
                OnPropertyChanged(nameof(DiameterMm));
                OnPropertyChanged(nameof(IntervalSec));
                OnPropertyChanged(nameof(N2PressureBar));
                OnPropertyChanged(nameof(PurgeCount));
            }
        }
    }

    // mainWin pn_Rcp 요약 표시용 (CurrentRecipe의 읽기전용 프록시)
    public string RecipeName => CurrentRecipe?.Name ?? "";
    public double ThicknessUm => CurrentRecipe?.ThicknessUm ?? 0;
    public double DiameterMm => CurrentRecipe?.DiameterMm ?? 0;

    // 사용자 요청 : Main 화면에서 Interval Time/N2 Pressure/Fuzz Count를 직접 편집할 수 있도록
    // CurrentRecipe에 바로 쓰기가 가능한 프로퍼티로 바꾼다(다른 프록시는 읽기전용 유지).
    // CurrentRecipe가 없으면(New 직후 저장 전 등) 편집해도 반영할 대상이 없으므로 무시한다.
    public int IntervalSec
    {
        get => CurrentRecipe?.IntervalSec ?? 0;
        set { if (CurrentRecipe != null && CurrentRecipe.IntervalSec != value) { CurrentRecipe.IntervalSec = value; OnPropertyChanged(); } }
    }
    public int N2PressureBar
    {
        get => CurrentRecipe?.N2PressureBar ?? 0;
        set { if (CurrentRecipe != null && CurrentRecipe.N2PressureBar != value) { CurrentRecipe.N2PressureBar = value; OnPropertyChanged(); } }
    }
    public int PurgeCount
    {
        get => CurrentRecipe?.PurgeCount ?? 0;
        set { if (CurrentRecipe != null && CurrentRecipe.PurgeCount != value) { CurrentRecipe.PurgeCount = value; OnPropertyChanged(); } }
    }

    // 사용자 요청 : DT 화면 결과 계산은 Recipe 화면에 "현재 입력되어 있는" Thickness/Diameter 값을
    // 그대로 쓴다. RcpViewModel이 값이 바뀔 때마다 동기화해두므로(ThicknessUm/DiameterMm setter 참고),
    // Recipe를 아직 저장(Save)하지 않았거나 "New"로 초기화해 CurrentRecipe가 null이어도(OnFileNew)
    // 화면에 입력된 값으로 TryComputeDtResult가 계산할 수 있다.
    public double LiveRecipeThicknessUm { get; set; }
    public double LiveRecipeDiameterMm { get; set; }

    // 사용자 요청 : Rcp 화면에서 값을 바꾸고 저장하지 않은 채 화면을 나가려 하면 저장 여부를 물어본다.
    // RcpView가 자신을 등록해두면(RecipeHasUnsavedChanges/RequestRecipeSave) MainViewModel.Navigate()가
    // Rcp 화면을 벗어나기 전에 이 콜백으로 확인한다 - RcpViewModel은 RcpView 안에서만 생성되어
    // MainViewModel이 직접 참조할 수 없으므로 AppState를 통해 간접적으로 연결한다.
    public Func<bool>? RecipeHasUnsavedChanges { get; set; }
    public Action? RequestRecipeSave { get; set; }

    // 사용자 요청 : Main 화면에서 N2 Pressure/Fuzz Count/Interval Time을 바꿀 때마다 팝업 없이 조용히
    // 파일에 저장한다(RcpViewModel.OnFileSave는 이름이 비어있으면 경고 팝업을 띄우므로 재사용하지 않고,
    // 이 값들이 이미 직접 반영되어 있는 CurrentRecipe를 그대로 저장한다). 아직 한 번도 저장/열기를
    // 하지 않아 이름이 없는 기본 recipe라면 저장할 파일이 없으므로 조용히 건너뛴다.
    private void SaveCurrentRecipeSilently()
    {
        var recipe = CurrentRecipe;
        if (recipe == null || string.IsNullOrWhiteSpace(recipe.Name)) return;
        try
        {
            RecipeFile.Save(recipe, FilePaths.RecipePath(recipe.Name));
            // 버그 수정 : info.pcs의 LastRecipeName도 같이 갱신해야 다음 시작 시 이 저장 내용을 불러온다
            // (RcpViewModel.OnFileSave와 동일한 문제 - 여기서도 갱신을 빠뜨리고 있었다).
            var info = InfoFile.Load(FilePaths.InfoPcsPath);
            info.LastRecipeName = recipe.Name;
            InfoFile.Save(info, FilePaths.InfoPcsPath);
        }
        catch { /* 저장 실패해도 조용히 무시 - 값은 메모리(CurrentRecipe)에는 남아있어 이번 세션엔 문제 없음 */ }
    }

    public ObservableCollection<RecipeBlockDisplay> Blocks { get; } = new();

    // PointCollection을 {Binding}으로 Polyline.Points에 직접 연결하면 .Add()만으로는
    // 다시 그려지지 않는 경우가 있어(Freezable 변경 알림이 바인딩을 못 탐), 일반 List로
    // 데이터만 들고 ChartUpdated 이벤트로 View(code-behind)가 직접 Polyline.Points를
    // 재할당하도록 한다. cht_Main은 레시피 블록을 누적해서(지난 블록도 남겨두고) 그리므로
    // 블록별로 시리즈를 하나씩 둔다 - Dry=점선/Wet=실선, 과거 블록은 40% 투명도, 블록 이름은
    // 커브 끝에 18pt로 표시(MainHomeView.xaml.cs).
    public class ChartBlockSeries
    {
        // 사용자 요청 : 범례에 "Recipe {BlockNo}"를 온도(Label) 앞에 표시(MainHomeView.xaml.cs 참고).
        public int BlockNo { get; init; }
        public string Label { get; init; } = "";
        public bool IsWet { get; init; }
        public Brush Color { get; init; } = Brushes.SteelBlue;
        public double Opacity { get; set; } = 1.0;
        // 사용자 요청 : 가로축(ChartMaxTimeSec)이 실제 측정 최대 시간에 맞춰 늘어날 수 있으므로,
        // 픽셀 좌표를 미리 계산해 저장하지 않고 원본(시간/압력) 값을 들고 있다가 매번 그릴 때
        // (MainHomeView.xaml.cs OnChartUpdated) 그 시점의 축 기준으로 다시 픽셀로 환산한다 -
        // 그래야 축이 늘어나도 이미 그려둔 점들이 뒤틀리지 않는다.
        public List<(double TimeSec, double PressureBar)> RawPoints { get; } = new();
    }
    public List<ChartBlockSeries> ChartBlocks { get; } = new();
    // 사용자 요청 : Hst 화면과 동일하게, 블록이 끝나면 그 블록의 결과값(Flux/Permeance/Permeability)을
    // 범례("Recipe N") 앞에 텍스트로 표시한다(MainHomeView.xaml.cs 참고). WorkEngine이 블록 하나의
    // 계산이 끝날 때마다 SetChartBlockResult로 채운다 - 아직 안 끝난(진행 중) 블록은 키가 없으므로
    // 결과 텍스트를 표시하지 않는다.
    public Dictionary<int, (double Flux, double Permeance, double Permeability)> ChartResultsByBlock { get; } = new();
    public event Action? ChartUpdated;

    // 사용자 요청 : USB(C/D를 제외한 드라이브)가 꽂히면 Hst 화면으로 이동해 복사 창을 자동으로 띄운다 -
    // UsbWatcher가 감지해서 이 이벤트를 올리면, MainViewModel(화면 전환)과 HstViewModel(복사 창 표시)이
    // 각자 구독해 처리한다.
    public event Action? UsbInserted;
    public void RaiseUsbInserted() => UsbInserted?.Invoke();

    private double _chartMaxPressureBar = 6;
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
    // 사용자 요청 : 가로(압력) 점선 격자(1/3, 2/3 높이)에도 각각의 값을 표시한다 - 맨 위(최댓값)/맨 아래(0)만
    // 표시되던 것에 중간 두 줄을 추가.
    public double ChartMidPressureBar1 => ChartMaxPressureBar * 2.0 / 3.0;
    public double ChartMidPressureBar2 => ChartMaxPressureBar * 1.0 / 3.0;

    private double _chartMaxTimeSec = 600;
    public double ChartMaxTimeSec
    {
        get => _chartMaxTimeSec;
        set
        {
            if (SetField(ref _chartMaxTimeSec, value))
            {
                OnPropertyChanged(nameof(ChartTimeLabel1));
                OnPropertyChanged(nameof(ChartTimeLabel2));
                OnPropertyChanged(nameof(ChartTimeLabel3));
            }
        }
    }

    // 사용자 요청 : cht_Main의 세로 점선(x=225/450/673, PlotWidth=675 기준 1/3·2/3·끝 지점) 아래에
    // 그 시점의 경과시간을 표시한다 - ChartMaxTimeSec이 실측 최대시간에 맞춰 늘어나므로 그 비율로
    // 계산한다(HstView의 ChartMaxTimeLabel과 동일한 h:mm:ss 형식).
    public string ChartTimeLabel1 => TimeSpan.FromSeconds(ChartMaxTimeSec / 3.0).ToString(@"h\:mm\:ss");
    public string ChartTimeLabel2 => TimeSpan.FromSeconds(ChartMaxTimeSec * 2.0 / 3.0).ToString(@"h\:mm\:ss");
    public string ChartTimeLabel3 => TimeSpan.FromSeconds(ChartMaxTimeSec).ToString(@"h\:mm\:ss");

    // 사용자 요청 : 그래프가 그려지는 동안(측정 중) 곡선의 현재 끝점 위치에 그 시점의 시간/압력 값을
    // x,y축에 표기한다 - AddChartPoint가 Interval 간격으로 불릴 때마다 갱신된다(MainHomeView.xaml.cs 참고).
    public double ChartCurrentTimeSec { get; private set; }
    public double ChartCurrentPressureBar { get; private set; }
    public bool HasChartCurrentPoint { get; private set; }

    // PV(실측) : AI01/AI02에서 폴링으로 갱신되는 실제 압력값. sw.md m_dTankP/m_dCellP.
    private double _cellPressure;
    public double CellPressure { get => _cellPressure; set => SetField(ref _cellPressure, value); }

    private double _tankPressure;
    public double TankPressure
    {
        get => _tankPressure;
        set
        {
            if (!SetField(ref _tankPressure, value)) return;
            CheckTankPressureInterlock();
            CheckGasPressureLimits();
        }
    }

    // SV(설정, 사용자 입력) : tb_dtTP/tb_dtCP 키패드로만 값이 바뀌고 AI01/AI02 실측값(TankPressure/
    // CellPressure)과는 완전히 분리된 별도 변수다 - 사용자 요청으로 이 입력창에 AI 출력값을 표시하지
    // 않는다. SetTankPressure는 N2/H2 밸브 자동 잠금 기준값으로도 쓰인다(CheckTankPressureInterlock).
    private double _setTankPressure;
    public double SetTankPressure { get => _setTankPressure; set { if (SetField(ref _setTankPressure, value)) OnPropertyChanged(nameof(TankPDisplayText)); } }
    private double _setCellPressure;
    public double SetCellPressure { get => _setCellPressure; set { if (SetField(ref _setCellPressure, value)) OnPropertyChanged(nameof(CellPDisplayText)); } }

    // 사용자 요청 : 가스 Auto 모드 - 켜져 있을 때만 Tank/Cell 텍스트박스가 활성화되고 N2/H2/Cell 밸브가
    // 목표압력에 맞춰 자동으로 열고/닫는다(N2·H2는 SetTankPressure, Cell은 SetCellPressure 목표).
    // 꺼져 있으면(장비 켜질 때 기본값) Tank/Cell 텍스트박스는 비활성화되고 밸브는 순수 수동 토글이다.
    private bool _gasAutoMode;
    public bool GasAutoMode
    {
        get => _gasAutoMode;
        set { if (SetField(ref _gasAutoMode, value)) OnPropertyChanged(nameof(GasAutoModeOpacity)); }
    }

    // 사용자 요청 : N2/H2 밸브가 열려있는 동안 Tank Pressure(AI01 실측값)가 설정값(SetTankPressure)에
    // 도달하면 해당 밸브를 자동으로 잠근다. N2는 장비 전체 Max인 4.5bar를 넘지 않도록 SetTankPressure와
    // 4.5bar 중 더 작은 값을 기준으로 하고, H2는 이 제한이 없다. TankPressure가 바뀔 때뿐 아니라 밸브를
    // 여는 순간 이미 기준을 넘어 있을 수도 있어 N2On/H2On을 켤 때도 같이 확인한다.
    // 버그 수정 : 이 인터록은 userC_DT 수동조작 전용 안전장치인데, Main Work Start(레시피 자동진행)
    // 중에도 항상 켜져 있어서 WorkEngine이 block.Pressure+0.2bar를 목표로 H2를 정확히 잠그더라도,
    // 그보다 한참 높게(또는 낮게) 남아있던 DT 화면의 SetTankPressure 값이 실제 동작 기준으로 끼어들어
    // 레시피 목표와 다른 압력에서 멈추는 사고가 있었다(예: block 목표 5bar인데 실제로는 DT에 남아있던
    // 값 근처인 7.8bar까지 채워짐). Main Work Start 중에는 WorkEngine이 직접 밸브를 제어하므로 이
    // 인터록을 끈다.
    private const double N2MaxTankPressureBar = 4.5;
    // 사용자 요청 : 이 인터록(밸브가 열려있는 동안 압력이 설정값 이상이면 즉시 잠금)은 RunValveFillDiagnosticAsync가
    // 생기기 전, DT 수동조작에서 목표압력 도달 시 밸브를 닫아주는 유일한 수단이었다 - 지금은 그 함수가
    // 100ms 간격으로 직접 압력을 확인하며 설정값(target)에 도달한 실제 시간에 맞춰 밸브를 닫고, 못
    // 미치면 재시도까지 하므로 이 정적 임계값 인터록은 더 이상 필요 없다. 오히려 N2 상한(4.5bar)이
    // SetTankPressure보다 낮게 걸려있으면(예: N2를 6bar로 설정) RunValveFillDiagnosticAsync가 미처
    // 재시도하기도 전에 이 인터록이 먼저 4.5bar에서 밸브를 잠가버려 목표(6bar)에 도달하지 못하고
    // 조용히 멈추는 문제가 있었다 - 주석 처리한다.
    private void CheckTankPressureInterlock()
    {
        /*
        if (IsMainWorking) return;
        if (N2On && TankPressure >= Math.Min(SetTankPressure, N2MaxTankPressureBar)) N2On = false;
        if (H2On && TankPressure >= SetTankPressure) H2On = false;
        */
    }

    // 사용자 요청 : DT 화면에서 N2 밸브가 열려 있는 동안 Tank 압력이 5bar 이상이면 N2 압력을 5bar로
    // 맞추라는 영어 팝업을, H2 밸브가 열려 있는 동안 10bar 이상이면 H2를 10bar로 맞추라는 팝업을
    // 띄운다. Main Work 중에는(레시피가 정상적으로 이 값들을 넘겨 채우므로) 띄우지 않는다. 값이
    // 다시 임계값 아래로 내려가거나 밸브가 닫히면 플래그를 리셋해 다음에 다시 넘을 때 한 번 더 뜬다.
    private const double N2PressureWarningLimitBar = 5.0;
    private const double H2PressureWarningLimitBar = 10.0;
    private bool _n2PressureWarningShown;
    private bool _h2PressureWarningShown;
    private void CheckGasPressureLimits()
    {
        if (IsMainWorking) return;

        if (N2On && TankPressure >= N2PressureWarningLimitBar)
        {
            if (!_n2PressureWarningShown)
            {
                _n2PressureWarningShown = true;
                Views.CustomMessageBox.Show(
                    $"Tank pressure has reached {N2PressureWarningLimitBar:0} bar or higher. Set the N2 pressure to {N2PressureWarningLimitBar:0} bar.",
                    "N2 Pressure", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        else
        {
            _n2PressureWarningShown = false;
        }

        if (H2On && TankPressure >= H2PressureWarningLimitBar)
        {
            if (!_h2PressureWarningShown)
            {
                _h2PressureWarningShown = true;
                Views.CustomMessageBox.Show(
                    $"Tank pressure has reached {H2PressureWarningLimitBar:0} bar or higher. Set the H2 pressure to {H2PressureWarningLimitBar:0} bar.",
                    "H2 Pressure", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        else
        {
            _h2PressureWarningShown = false;
        }
    }

    // ARIO AI02C2 원시값(raw count, 환산 전) : bar 환산식(RawAt4mA/RawAt20mA)이 맞는지 검증용으로 I/O 모니터에 표시.
    // 매뉴얼 예시(raw = 물리량 x 1000) 기준으로 mA 환산값도 같이 보여준다(AI02C2는 4~20mA 전류 입력, hw.md 참고).
    private int _tankPressureRaw;
    public int TankPressureRaw
    {
        get => _tankPressureRaw;
        set { if (SetField(ref _tankPressureRaw, value)) { OnPropertyChanged(nameof(TankPressureMa)); OnPropertyChanged(nameof(TankPressureRawDisplay)); } }
    }
    public double TankPressureMa => TankPressureRaw / 1000.0;
    public string TankPressureRawDisplay => $"({TankPressureMa:0.000} mA, raw {TankPressureRaw})";

    private int _cellPressureRaw;
    public int CellPressureRaw
    {
        get => _cellPressureRaw;
        set { if (SetField(ref _cellPressureRaw, value)) { OnPropertyChanged(nameof(CellPressureMa)); OnPropertyChanged(nameof(CellPressureRawDisplay)); } }
    }
    public double CellPressureMa => CellPressureRaw / 1000.0;
    public string CellPressureRawDisplay => $"({CellPressureMa:0.000} mA, raw {CellPressureRaw})";

    // 사용자 요청 : SV 대비 ±5% 과열 감시(폭주 감지)를 없앤다 - SV가 낮을수록(예: 30도) ±5%는 절대값으로
    // 1.5도 밖에 안 돼서, 정상적인 제어 오버슈트(예: 30도 설정에 32도)까지 "폭주"로 오판해 측정 중간에
    // 히터를 꺼버렸다. 온도컨트롤러 자체(PID/히스테리시스)의 제어에 맡긴다.
    private double _presentTemp;
    public double PresentTemp
    {
        get => _presentTemp;
        set => SetField(ref _presentTemp, value); // PV(실측)라 SV 키패드 대상이 아니므로 DisplayText 알림 불필요
    }

    private string _statusText = "";
    public string StatusText { get => _statusText; set => SetField(ref _statusText, value); }

    // --- userC_DT : m_bDI01~03 (HardwareCommunicationService.Poll이 갱신) ---
    private bool _emg, _door, _waterOk = true;
    // 사용자 요청 : Emg(DI01) 신호가 들어오면 모든 Sol valve/펌프를 즉시 Off하고 LED를 Red로 전환한다.
    // Work Start 진행 여부와 무관하게(DT 화면/다른 화면 어디서든) 항상 여기서 처리하므로, MainViewModel
    // 등 다른 곳에서 화면별로 따로 대응할 필요가 없다.
    public bool Emg
    {
        get => _emg;
        set
        {
            if (!SetField(ref _emg, value)) return;
            OnPropertyChanged(nameof(EmgImage));
            if (value) ApplyEmergencyStop();
            else LedStatus = DtLedStatus.Yellow; // 사용자 요청 : 비상신호 해제 후 평상시 상태로 복귀
        }
    }
    public bool Door { get => _door; set => SetField(ref _door, value); }
    public bool WaterOk { get => _waterOk; set => SetField(ref _waterOk, value); }

    // 사용자 요청 : 모든 Sol valve(N2/H2/Cell) Off + 펌프/온도 정지 + LED Red.
    // sw.md "##Emergency" : DO 1~5까지 off 해서 가스 공급(N2/H2/Cell, NC)은 닫고 Vent(NO)는 연다 -
    // Vent는 DO를 꺼야(off) 열리므로 VentOn=true로 두면 DO4가 off되어 압력이 배출된다(VentOn 세터 참고).
    // WorkEngine.ApplySafetyStop()(Work Stop/완료)과 동일하게 Vent는 열어 압력을 배출한다.
    private void ApplyEmergencyStop()
    {
        var hw = HardwareCommunicationService.Instance;
        // 사용자 요청(전체 브랜치 리뷰 반영) : 튜닝 도중에는 DT 화면 온도 조작이 잠겨 있어(OpenTempKeypadCommand/
        // ToggleTempRunCommand의 !IsPidTuningInProgress 가드) EMG가 오토튜닝을 멈출 수 있는 유일한 수단이다.
        hw.CancelZoneAutoTune();
        hw.TempStop();
        hw.PumpStop();
        N2On = false;
        H2On = false;
        CellOn = false;
        VentOn = true;
        FanOn = false;
        IsTempRunning = false;
        IsPumpRunning = false;
        LedStatus = DtLedStatus.Red;
        StatusText = "[ALARM] Emergency stop switch pressed.";
    }

    // --- userC_DT : DO 수동 토글 (btn_dt*), 1=컬러/0=그레이 ---
    // 상태(State)의 기본값은 off(false)다. 아이콘은 꺼져있을 때 on 이미지를 그대로 보여주고,
    // 켜졌을 때만 on/off 이미지를 번갈아 점멸한다(아래 VentImage 등 getter 참고).
    // N2/H2/Cell은 NC(Normally Closed) 밸브라 이 "off(false)=닫힘" 기본값이 실제 하드웨어 상태와
    // 일치하지만, Vent는 NO(Normally Open) 밸브라 DO 미인가 상태가 오히려 "열림"이다(사용자 요청).
    // VentOn 자체는 다른 밸브들과 동일하게 "열림 여부"라는 논리적 의미를 유지하고(그래야 N2/H2 자동
    // 잠금 인터록·비상정지/Safety Stop 로직이 그대로 맞는다), 기본값만 true(열림)로 두고 실제 DO
    // 신호는 VentOn 세터/SyncDigitalOutputsToHardware에서 반전(!value)해서 내보낸다.
    private bool _n2On, _h2On, _cellOn, _fanOn;
    private bool _ventOn = true;
    public bool N2On
    {
        get => _n2On;
        // 사용자 요청 : Emg가 유지되는 동안은(DT 화면/다른 화면 어디서든) 밸브를 다시 열 수 없다.
        set
        {
            if (value && Emg) return;
            if (!SetField(ref _n2On, value)) return;
            HardwareCommunicationService.Instance.SetDigitalOutput(ARIO.DO08N.MASK_P1, value);
            if (value) { _dtBlinkOn = true; CheckTankPressureInterlock(); }
            CheckGasPressureLimits();
            OnPropertyChanged(nameof(N2Image));
        }
    }
    public bool H2On
    {
        get => _h2On;
        set
        {
            if (value && Emg) return;
            if (!SetField(ref _h2On, value)) return;
            HardwareCommunicationService.Instance.SetDigitalOutput(ARIO.DO08N.MASK_P2, value);
            if (value) { _dtBlinkOn = true; CheckTankPressureInterlock(); }
            CheckGasPressureLimits();
            OnPropertyChanged(nameof(H2Image));
        }
    }
    // 사용자 요청 : Cell 밸브를 열면 N2/H2 밸브가 열려있을 경우 자동으로 잠근다.
    public bool CellOn
    {
        get => _cellOn;
        set
        {
            if (value && Emg) return;
            if (!SetField(ref _cellOn, value)) return;
            HardwareCommunicationService.Instance.SetDigitalOutput(ARIO.DO08N.MASK_P3, value);
            if (value) { _dtBlinkOn = true; N2On = false; H2On = false; }
            OnPropertyChanged(nameof(CellImage));
        }
    }
    // 사용자 요청 : Vent 밸브를 열면 N2/H2 밸브가 열려있을 경우 자동으로 잠근다.
    // Vent는 NO(Normally Open) 밸브라 DO 신호는 반대로 내보낸다 - value(열림 의도)=true일 때
    // 오히려 DO는 꺼야(false) 밸브가 열린다(위 _ventOn 필드 선언부 주석 참고).
    // 다른 밸브(N2/H2/Cell)는 Emg 중 "열림"이 위험해 다시 열지 못하게 막지만, Vent는 반대로 열림이
    // 안전한 방향(압력 배출)이라 Emg 중 "닫힘"(false)만 막는다.
    public bool VentOn
    {
        get => _ventOn;
        set
        {
            if (!value && Emg) return;
            if (!SetField(ref _ventOn, value)) return;
            HardwareCommunicationService.Instance.SetDigitalOutput(ARIO.DO08N.MASK_P4, !value);
            if (value) { _dtBlinkOn = true; N2On = false; H2On = false; }
            OnPropertyChanged(nameof(VentImage));
        }
    }
    // CH1 RUN 상태는 상태 표시용이며, 냉각 Fan은 온도컨트롤러 동작과 독립적으로 제어한다.
    private bool _isCh1Running;
    public bool IsCh1Running
    {
        get => _isCh1Running;
        set => SetField(ref _isCh1Running, value);
    }

    public bool FanOn
    {
        get => _fanOn;
        set { if (SetField(ref _fanOn, value)) { HardwareCommunicationService.Instance.SetDigitalOutput(ARIO.DO08N.MASK_P5, value); OnPropertyChanged(nameof(FanImage)); OnPropertyChanged(nameof(FanImageWidth)); } }
    }

    // 사용자 요청 : 프로그램 시작 시 기본 LED 상태(Yellow)가 실제 하드웨어에 반영되지 않는 문제 수정.
    // AppState는 ARIO 연결이 되기 전에 생성되므로, 생성자 시점에 LedRd/LedGn=true를 필드 기본값으로
    // 잡아둬도 SetDigitalOutput은 "아직 연결 안 됨"이라 무시하고 리턴한다(N2On 등 나머지는 기본값이
    // false=Off라 하드웨어 전원 인가 시 상태와 같아서 문제가 없었다). ARIO 연결에 성공한 직후
    // (HardwareCommunicationService.TryConnectAsync)에 이 메서드를 호출해 현재 상태를 다시 하드웨어로
    // 밀어넣는다.
    public void SyncDigitalOutputsToHardware()
    {
        var hw = HardwareCommunicationService.Instance;
        hw.SetDigitalOutput(ARIO.DO08N.MASK_P1, N2On);
        hw.SetDigitalOutput(ARIO.DO08N.MASK_P2, H2On);
        hw.SetDigitalOutput(ARIO.DO08N.MASK_P3, CellOn);
        hw.SetDigitalOutput(ARIO.DO08N.MASK_P4, !VentOn); // Vent는 NO 밸브라 DO는 반대로(VentOn 세터 참고)
        hw.SetDigitalOutput(ARIO.DO08N.MASK_P5, FanOn);
        hw.SetDigitalOutput(ARIO.DO08N.MASK_P6, LedRd);
        hw.SetDigitalOutput(ARIO.DO08N.MASK_P7, LedGn);
        hw.SetDigitalOutput(ARIO.DO08N.MASK_P8, LedBlue);
    }

    // io.md: DO06=LED R, DO07=LED G, DO08=LED B - 3개가 합쳐진 RGB 표시등이라 "Yellow"는 별도 채널이 아니라
    // R+G를 동시에 켜서 만든다. LedRd/LedGn/LedBlue는 IoMonitor의 채널별 배선 테스트용 원시
    // On/Off이고, 메인화면 4버튼(Red/Yellow/Green/Blue)은 아래 LedStatus로 상태를 고르면 R/G/B를 조합해서 켠다.
    private bool _ledRd = true, _ledGn = true, _ledBlue;
    public bool LedRd { get => _ledRd; set { if (SetField(ref _ledRd, value)) HardwareCommunicationService.Instance.SetDigitalOutput(ARIO.DO08N.MASK_P6, value); } }
    public bool LedGn { get => _ledGn; set { if (SetField(ref _ledGn, value)) HardwareCommunicationService.Instance.SetDigitalOutput(ARIO.DO08N.MASK_P7, value); } }
    public bool LedBlue { get => _ledBlue; set { if (SetField(ref _ledBlue, value)) HardwareCommunicationService.Instance.SetDigitalOutput(ARIO.DO08N.MASK_P8, value); } }

    // 메인화면 LED 상태 선택(상호배타) - 프로그램 시작 기본값은 Yellow.
    private DtLedStatus _ledStatus = DtLedStatus.Yellow;
    public DtLedStatus LedStatus
    {
        get => _ledStatus;
        set
        {
            if (!SetField(ref _ledStatus, value)) return;
            LedRd = value is DtLedStatus.Red or DtLedStatus.Yellow;
            LedGn = value is DtLedStatus.Green or DtLedStatus.Yellow;
            LedBlue = value == DtLedStatus.Blue;
            if (value != DtLedStatus.Off) _dtBlinkOn = true;
            OnPropertyChanged(nameof(RdImage));
            OnPropertyChanged(nameof(GnImage));
            OnPropertyChanged(nameof(BlImage));
            OnPropertyChanged(nameof(BlueImage));
        }
    }

    // --- userC_DT : ui2.pdf - 버튼별 on/off 이미지는 img 폴더의 별도 파일을 사용(불투명도 전환 아님) ---
    // 꺼져있을 때(State=false)는 항상 on 이미지를 그대로 보여주고, 켜지면(State=true) _dtBlinkOn이
    // 1초마다 토글되어 on/off 이미지를 번갈아 보여준다(점멸). "!State || _dtBlinkOn"이 참이면 on 이미지.
    private bool _dtBlinkOn = true;
    private readonly DispatcherTimer _dtBlinkTimer;
    public string VentImage => !VentOn || _dtBlinkOn ? "/img/btn_dtVent.png" : "/img/btn_dtVent_off.png";
    public string N2Image => !N2On || _dtBlinkOn ? "/img/btn_dtN2.png" : "/img/btn_dtN2_off.png";
    public string H2Image => !H2On || _dtBlinkOn ? "/img/btn_dtH2.png" : "/img/btn_dtH2_off.png";
    public string CellImage => !CellOn || _dtBlinkOn ? "/img/btn_dtCell.png" : "/img/btn_dtCell_off.png";
    public string RdImage => LedStatus != DtLedStatus.Red || _dtBlinkOn ? "/img/btn_dtRd.png" : "/img/btn_dtRd_off.png";
    public string GnImage => LedStatus != DtLedStatus.Green || _dtBlinkOn ? "/img/btn_dtGn.png" : "/img/btn_dtGn_off.png";
    public string BlImage => LedStatus != DtLedStatus.Yellow || _dtBlinkOn ? "/img/btn_dtYl_on.png" : "/img/btn_dtYl_off.png";
    public string BlueImage => LedStatus != DtLedStatus.Blue || _dtBlinkOn ? "/img/btn_dtBl.png" : "/img/btn_dtBl_off.png";
    public string FanImage => FanOn ? "/img/Fan_on.png" : "/img/Fan_off.png";
    // 사용자 요청 : 온도 Run/Stop 버튼(btn_dtTempRun)도 밸브/LED와 같은 방식으로 실행 중(IsTempRunning)일
    // 때 깜빡인다 - 이미지 교체 대신 Opacity를 낮췄다 올렸다 한다(버튼이 이미지가 아니라 색/텍스트라서).
    public double TempRunButtonOpacity => !IsTempRunning || _dtBlinkOn ? 1.0 : 0.4;
    // 사용자 요청 : 펌프 On/Off 버튼(btn_dtPumpRun)도 켜져 있는 동안 같은 방식으로 깜빡인다.
    public double PumpRunButtonOpacity => !IsPumpRunning || _dtBlinkOn ? 1.0 : 0.4;
    // 사용자 요청 : 가스 Auto 모드 버튼(/img/auto.png)도 켜져 있는 동안 같은 방식으로 깜빡인다.
    public double GasAutoModeOpacity => !GasAutoMode || _dtBlinkOn ? 1.0 : 0.4;
    // 사용자 요청 : Fan_on/off.png는 실제 56x100/30x100 픽셀인데 Stretch="None"으로 두면 DPI 메타데이터
    // (Figma 내보내기 72dpi) 때문에 96/72배로 커져 보인다. Width를 픽셀 크기로 직접 지정해 DPI 영향 없이
    // 원본 크기로 그린다(높이는 두 이미지 모두 100으로 동일해 XAML에 고정값으로 둔다).
    public double FanImageWidth => FanOn ? 56 : 30;
    public string EmgImage => Emg ? "/img/lb_Emg_on.png" : "/img/lb_Emg_off.png";

    // --- userC_DT : 온도/펌프 설정값(SV) + 숫자 키패드 ---
    // SetTemp는 사용자 요청으로 다시 정수(양의 정수, 30~80)로 되돌렸다 - 실제 TM-22CB 레지스터 쓰기도
    // 정수(도) 단위라 화면 입력을 소수로 열어두는 것이 실제 동작과 맞지 않았다.
    private int _setTemp = 30;
    public int SetTemp { get => _setTemp; set { if (SetField(ref _setTemp, value)) OnPropertyChanged(nameof(TempDisplayText)); } }
    private double _setPump = 5.0;
    public double SetPump { get => _setPump; set { if (SetField(ref _setPump, value)) OnPropertyChanged(nameof(PumpDisplayText)); } }
    // 사용자 요청 : Main 화면 Flow Rate는 DT 화면 Pump SV(SetPump)와 독립적인 값이다 - 하나를 바꿔도
    // 다른 화면 값은 바뀌지 않는다. Main에서 측정(Work Start) 시 WorkEngine이 구동하는 유량은 이 값이다.
    private double _mainFlowRate = 10.0;
    public double MainFlowRate { get => _mainFlowRate; set => SetField(ref _mainFlowRate, value); }
    private double _pressureToleranceBar = PressureTolerance.DefaultBar;
    private bool _loadingPressureTolerance;
    public IReadOnlyList<double> PressureToleranceOptions { get; } =
        new[] { 0.1, 0.2, 0.3, 0.4, 0.5 };
    public double PressureToleranceBar
    {
        get => _pressureToleranceBar;
        set
        {
            double normalized = PressureTolerance.Normalize(value);
            if (!SetField(ref _pressureToleranceBar, normalized) || _loadingPressureTolerance) return;
            SavePressureToleranceSetting();
        }
    }

    internal void LoadPressureToleranceSetting(double value)
    {
        _loadingPressureTolerance = true;
        try { PressureToleranceBar = value; }
        finally { _loadingPressureTolerance = false; }
    }

    private void SavePressureToleranceSetting()
    {
        try
        {
            var info = InfoFile.Load(FilePaths.InfoPcsPath);
            info.PressureToleranceBar = PressureToleranceBar;
            InfoFile.Save(info, FilePaths.InfoPcsPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show($"Unable to save Pressure Tolerance: {ex.Message}", "Settings Error",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private bool _pumpIsWet = true;
    public bool PumpIsWet { get => _pumpIsWet; set { if (SetField(ref _pumpIsWet, value)) OnPropertyChanged(nameof(PumpDryWetIcon)); } }
    // 사용자 요청 : RcpView와 동일한 아이콘(icon_Dry.png/icon_Wet.png)을 userC_DT 펌프 Dry/Wet 표시에도 사용.
    public string PumpDryWetIcon => PumpIsWet ? "/img/icon_Wet.png" : "/img/icon_Dry.png";

    // --- userC_DT : 키패드가 열려있는 대상 텍스트박스는 입력 중인 숫자(KeypadInput)를 그대로 보여주고,
    // 그 외에는 실제 저장된 값을 보여준다(온도는 정수, 압력은 소수 첫째자리). Enter(OnKeypadEnter)에서
    // 최종값을 커밋하고 키패드를 닫는다.
    public string TempDisplayText => KeypadVisible && KeypadTarget == "Temp" ? KeypadInput : SetTemp.ToString();
    public string PumpDisplayText => KeypadVisible && KeypadTarget == "Pump" ? KeypadInput : SetPump.ToString("0.0");
    public string TankPDisplayText => KeypadVisible && KeypadTarget == "TankP" ? KeypadInput : SetTankPressure.ToString("0.0");
    public string CellPDisplayText => KeypadVisible && KeypadTarget == "CellP" ? KeypadInput : SetCellPressure.ToString("0.0");

    // --- userC_DT IO 모니터 팝업 : temp_Run/temp_Stop, mot_On/mot_Stop 수동 On/Off ---
    private bool _isTempRunning;
    public bool IsTempRunning
    {
        get => _isTempRunning;
        set => SetField(ref _isTempRunning, value);
    }
    private bool _isPumpRunning;
    public bool IsPumpRunning { get => _isPumpRunning; set => SetField(ref _isPumpRunning, value); }

    // 사용자 요청 : IO 모니터 팝업의 SV(설정)는 로컬 SetTemp가 아니라 TM2-22CB에서 실제로 읽어온 값을
    // 보여준다(HardwareCommunicationService.Poll이 매 tick 갱신) - 반영 여부를 이 화면만으로 확인 가능.
    private int? _deviceSv;
    public int? DeviceSv { get => _deviceSv; set { if (SetField(ref _deviceSv, value)) OnPropertyChanged(nameof(DeviceSvDisplayText)); } }
    public string DeviceSvDisplayText => KeypadVisible && KeypadTarget == "Temp" ? KeypadInput : (DeviceSv?.ToString() ?? "-");

    private bool _ioMonitorVisible;
    public bool IoMonitorVisible { get => _ioMonitorVisible; set => SetField(ref _ioMonitorVisible, value); }

    // --- userC_DT : btn_dtSave(Cell Pressure 수동 기록 -> 독립 CSV 저장, Main Work Start와는 서로
    //     배타적으로만 동작 - 하드웨어/AppState 값을 동시에 건드리지 않도록 한쪽이 진행 중이면 다른
    //     쪽은 사용할 수 없다) : 클릭 후 최소 1분은 무조건 기록하고, 1분이 지난 뒤부터 Cell Pressure가
    //     1.0bar 이하로 내려가면 그 시점에 종료한다(1분 이내에는 압력이 낮아도 종료하지 않음). ---
    // 사용자 요청 : 0.1 -> 0.2 -> 1.0bar로 상향(Main 화면의 측정 종료 기준과 동일하게 통일).
    private const double DtSaveEarlyStopBar = 1.0; // 최소 기록시간 경과 후 Cell Pressure가 이 값 이하면 종료
    private static readonly TimeSpan DtSaveMinDuration = TimeSpan.FromMinutes(1);
    private readonly DispatcherTimer _dtSaveBlinkTimer;
    private CancellationTokenSource? _dtSaveCts;
    private bool _dtSaveBlinkOn;
    private bool _isDtSaving;
    public bool IsDtSaving
    {
        get => _isDtSaving;
        private set { if (SetField(ref _isDtSaving, value)) { OnPropertyChanged(nameof(DtSaveIconOpacity)); CommandManager.InvalidateRequerySuggested(); } }
    }
    // 사용자 요청 : btn_dtSave를 Recipe 화면의 저장 아이콘(btn_rcpFileSave.png, Image)으로 바꾸면서,
    // 기존 Foreground 색 점멸(회색<->녹색) 대신 저장 중에만 400ms 간격으로 불투명도를 낮췄다 높이는
    // 방식으로 점멸 효과를 유지한다.
    public double DtSaveIconOpacity => IsDtSaving && !_dtSaveBlinkOn ? 0.35 : 1.0;

    // 저장 완료(또는 중지 완료) 팝업 : "열기" 버튼으로 방금 저장한 CSV를 바로 열어볼 수 있다.
    private string _dtSaveCompletedFilePath = "";
    private bool _dtSaveCompletePopupVisible;
    public bool DtSaveCompletePopupVisible { get => _dtSaveCompletePopupVisible; set => SetField(ref _dtSaveCompletePopupVisible, value); }
    private string _dtSaveCompletedFileName = "";
    public string DtSaveCompletedFileName { get => _dtSaveCompletedFileName; set => SetField(ref _dtSaveCompletedFileName, value); }
    public ICommand OpenDtSaveFileCommand { get; }
    public ICommand CloseDtSaveCompletePopupCommand { get; }

    // 사용자 요청 : Main 화면도 Work Start(측정) 완료 시 DT 저장 완료 팝업과 같은 방식으로 팝업을 띄우되,
    // xlsx/pdf 두 파일이 있으므로 아이콘 두 개(왼쪽=엑셀/오른쪽=PDF)로 각각 열 수 있게 한다.
    private string _workCompletedXlsxPath = "", _workCompletedPdfPath = "";
    private bool _workCompletePopupVisible;
    public bool WorkCompletePopupVisible { get => _workCompletePopupVisible; set => SetField(ref _workCompletePopupVisible, value); }
    private string _workCompletedFileName = "";
    public string WorkCompletedFileName { get => _workCompletedFileName; set => SetField(ref _workCompletedFileName, value); }
    // 사용자 요청 : recipe block 수행 중 정지해서 부분 데이터만 저장된 경우, "측정 완료"라고 하면
    // 오해를 살 수 있어 팝업 제목을 상황에 맞게 바꾼다(기본값은 기존과 동일한 "측정 완료").
    private string _workCompletePopupTitle = "측정 완료";
    public string WorkCompletePopupTitle { get => _workCompletePopupTitle; set => SetField(ref _workCompletePopupTitle, value); }
    // 사용자 요청 : crossover 계산이 실패한 블록이 있으면 "Recipe N번 블록(온도℃) 계산 실패: 사유" 형식으로
    // 완료 팝업에 표시한다(없으면 빈 문자열 - 팝업에서 이 항목은 숨김).
    private string _workCompleteErrorSummary = "";
    public string WorkCompleteErrorSummary
    {
        get => _workCompleteErrorSummary;
        set { if (SetField(ref _workCompleteErrorSummary, value)) OnPropertyChanged(nameof(HasWorkCompleteError)); }
    }
    public bool HasWorkCompleteError => !string.IsNullOrEmpty(WorkCompleteErrorSummary);
    public ICommand OpenWorkXlsxCommand { get; }
    public ICommand OpenWorkPdfCommand { get; }
    public ICommand CloseWorkCompletePopupCommand { get; }

    // WorkEngine.RunRealAsync/RunSimulatedAsync가 xlsx/pdf 저장을 마친 직후 호출한다.
    public void ShowWorkCompletePopup(string xlsxPath, string pdfPath, string title = "측정 완료", string errorSummary = "")
    {
        _workCompletedXlsxPath = xlsxPath;
        _workCompletedPdfPath = pdfPath;
        WorkCompletedFileName = Path.GetFileName(xlsxPath);
        WorkCompletePopupTitle = title;
        WorkCompleteErrorSummary = errorSummary;
        WorkCompletePopupVisible = true;
    }

    // 사용자 요청 : 엑셀/PDF가 설치되지 않은 PC에서도 볼 수 있도록 외부 프로그램(Process.Start) 대신
    // 앱 안의 뷰어 창(XlsxViewerWindow/PdfViewerWindow)으로 연다.
    private void OnOpenWorkXlsx()
    {
        try { new Views.XlsxViewerWindow(_workCompletedXlsxPath).Show(); }
        catch (Exception ex) { Views.CustomMessageBox.Show($"파일을 열 수 없습니다: {ex.Message}", "측정 완료", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    private void OnOpenWorkPdf()
    {
        try { new Views.PdfViewerWindow(_workCompletedPdfPath).Show(); }
        catch (Exception ex) { Views.CustomMessageBox.Show($"파일을 열 수 없습니다: {ex.Message}", "측정 완료", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    // MainViewModel.IsWorking(Work Start 진행 중)의 미러 - DtView는 MainViewModel이 아닌 AppState를
    // DataContext로 쓰므로, btn_dtSave의 CanExecute가 Main 작업 상태를 알 수 있도록 여기 둔다.
    private bool _isMainWorking;
    public bool IsMainWorking
    {
        get => _isMainWorking;
        set { if (SetField(ref _isMainWorking, value)) { CommandManager.InvalidateRequerySuggested(); OnPropertyChanged(nameof(IsIdle)); } }
    }
    // 사용자 요청 : Main 측정 중에는 Recipe/DT 화면을 보기만 하고 조작은 못 하게 막는다(수행중인
    // 작업과 충돌 방지). 두 화면 모두 이 값으로 화면 전체(Root)의 IsEnabled를 묶어서 잠근다.
    public bool IsIdle => !IsMainWorking;

    private bool _keypadVisible;
    public bool KeypadVisible { get => _keypadVisible; set { if (SetField(ref _keypadVisible, value)) RaiseKeypadDisplaysChanged(); } }
    private string _keypadTarget = "";
    public string KeypadTarget { get => _keypadTarget; set { if (SetField(ref _keypadTarget, value)) RaiseKeypadDisplaysChanged(); } }
    private string _keypadInput = "";
    public string KeypadInput { get => _keypadInput; set { if (SetField(ref _keypadInput, value)) RaiseKeypadDisplaysChanged(); } }
    private void RaiseKeypadDisplaysChanged()
    {
        OnPropertyChanged(nameof(TempDisplayText));
        OnPropertyChanged(nameof(DeviceSvDisplayText));
        OnPropertyChanged(nameof(PumpDisplayText));
        OnPropertyChanged(nameof(TankPDisplayText));
        OnPropertyChanged(nameof(CellPDisplayText));
    }
    // ui2.pdf: key_pad(img/key_pad.png, 191x263) 팝업 위치 - 클릭한 tb_ 오른쪽 기준, 화면 밖이면 반대쪽으로 이동
    private double _keypadLeft, _keypadTop;
    public double KeypadLeft { get => _keypadLeft; set => SetField(ref _keypadLeft, value); }
    public double KeypadTop { get => _keypadTop; set => SetField(ref _keypadTop, value); }

    // 사용자 요청 : btn_dtSettings/btn_dtIoMonitor는 비밀번호(0510)로 잠긴 상태로 시작한다 - 잠긴
    // 동안은 아주 흐리게(Opacity 낮음) 표시하고, 누르면 각자의 팝업 대신 key_pad로 비밀번호를 입력받는다.
    // 맞으면 잠금이 풀려(진하게 바뀌고) 이후 클릭부터 원래 기능(Settings/IoMonitor 팝업)을 그대로 쓸 수
    // 있고, 틀리면 아무 팝업도 열리지 않는다(키패드만 닫힘). 앱을 껐다 켜면 다시 잠긴 상태로 시작한다.
    private const string AdvancedUnlockPassword = "0510";
    private bool _isAdvancedUnlocked;
    public bool IsAdvancedUnlocked { get => _isAdvancedUnlocked; private set => SetField(ref _isAdvancedUnlocked, value); }

    private void OpenAdvancedUnlockKeypad()
    {
        KeypadTarget = "AdvancedUnlock";
        KeypadInput = "";
        KeypadLeft = 368;
        KeypadTop = 168;
        KeypadVisible = true;
    }

    // --- userC_DT : 하드웨어 설정 팝업(IP/Port/COM/Cell Volume, hwconfig.txt) ---
    private bool _settingsVisible;
    public bool SettingsVisible { get => _settingsVisible; set => SetField(ref _settingsVisible, value); }
    public string ArioIpDisplay => HwConfig.ArioIpAddress;
    public int ArioPortDisplay => HwConfig.ArioPort;
    public string Rs485ComPortDisplay => HwConfig.Rs485ComPort;

    // 사용자 요청 : ARIO-C-MT/TM2-22CB/DM420PR 통신 파라미터를 하드웨어 설정 팝업에서 전부 보여준다.
    // hw.md에 고정된 하드웨어 스펙이라 편집 불가 - 읽기 전용 표시만 한다.
    public string ArioProtocolDisplay => "Modbus TCP";
    public byte ArioUnitIdDisplay => ARIO.CMT.UnitId;
    public string Rs485PhysicalDisplay => $"{TM2_22CB.BaudRate}bps {TM2_22CB.DataBits}-{TM2_22CB.Parity[0]}-{TM2_22CB.StopBits}"; // TM2-22CB/DM420PR 공유버스라 물리 설정 동일
    public string Rs485ProtocolDisplay => "Modbus RTU";
    public byte Tm22cbUnitAddressDisplay => TM2_22CB.UnitAddress;
    public byte Dm420prSlaveAddrDisplay => DM420PR_Params.SlaveAddr;

    // 사용자 요청 : "IO 모니터처럼 큰 화면에 전체 파라미터 다 나오게" - CH1 파라미터 화면(OnOpenTm22cbParams).
    private bool _tm22cbParamsVisible;
    public bool Tm22cbParamsVisible { get => _tm22cbParamsVisible; set => SetField(ref _tm22cbParamsVisible, value); }
    private string _tm22cbParamsReportDisplay = "-";
    public string Tm22cbParamsReportDisplay { get => _tm22cbParamsReportDisplay; set => SetField(ref _tm22cbParamsReportDisplay, value); }

    private bool _pidZonesVisible;
    public bool PidZonesVisible { get => _pidZonesVisible; set => SetField(ref _pidZonesVisible, value); }

    private bool _isPidTuningInProgress;
    public bool IsPidTuningInProgress
    {
        get => _isPidTuningInProgress;
        set { if (SetField(ref _isPidTuningInProgress, value)) CommandManager.InvalidateRequerySuggested(); }
    }

    public double PidZoneB1Display => PidZoneSchedule.BoundaryB1;
    public double PidZoneB2Display => PidZoneSchedule.BoundaryB2;
    public double PidZoneB3Display => PidZoneSchedule.BoundaryB3;

    // 사용자 요청 : 오토튜닝 중에는 Poll()이 통신을 쉬므로(구간 오토튜닝과 버스 경쟁 방지) DT 화면의
    // 평소 실시간 표시가 멈춘다 - 대신 RunZoneAutoTuneAsync가 자신이 이미 쥐고 있는 통신으로 직접 읽어
    // 이 텍스트를 채운다(CH1 온도, SV, RUN 여부, 가열 조작량%, 오토튜닝 상태).
    private string _tuneDiagnosticsText = "";
    public string TuneDiagnosticsText { get => _tuneDiagnosticsText; set => SetField(ref _tuneDiagnosticsText, value); }

    public ObservableCollection<PidZoneRow> PidZoneRows { get; } = new()
    {
        new PidZoneRow(0), new PidZoneRow(1), new PidZoneRow(2), new PidZoneRow(3),
    };

    // 사용자 요청 : RS-485 COM 포트를 탭 순환이 아니라 감지된 목록에서 직접 선택하도록 한다.
    private bool _comPortPickerVisible;
    public bool ComPortPickerVisible { get => _comPortPickerVisible; set => SetField(ref _comPortPickerVisible, value); }
    public ObservableCollection<string> ComPortOptions { get; } = new();
    private bool _comPortOptionsEmpty;
    public bool ComPortOptionsEmpty { get => _comPortOptionsEmpty; set => SetField(ref _comPortOptionsEmpty, value); }

    public ICommand ToggleN2Command { get; }
    public ICommand ToggleH2Command { get; }
    public ICommand ToggleCellCommand { get; }
    public ICommand ToggleRecipePanelCommand { get; }
    public ICommand ToggleGasAutoModeCommand { get; }
    public ICommand ToggleVentCommand { get; }
    public ICommand ToggleFanCommand { get; }
    public ICommand ToggleRdCommand { get; }
    public ICommand ToggleGnCommand { get; }
    public ICommand ToggleBlueCommand { get; }
    public ICommand SelectLedRedCommand { get; }
    public ICommand SelectLedGreenCommand { get; }
    public ICommand SelectLedYellowCommand { get; }
    public ICommand SelectLedBlueCommand { get; }
    public ICommand OpenTempKeypadCommand { get; }
    public ICommand OpenPumpKeypadCommand { get; }
    public ICommand OpenTankPKeypadCommand { get; }
    public ICommand OpenCellPKeypadCommand { get; }
    public ICommand OpenKeypadCommand { get; }
    public ICommand KeypadDigitCommand { get; }
    public ICommand KeypadClearCommand { get; }
    public ICommand KeypadBackspaceCommand { get; }
    public ICommand KeypadEnterCommand { get; }
    public ICommand CloseKeypadCommand { get; }
    public ICommand TogglePumpWetCommand { get; }
    public ICommand OpenSettingsCommand { get; }
    public ICommand SaveSettingsCommand { get; }
    public ICommand CloseSettingsCommand { get; }
    public ICommand OpenComPortPickerCommand { get; }
    public ICommand SelectComPortCommand { get; }
    public ICommand CloseComPortPickerCommand { get; }
    public ICommand OpenIoMonitorCommand { get; }
    public ICommand CloseIoMonitorCommand { get; }
    public ICommand OpenTm22cbParamsCommand { get; }
    public ICommand CloseTm22cbParamsCommand { get; }
    public ICommand OpenPidZonesCommand { get; }
    public ICommand ClosePidZonesCommand { get; }
    public ICommand TuneZoneCommand { get; }
    public ICommand TuneAllZonesCommand { get; }
    public ICommand CancelAllZonesTuneCommand { get; }
    public ICommand CancelZoneTuneCommand { get; }
    public ICommand ToggleTempRunCommand { get; }
    public ICommand TogglePumpRunCommand { get; }
    public ICommand SaveDtCommand { get; }

    private void OnKeypadEnter()
    {
        switch (KeypadTarget)
        {
            // 양의 정수만 입력 허용(사용자 요청) - 소수점이 섞여 있으면 int.TryParse가 실패해 커밋되지 않는다.
            // 사용자 요청 : Enter를 누르면 통신 완료를 기다리지 말고 키패드 창을 바로 닫는다 - 실제 SV
            // 반영은 백그라운드에서 확인하며, 반영 안 됐으면 최대 3회 재시도하고 그래도 안 되면 팝업으로 알린다.
            case "Temp" when int.TryParse(KeypadInput, out var t):
                SetTemp = Math.Clamp(t, 30, 80);
                CommitTempSvAsync(SetTemp);
                break;
            // 버그 수정 : SetPump(mlPerMin, isWet)는 DM420PR에 즉시 속도 명령을 내려 펌프가 그 자리에서
            // 돌아가기 시작했다(사용자 보고 : "값 입력하고 엔터누르면 동작되") - Temp SV와 달리 DM420PR은
            // RUN/STOP이 분리되어 있지 않고 속도 명령 자체가 곧 구동 명령이다. 값 입력은 다음에 On/Off
            // 버튼(BtnDtPumpRun/TogglePumpRunCommand)을 누를 때 쓸 값만 저장하고, 실제 구동은 그 버튼을
            // 눌러야만(OnTogglePumpRun) 일어나도록 한다.
            case "Pump" when int.TryParse(KeypadInput, out var p):
                SetPump = Math.Clamp(p, 1, 50); // agents.md: DM420PR min=1ml/m,max=50ml/m
                break;
            // 사용자 요청 : Main 화면 "Flow Rate"는 DT 화면 Pump SV(SetPump)와 독립적인 값이다 - 서로
            // 값을 공유하지 않고 각자 따로 저장한다. 측정 시(WorkEngine) 사용할 값을 저장하는 입력일
            // 뿐이며, 즉시 하드웨어를 구동하면 안 된다("변수값 입력으로 동작하면 안 됨").
            case "FlowRate" when int.TryParse(KeypadInput, out var fr):
                MainFlowRate = Math.Clamp(fr, 1, 50);
                break;
            // TankP/CellP는 SetTankPressure/SetCellPressure(SV, 사용자 설정값)를 입력한다 - AI01/AI02
            // 실측값(TankPressure/CellPressure)과는 별개이며 폴링으로 덮어써지지 않는다(사용자 요청).
            // 입력 가능 범위는 내부 압력 최소/최대(0.1~9.5bar)를 따른다.
            case "TankP" when double.TryParse(KeypadInput, out var tp):
                SetTankPressure = Math.Round(Math.Clamp(tp, 0.1, 9.5), 1);
                break;
            case "CellP" when double.TryParse(KeypadInput, out var cp):
                SetCellPressure = Math.Round(Math.Clamp(cp, 0.1, 9.5), 1);
                break;
            case "ArioIp" when System.Net.IPAddress.TryParse(KeypadInput, out _):
                HwConfig.ArioIpAddress = KeypadInput;
                OnPropertyChanged(nameof(ArioIpDisplay));
                break;
            case "ArioPort" when int.TryParse(KeypadInput, out var port) && port is > 0 and <= 65535:
                HwConfig.ArioPort = port;
                OnPropertyChanged(nameof(ArioPortDisplay));
                break;
            case "PidZoneB1" when double.TryParse(KeypadInput, out var b1):
                if (PidZonesFile.ValidateBoundaries(b1, PidZoneSchedule.BoundaryB2, PidZoneSchedule.BoundaryB3, out var b1Err))
                {
                    PidZoneSchedule.BoundaryB1 = b1;
                    // 사용자 요청(전체 브랜치 리뷰 반영) : 경계가 바뀌면 구간 범위 자체가 달라지므로
                    // "마지막 적용 구간" 캐시를 무효화해 다음 SetTemp가 다시 확인하게 한다.
                    HardwareCommunicationService.Instance.InvalidatePidZoneCache();
                    PidZonesFile.Save(BuildPidZonesSnapshot(), FilePaths.PidZonesPath);
                    RefreshPidZoneRows();
                    WarnIfBoundaryAffectsTunedZones(0, 1);
                }
                else
                {
                    Views.CustomMessageBox.Show(b1Err, "PID 구간 설정", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return; // 사용자 요청 : 값이 잘못됐을 때는 키패드를 닫지 않고 다시 입력할 수 있게 한다.
                }
                break;
            case "PidZoneB2" when double.TryParse(KeypadInput, out var b2):
                if (PidZonesFile.ValidateBoundaries(PidZoneSchedule.BoundaryB1, b2, PidZoneSchedule.BoundaryB3, out var b2Err))
                {
                    PidZoneSchedule.BoundaryB2 = b2;
                    HardwareCommunicationService.Instance.InvalidatePidZoneCache();
                    PidZonesFile.Save(BuildPidZonesSnapshot(), FilePaths.PidZonesPath);
                    RefreshPidZoneRows();
                    WarnIfBoundaryAffectsTunedZones(1, 2);
                }
                else
                {
                    Views.CustomMessageBox.Show(b2Err, "PID 구간 설정", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                break;
            case "PidZoneB3" when double.TryParse(KeypadInput, out var b3):
                if (PidZonesFile.ValidateBoundaries(PidZoneSchedule.BoundaryB1, PidZoneSchedule.BoundaryB2, b3, out var b3Err))
                {
                    PidZoneSchedule.BoundaryB3 = b3;
                    HardwareCommunicationService.Instance.InvalidatePidZoneCache();
                    PidZonesFile.Save(BuildPidZonesSnapshot(), FilePaths.PidZonesPath);
                    RefreshPidZoneRows();
                    WarnIfBoundaryAffectsTunedZones(2, 3);
                }
                else
                {
                    Views.CustomMessageBox.Show(b3Err, "PID 구간 설정", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                break;
            // 사용자 요청 : Main 화면 pn_Rcp 패널의 N2 Pressure/Fuzz Count/Interval Time - 값은
            // CurrentRecipe(N2PressureBar/PurgeCount/IntervalSec)에 바로 반영된다. N2 Pressure는
            // 양의 정수 1~4, Fuzz Count는 양의 정수 1~5 범위를 따른다.
            // 버그 수정 : 여기서 CurrentRecipe를 메모리상으로만 갱신하고 파일에는 저장하지 않아,
            // Recipe 화면에서 별도로 저장(btn_rcpFileSave)하지 않으면 앱을 재시작할 때 값이
            // 사라졌다 - 값이 바뀔 때마다 조용히(팝업 없이) recipe 파일에 바로 저장한다.
            case "N2Pressure" when int.TryParse(KeypadInput, out var n2p) && n2p > 0:
                N2PressureBar = Math.Clamp(n2p, 1, 4);
                SaveCurrentRecipeSilently();
                break;
            case "PurgeCycle" when int.TryParse(KeypadInput, out var fc) && fc > 0:
                PurgeCount = Math.Clamp(fc, 1, 5);
                SaveCurrentRecipeSilently();
                break;
            case "IntervalTime" when int.TryParse(KeypadInput, out var it) && it > 0:
                IntervalSec = it;
                SaveCurrentRecipeSilently();
                break;
            // 사용자 요청 : btn_dtSettings/btn_dtIoMonitor 잠금 해제 비밀번호. 맞으면 잠금 해제하고,
            // 틀리면(when 실패) 아무 것도 하지 않는다 - 아래 KeypadVisible=false로 키패드만 닫힌다.
            case "AdvancedUnlock" when KeypadInput == AdvancedUnlockPassword:
                IsAdvancedUnlocked = true;
                break;
        }
        KeypadVisible = false;
    }

    // 사용자 요청 : SV 쓰기를 보내고 다시 읽어 실제로 반영됐는지 확인한다 - 3회로 포기하고 팝업을 띄우는
    // 대신, 실제로 반영될 때까지 계속 재시도한다(RS-485 순간 오류는 재연결/재시도로 결국 해소되므로).
    // 키패드 Enter 핸들러(OnKeypadEnter)를 막지 않도록 백그라운드 스레드에서 수행한다.
    // 사용자 보고 : 실패 팝업이 뜬 직후 Run/Stop을 눌러 재전송하면 바로 반영되거나, 다른 값으로 다시
    // 입력하면 바로 반영되는 사례 - 새 요청이 들어와도 이전 목표값을 향한 재시도 루프가 그대로 살아있어
    // 서로 다른 값을 번갈아 쓰는 혼선(겹치는 쓰기)이 날 수 있다. 세대(generation) 번호로 가장 최근 요청만
    // 살아있게 하여, 새 값이 들어오면 오래된 루프는 즉시 멈춘다.
    private static int _tempCommitGeneration;
    // 사용자 보고(전체 브랜치 리뷰 반영) : hw.SetTemp 호출이 백그라운드 Task.Run 안으로 옮겨가면서, 두
    // 요청(예: 연속으로 다른 온도 두 번 입력)이 스레드풀에서 실행되는 순서가 세대 증가 순서와 더 이상
    // 같다고 보장할 수 없게 됐다 - 나중 요청(더 큰 세대)의 스레드가 먼저 hw.SetTemp를 부르고, 그 사이
    // 이전 요청(더 작은 세대) 스레드가 뒤늦게 실행되면 오래된 값이 장치에 마지막으로 남을 수 있다. 실제
    // 쓰기(hw.SetTemp)를 세마포로 직렬화하고, 세마포를 잡은 "직후"(대기 중이 아니라) 다시 한번 세대를
    // 확인해 이미 낡은 요청이면 아예 쓰지 않는다.
    private static readonly SemaphoreSlim _tempCommitLock = new(1, 1);
    private static void CommitTempSvAsync(int targetTemp)
    {
        int myGeneration = Interlocked.Increment(ref _tempCommitGeneration);
        // 사용자 요청(리뷰 반영) : hw.SetTemp 자체가 최대 1초짜리 블로킹 RS-485 쓰기라 UI 스레드(키패드
        // Enter 핸들러)에서 직접 부르면 화면이 멈춘다 - Poll()/RunZoneAutoTuneAsync와 동일하게 이 쓰기도
        // 반드시 백그라운드 스레드(Task.Run 델리게이트 안)에서 수행한다.
        _ = Task.Run(async () =>
        {
            var hw = HardwareCommunicationService.Instance;
            await _tempCommitLock.WaitAsync();
            try
            {
                if (myGeneration != _tempCommitGeneration) return; // 그 사이 더 최신 요청이 들어옴 - 폐기.
                hw.SetTemp(targetTemp); // 목표 세팅 + 1회 시도. 이후 반영은 Poll()이 백그라운드에서 조정.
            }
            finally { _tempCommitLock.Release(); }
            while (myGeneration == _tempCommitGeneration && !hw.IsSvApplied(targetTemp))
                await Task.Delay(300);
        });
    }

    // 사용자 요청 : hwconfig.txt는 하드웨어 연결 정보만 담당한다.
    private static HwConfigData BuildHwConfigSnapshot() => new()
    {
        ArioIpAddress = HwConfig.ArioIpAddress,
        ArioPort = HwConfig.ArioPort,
        Rs485ComPort = HwConfig.Rs485ComPort,
    };

    private static PidZonesData BuildPidZonesSnapshot() => new()
    {
        BoundaryB1 = PidZoneSchedule.BoundaryB1,
        BoundaryB2 = PidZoneSchedule.BoundaryB2,
        BoundaryB3 = PidZoneSchedule.BoundaryB3,
        Zone1 = ToPidZoneEntryData(PidZoneSchedule.Zones[0]),
        Zone2 = ToPidZoneEntryData(PidZoneSchedule.Zones[1]),
        Zone3 = ToPidZoneEntryData(PidZoneSchedule.Zones[2]),
        Zone4 = ToPidZoneEntryData(PidZoneSchedule.Zones[3]),
    };

    private static PidZoneEntryData ToPidZoneEntryData(PidZoneEntry z) => new()
    {
        IsTuned = z.IsTuned,
        ProportionalBandRaw = z.ProportionalBandRaw,
        IntegralTimeSec = z.IntegralTimeSec,
        DerivationTimeSec = z.DerivationTimeSec,
    };

    // 사용자 요청 : 설정 팝업의 Save/Close 버튼 구분을 위해, 팝업을 열 때 편집 가능한 값(ARIO IP/Port/COM)을
    // 스냅샷해 두고 Close에서는 이 값으로 되돌린다. Cell Volume은 Recipe 화면으로 이동했고, Temp/Pump/
    // Tank·Cell Pressure SV는 이 팝업이 아니라 DT 화면의 다른 키패드로 편집하므로 대상에서 제외한다.
    private static (string Ip, int Port, string ComPort) _settingsSnapshot;

    private static void OnOpenSettings()
    {
        _settingsSnapshot = (HwConfig.ArioIpAddress, HwConfig.ArioPort, HwConfig.Rs485ComPort);
        Instance.SettingsVisible = true;
    }

    // 사용자 요청 : "ARIO C-MT, TM2, 420PR 모든 통신 파라미터 보여줘" + "IO 모니터처럼 큰 화면에 전체
    // 파라미터 다 나오게" - 로딩 시 자동으로 읽어서 팝업으로 보여주던 TM2-22CB 진단값을 여기로 옮기고,
    // ARIO-C-MT/DM420PR 정보도 함께 담는다. 이 화면을 열 때만 읽는다(상시 폴링하지 않음 - 값이 자주
    // 바뀌지 않고 RS-485 통신 부하만 늘어난다).
    private static void OnOpenTm22cbParams()
    {
        Instance.Tm22cbParamsVisible = true;
        Instance.Tm22cbParamsReportDisplay = "읽는 중...";
        Task.Run(() =>
        {
            var tm2Report = HardwareCommunicationService.Instance.ReadAllTempCh1ParametersReport();
            var full = BuildFullCommParamsReport(tm2Report);
            Application.Current.Dispatcher.BeginInvoke(() => Instance.Tm22cbParamsReportDisplay = full);
        });
    }

    // 사용자 요청 : DT 화면 "PID 구간 설정" 팝업 - PidZoneSchedule은 이미 메모리에 있으므로(App.xaml.cs
    // 시작 시 로드) 장치 통신 없이 바로 4행을 새로고침해 보여준다.
    private static void OnOpenPidZones()
    {
        RefreshPidZoneRows();
        Instance.PidZonesVisible = true;
    }

    private static void RefreshPidZoneRows()
    {
        for (int i = 0; i < Instance.PidZoneRows.Count; i++)
            Instance.PidZoneRows[i].RefreshFrom(PidZoneSchedule.Zones[i]);
        Instance.OnPropertyChanged(nameof(PidZoneB1Display));
        Instance.OnPropertyChanged(nameof(PidZoneB2Display));
        Instance.OnPropertyChanged(nameof(PidZoneB3Display));
    }

    // 사용자 요청(전체 브랜치 리뷰 반영 + 제품 결정) : 경계를 옮기면 이미 튜닝된 구간의 대표온도(중간값)도
    // 같이 바뀔 수 있다 - 저장된 PID 값 자체는 그대로 유지하되(자동으로 지우지 않음), 더 이상 그 구간의
    // 새 대표온도에 맞지 않을 수 있다는 것만 알려준다.
    private static void WarnIfBoundaryAffectsTunedZones(params int[] zoneIndices)
    {
        if (zoneIndices.Any(i => PidZoneSchedule.Zones[i].IsTuned))
        {
            Views.CustomMessageBox.Show(
                "경계가 바뀌어 이미 튜닝된 구간의 대표온도가 달라졌습니다. 저장된 PID 값은 그대로 유지되니, 필요하면 해당 구간을 다시 튜닝하세요.",
                "PID 구간 설정", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private static async Task OnTuneZoneAsync(int zoneIndex)
    {
        Instance.IsPidTuningInProgress = true;
        // 사용자 요청(전체 브랜치 리뷰 반영) : 아래에서 뭔가 예외를 던지면(예: CustomMessageBox.Show
        // 자체가 실패) IsPidTuningInProgress가 true로 영구히 남아 Work Start가 계속 막힐 수 있다 -
        // try/finally로 반드시 풀리게 한다.
        try
        {
            var (success, message) = await RunOneZoneTuneAsync(zoneIndex);
            Views.CustomMessageBox.Show(message, success ? "오토튜닝 완료" : "오토튜닝 중단",
                MessageBoxButton.OK, success ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        finally
        {
            Instance.IsPidTuningInProgress = false;
        }
    }

    // 사용자 요청 : "전체 구간 튜닝 실행" 도중 "전체취소"를 누르면 시퀀스 전체를 멈춘다 - 구간별 취소
    // 버튼(CancelZoneTuneCommand, HardwareCommunicationService.CancelZoneAutoTune)은 그 구간만
    // 멈추고 다음 구간으로 계속 진행하므로, 두 가지를 구분할 별도 플래그가 필요하다.
    private static bool _cancelAllZonesRequested;

    // 사용자 요청 : 4개 구간을 순서대로(0→1→2→3) 전부 다시 튜닝한다 - 이미 튜닝완료(IsTuned=true)인
    // 구간도 무시하지 않고 다시 돈다. 한 구간이 실패하거나(구간별 취소 포함) 그 구간만 건너뛰고 다음
    // 구간으로 계속 진행한다 - "전체취소"를 눌렀을 때만 시퀀스 자체를 멈춘다.
    private static async Task OnTuneAllZonesAsync()
    {
        _cancelAllZonesRequested = false;
        Instance.IsPidTuningInProgress = true;
        var results = new List<(int ZoneIndex, bool Success, string Message)>();
        try
        {
            for (int zoneIndex = 0; zoneIndex < Instance.PidZoneRows.Count; zoneIndex++)
            {
                if (_cancelAllZonesRequested) break;
                var (success, message) = await RunOneZoneTuneAsync(zoneIndex);
                results.Add((zoneIndex, success, message));
            }

            string summary = string.Join("\n", results.Select(r => $"구간{r.ZoneIndex + 1} : {(r.Success ? "완료" : "실패/취소")} - {r.Message}"));
            string title = _cancelAllZonesRequested ? "전체 오토튜닝 취소됨" : "전체 오토튜닝 결과";
            Views.CustomMessageBox.Show(summary, title, MessageBoxButton.OK,
                results.Count > 0 && results.All(r => r.Success) ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        finally
        {
            Instance.IsPidTuningInProgress = false;
        }
    }

    // 사용자 요청 : "전체실행" 옆의 "전체취소" - 지금 도는 구간도 즉시 멈추고, 다음 구간으로 넘어가지
    // 않고 시퀀스 전체를 종료한다.
    private static void OnCancelAllZonesTune()
    {
        _cancelAllZonesRequested = true;
        HardwareCommunicationService.Instance.CancelZoneAutoTune();
    }

    // 한 구간의 오토튜닝을 실행하고(진행표시/새로고침/저장까지) 결과를 돌려준다 - 메시지박스
    // 표시는 호출부(단일 실행/전체 실행)가 각자의 문구로 담당한다.
    // 사용자 보고 : "전체 구간 튜닝 실행"에서 1~3구간이 성공하고 4구간에서 실패했는데 앞선 3개가
    // 저장 안 됐다 - 성공했을 때만 저장하던 걸 매 구간 시도마다(성공/실패 관계없이) 저장하도록 바꾼다.
    // 실패한 구간은 RunZoneAutoTuneAsync가 그 구간의 PidZoneSchedule.Zones[zoneIndex]를 건드리지
    // 않으므로(성공 시에만 IsTuned/P/I/D를 갱신) 여기서 저장해도 실패한 구간은 자동으로 기존(이전)
    // 값 그대로 저장된다 - 이렇게 하면 배치 중간에 어느 구간에서 멈추더라도 그때까지 성공한 구간은
    // 반드시 파일에 반영된다.
    private static async Task<(bool Success, string Message)> RunOneZoneTuneAsync(int zoneIndex)
    {
        Instance.PidZoneRows[zoneIndex].IsTuningInProgress = true;
        var progress = new Progress<string>(msg => Instance.PidZoneRows[zoneIndex].StatusText = msg);
        try
        {
            var (success, message) = await HardwareCommunicationService.Instance.RunZoneAutoTuneAsync(zoneIndex, progress);
            RefreshPidZoneRows();
            PidZonesFile.Save(BuildPidZonesSnapshot(), FilePaths.PidZonesPath);
            return (success, message);
        }
        finally
        {
            Instance.PidZoneRows[zoneIndex].IsTuningInProgress = false;
        }
    }

    // ARIO-C-MT/DM420PR은 TM2-22CB와 달리 통신 매뉴얼(레지스터 맵)이 없어 "전체 파라미터"를 장치에서
    // 조회할 방법이 없다 - 대신 이미 알고 있는 값(hwconfig.txt 설정값, hw.md 고정 스펙, 500ms 폴링 중인
    // 실시간 AI/DI/DO)을 보여준다. TM2는 실제로 장치에서 읽어온 값(실패 시 원인이 그대로 담긴 문자열).
    private static string BuildFullCommParamsReport(string tm2Report)
    {
        var i = Instance;
        var lines = new List<string>
        {
            "===== 네트워크 I/O (Modbus TCP) =====",
            $"IP = {HwConfig.ArioIpAddress}",
            $"Port = {HwConfig.ArioPort}",
            "Protocol = Modbus TCP",
            $"Unit ID = {ARIO.CMT.UnitId}",
            $"AI01(Tank P) raw = {i.TankPressureRaw}, {i.TankPressure:0.0} bar",
            $"AI02(Cell P) raw = {i.CellPressureRaw}, {i.CellPressure:0.0} bar",
            $"DI01(Emg) = {(i.Emg ? "ON" : "OFF")}",
            $"DI02(Door) = {(i.Door ? "ON" : "OFF")}",
            $"DI03(Water) = {(i.WaterOk ? "ON" : "OFF")}",
            $"DO01(N2) = {(i.N2On ? "ON" : "OFF")}",
            $"DO02(H2) = {(i.H2On ? "ON" : "OFF")}",
            $"DO03(Cell) = {(i.CellOn ? "ON" : "OFF")}",
            $"DO04(Vent) = {(i.VentOn ? "ON" : "OFF")}",
            $"DO05(Fan) = {(i.FanOn ? "ON" : "OFF")}",
            $"DO06/07/08(LED R/G/B) = {(i.LedRd ? "ON" : "OFF")}/{(i.LedGn ? "ON" : "OFF")}/{(i.LedBlue ? "ON" : "OFF")}",
            "",
            "===== 펌프 드라이버 (Modbus RTU, RS-485 공유버스) =====",
            $"국번 = {DM420PR_Params.SlaveAddr}",
            $"통신 속도 = {DM420PR_Params.BaudRate}bps {DM420PR_Params.DataBits}-{DM420PR_Params.Parity[0]}-{DM420PR_Params.StopBits}",
            "Protocol = Modbus RTU",
            $"설정 유량(SetPump) = {i.SetPump} ml/M",
            $"방향 = {(i.PumpIsWet ? "Wet" : "Dry")}",
            $"동작 중 = {(i.IsPumpRunning ? "ON" : "OFF")}",
            "(펌프 드라이버 통신 매뉴얼이 없어 우리가 제어/기억하는 값만 표시 - 장치의 전체 파라미터 조회는 불가)",
            "",
            "===== 온도컨트롤러 CH1 (Modbus RTU, RS-485 공유버스) =====",
            tm2Report,
        };
        return string.Join("\n", lines);
    }

    private static void OnSaveSettings()
    {
        HwConfigFile.Save(BuildHwConfigSnapshot(), FilePaths.HwConfigPath);
        Instance.SettingsVisible = false;
    }

    private static void OnCloseSettingsWithoutSaving()
    {
        HwConfig.ArioIpAddress = _settingsSnapshot.Ip;
        HwConfig.ArioPort = _settingsSnapshot.Port;
        HwConfig.Rs485ComPort = _settingsSnapshot.ComPort;
        Instance.OnPropertyChanged(nameof(ArioIpDisplay));
        Instance.OnPropertyChanged(nameof(ArioPortDisplay));
        Instance.OnPropertyChanged(nameof(Rs485ComPortDisplay));
        Instance.SettingsVisible = false;
    }

    // App.xaml.cs의 MainWindow.Closing에서 호출 - 종료 경로(전원 버튼/Alt+F4/이중 실행 감지 등)와
    // 무관하게 항상 마지막 설정값을 저장한다. 하드웨어 연결 정보(hwconfig.txt)와 DT 화면 SV
    // 값들(info.pcs - 다른 필드는 그대로 두고 SV만 갱신)을 각각 저장한다.
    public static void SaveSettingsOnShutdown()
    {
        HwConfigFile.Save(BuildHwConfigSnapshot(), FilePaths.HwConfigPath);
        PidZonesFile.Save(BuildPidZonesSnapshot(), FilePaths.PidZonesPath);

        var info = InfoFile.Load(FilePaths.InfoPcsPath);
        info.SetTemp = Instance.SetTemp;
        info.SetPump = Instance.SetPump;
        info.PumpIsWet = Instance.PumpIsWet;
        info.SetTankPressure = Instance.SetTankPressure;
        info.SetCellPressure = Instance.SetCellPressure;
        info.MainFlowRate = Instance.MainFlowRate; // 사용자 요청 : DT Pump SV와 독립적인 값이라 따로 저장한다.
        info.PressureToleranceBar = Instance.PressureToleranceBar;
        InfoFile.Save(info, FilePaths.InfoPcsPath);
    }

    // 사용자 요청 : 예측식(캘리브레이션 곡선)만 믿고 열었다 닫으니 실측 압력이 예측의 절반 정도만
    // 들어가는 현상이 있어(100ms 펄스 실측과 연속 개방의 차이로 추정) - 이제는 밸브를 열고 압력을
    // 실시간(100ms 간격)으로 직접 확인하다가 목표에 도달하면 닫는다(진단/안전을 위해 예측식은 상한
    // 시간 계산에만 참고). 닫힌 뒤 상태 텍스트에 "예측 X초 / 실제 Y초"를 남겨 예측식과 실측이 얼마나
    // 차이나는지 매번 눈으로 확인할 수 있게 한다. 닫는 동작(이미 열려있을 때 누르는 경우)은 그대로
    // 즉시 닫고, 진행 중이던 대기 루프도(N2On/H2On이 꺼진 걸 보고) 곧바로 멈춘다.
    // 사용자 요청 : N2/H2 각각 하드웨어 상한(N2=4.5bar, H2=9.5barg)이 있다 - Tank 설정값(SetTankPressure,
    // tb_dtTP)이 이미 그 상한 이상이면 밸브를 여는 동작 자체를 하지 않고 영어 알람 메시지만 띄운다.
    private const double N2MaxOpenPressureBar = 4.5;
    private const double H2MaxOpenPressureBar = 9.5;

    private async void OnToggleN2Predictive()
    {
        bool opening = !N2On;
        // 사용자 요청 : Auto 모드가 아니면 설정압력을 목표로 제어하지 않는(순수 수동 열림/닫힘) 모드이므로
        // 이 상한 경고 자체가 의미가 없다 - Auto 모드일 때만 확인한다.
        if (opening && GasAutoMode && SetTankPressure >= N2MaxOpenPressureBar)
        {
            Views.CustomMessageBox.Show($"N2 maximum is {N2MaxOpenPressureBar:0.0} bar.", "N2 Pressure Limit", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        N2On = !N2On;
        if (opening && GasAutoMode) await RunValveFillDiagnosticAsync(isN2: true, SetTankPressure);
    }

    private async void OnToggleH2Predictive()
    {
        bool opening = !H2On;
        // 사용자 요청 : Auto 모드가 아니면 설정압력을 목표로 제어하지 않는(순수 수동 열림/닫힘) 모드이므로
        // 이 상한 경고 자체가 의미가 없다 - Auto 모드일 때만 확인한다.
        if (opening && GasAutoMode && SetTankPressure >= H2MaxOpenPressureBar)
        {
            Views.CustomMessageBox.Show($"H2 maximum is {H2MaxOpenPressureBar:0.0} barg.", "H2 Pressure Limit", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        H2On = !H2On;
        if (opening && GasAutoMode) await RunValveFillDiagnosticAsync(isN2: false, SetTankPressure);
    }

    private async void OnToggleCellPredictive()
    {
        bool opening = !CellOn;
        CellOn = !CellOn;
        if (opening && GasAutoMode) await RunCellFillDiagnosticAsync();
    }

    // 사용자 요청 : 15초 안에 목표압력에 도달하지 못하면 가스 밸브를 확인하라는 메시지(영어)를 띄운다.
    // 버그 수정 : 열림 신호를 다시 보내기만 하는 재시도는(밸브가 이미 열려있는 상태라 신호 자체에 변화가
    // 없어) 효과가 없었다(사용자 보고 : N2 목표 2bar에서 0.4bar까지만 차고 더 진행되지 않음). 밸브를
    // 실제로 한 번 닫아 상태를 확실히 바꾼 뒤 1초 기다려 압력 센서가 안정화된 값을 읽고, 그래도 목표에
    // 못 미치면 남은 만큼을 다시 채우도록 밸브를 연다 - WorkEngine.WaitForPressureOrPredictedTimeoutAsync와
    // 동일한 정책. 최대 3회까지만 재시도하고, 3회를 다 써도 도달하지 못하면 메시지 없이 그대로 닫고 종료한다.
    // 사용자 요청 : target을 매개변수로 받는다 - N2/H2 버튼은 SetTankPressure를, Cell Auto 채움
    // (RunCellFillDiagnosticAsync)은 SetCellPressure를 목표로 Tank를 채울 때 재사용한다.
    private async Task RunValveFillDiagnosticAsync(bool isN2, double target)
    {
        var hw = HardwareCommunicationService.Instance;
        string gasName = isN2 ? "N2" : "H2";
        double predictedSec = isN2
            ? WorkEngine.PredictN2ValveOpenSeconds(target, TankPressure)
            : WorkEngine.PredictH2ValveOpenSeconds(target, TankPressure);
        const double TimeoutSec = 15.0;
        const int MaxAttempts = 3;
        void SetValve(bool on) { if (isN2) N2On = on; else H2On = on; }

        var totalSw = Stopwatch.StartNew();
        for (int attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            var sw = Stopwatch.StartNew();
            while (TankPressure < target && (isN2 ? N2On : H2On) && sw.Elapsed.TotalSeconds < TimeoutSec)
            {
                await Task.Delay(100);
                hw.RefreshPressuresNow();
            }

            if (TankPressure >= target || !(isN2 ? N2On : H2On)) break;
            if (attempt >= MaxAttempts) break;

            SetValve(false);
            // 사용자 요청 : 밸브를 닫은 뒤 압력 확인은 2초 안정화 후에 한다.
            await Task.Delay(2000);
            hw.RefreshPressuresNow();
            if (TankPressure >= target) break;

            StatusText = $"[WARNING] {gasName} valve: target {target:0.0}bar not reached within {TimeoutSec:0}s (current {TankPressure:0.0}bar). Check the gas valve. Retrying ({attempt}/{MaxAttempts})...";
            SetValve(true);
            // 사용자 요청 : 밸브를 다시 연 직후에는 압력센서 값이 아직 안정화되지 않았을 수 있으므로
            // 2초 기다린 뒤에 값을 읽어 재시도한다.
            await Task.Delay(2000);
            hw.RefreshPressuresNow();
        }
        double actualSec = totalSw.Elapsed.TotalSeconds;

        if (isN2) N2On = false; else H2On = false;

        StatusText = $"{gasName} valve diagnostic - target {target:0.0}bar, current {TankPressure:0.0}bar (predicted {predictedSec:0.00}s / actual {actualSec:0.00}s)";
    }

    // 사용자 요청 : Auto 모드에서 Cell 밸브를 누르면 Main 화면 recipe 측정(WorkEngine.FillCellToTargetAsync)과
    // 같은 방식으로 동작한다 - Cell Pressure 입력값(SetCellPressure)을 목표로, Tank가 부족하면 H2를 열어
    // 채운 뒤(RunValveFillDiagnosticAsync 재사용) Cell을 열어 평형을 맞추고, 그래도 목표에 못 미치면
    // Cell을 닫고 Tank를 다시 채워 재개방하기를 최대 3회, 반대로 목표+0.2bar를 넘으면 Cell을 닫은 채
    // Vent를 짧게 펄스로 열어 덜어내기를 최대 3회 반복한다.
    private async Task RunCellFillDiagnosticAsync()
    {
        var hw = HardwareCommunicationService.Instance;
        double target = SetCellPressure;
        const int MaxFillAttempts = 3;

        for (int attempt = 1; attempt <= MaxFillAttempts; attempt++)
        {
            if (!CellOn) return; // 사용자가 도중에 눌러서 닫았으면 중단

            if (TankPressure < target)
            {
                H2On = true;
                await RunValveFillDiagnosticAsync(isN2: false, target);
                if (!CellOn) return;
            }

            StatusText = "Cell valve diagnostic - waiting for Tank/Cell pressure equalization";
            CellOn = true;
            TimeSpan hold = attempt == 1 ? TimeSpan.FromSeconds(10) : TimeSpan.FromSeconds(2);
            await WaitForCellEqualizationAsync(hold);

            if (CellPressure >= target || attempt >= MaxFillAttempts) break;

            StatusText = $"Cell valve diagnostic - Cell pressure {CellPressure:0.0}bar below target ({target:0.0}bar), refilling ({attempt}/{MaxFillAttempts})";
            CellOn = false;
        }

        double overshootLimit = target + 0.2;
        const int MaxTrimAttempts = 3;
        for (int trim = 1; trim <= MaxTrimAttempts && CellPressure >= overshootLimit; trim++)
        {
            StatusText = $"Cell valve diagnostic - Cell pressure {CellPressure:0.0}bar exceeds target, trimming via Vent ({trim}/{MaxTrimAttempts})";
            CellOn = false;
            VentOn = true;
            await Task.Delay(20);
            VentOn = false;
            await Task.Delay(2000);
            hw.RefreshPressuresNow();
        }

        CellOn = false;
        StatusText = $"Cell valve diagnostic - target {target:0.0}bar, current {CellPressure:0.0}bar";
    }

    private async Task WaitForCellEqualizationAsync(TimeSpan minHold)
    {
        var hw = HardwareCommunicationService.Instance;
        var sw = Stopwatch.StartNew();
        while (CellOn && (sw.Elapsed < minHold || Math.Abs(TankPressure - CellPressure) > 0.1))
        {
            await Task.Delay(500);
            hw.RefreshPressuresNow();
        }
    }

    // sw.md : temp_Run/temp_Stop 명령으로 온도컨트롤러를 동작/정지한다.
    // 사용자 요청 : Emg가 유지되는 동안은 재가동할 수 없다.
    // 사용자 보고 : "SV는 잘 들어갔는데 동작(RUN) ON이 안 됨" - SV는 CommitTempSvAsync가 실제 반영될
    // 때까지 재시도하는데, RUN/STOP 명령(TempRun/TempStop)은 짧은 간격으로 두 번만 보내고 끝이라(재시도
    // 없음) 그 두 번 다 RS-485 순간 오류로 유실되면 화면(IsTempRunning)은 ON인데 실제로는 STOP 상태로
    // 남을 수 있었다. SV 커밋과 같은 방식(세대 번호 + 반영될 때까지 재시도)으로 통일한다.
    private static int _tempRunCommitGeneration;
    // 사용자 보고(전체 브랜치 리뷰 반영) : CommitTempSvAsync와 같은 이유로, 실제 쓰기(hw.SetTemp/TempRun/
    // TempStop)를 세마포로 직렬화하고 세마포를 잡은 직후 세대를 다시 확인한다 - 빠르게 두 번 토글해도
    // 나중 요청이 먼저 실행되어 오래된 요청이 그 뒤에 장치에 반영되는 일이 없게 한다.
    private static readonly SemaphoreSlim _tempRunCommitLock = new(1, 1);
    private void OnToggleTempRun()
    {
        if (!IsTempRunning && Emg) return;
        IsTempRunning = !IsTempRunning;
        bool run = IsTempRunning;
        int myGeneration = Interlocked.Increment(ref _tempRunCommitGeneration);
        int targetVal = run ? TM2_22CB.VAL_RUN : TM2_22CB.VAL_STOP;
        // 사용자 요청(리뷰 반영) : hw.SetTemp/TempRun/TempStop 자체가 블로킹 RS-485 쓰기라 UI 스레드(토글
        // 버튼 클릭 핸들러)에서 직접 부르면 화면이 멈춘다 - Poll()/RunZoneAutoTuneAsync와 동일하게 전부
        // 백그라운드 스레드(Task.Run 델리게이트 안)에서 수행한다.
        _ = Task.Run(async () =>
        {
            var hw = HardwareCommunicationService.Instance;
            await _tempRunCommitLock.WaitAsync();
            try
            {
                if (myGeneration != _tempRunCommitGeneration) return; // 그 사이 더 최신 요청이 들어옴 - 폐기.
                if (run)
                {
                    // 사용자 보고 : 키패드로 SV를 바꿔도 장치에는 반영 안 되고 이전 값이 남아있는 사례 - ON을
                    // 누르는 시점에 현재 SV를 한 번 더 재전송해 이 유실을 자연스럽게 복구한다.
                    hw.SetTemp(SetTemp);
                }
                if (run) hw.TempRun(); else hw.TempStop();
            }
            finally { _tempRunCommitLock.Release(); }
            if (run)
            {
                while (myGeneration == _tempRunCommitGeneration && !hw.IsSafeConfigApplied())
                    await Task.Delay(300);
                if (myGeneration != _tempRunCommitGeneration) return;
            }
            while (myGeneration == _tempRunCommitGeneration && !hw.IsRunStopApplied(targetVal))
                await Task.Delay(300);
        });
    }

    // sw.md : mot_On/mot_Stop 명령으로 펌프를 동작/정지한다. On은 현재 SV(SetPump)/방향(PumpIsWet)으로 구동한다.
    // 사용자 요청 : Emg가 유지되는 동안은 재가동할 수 없다.
    private static int _pumpRunCommitGeneration;
    // 사용자 보고 : "펌프 On/Off 버튼 눌렀을 때 딜레이 있음" - hw.SetPump/PumpStop 자체가 블로킹 RS-485
    // 쓰기라 UI 스레드(토글 버튼 클릭 핸들러)에서 직접 부르면 화면이 멈춘다. OnToggleTempRun(온도 쪽은
    // 이미 이렇게 고쳐져 있었음 - 이 메서드만 그 수정이 누락돼 있었다)과 동일하게 백그라운드 스레드에서
    // 세마포로 직렬화해 수행하고, 반영될 때까지(IsPumpApplied) 기다린다.
    private static readonly SemaphoreSlim _pumpRunCommitLock = new(1, 1);
    private void OnTogglePumpRun()
    {
        if (!IsPumpRunning && Emg) return;
        IsPumpRunning = !IsPumpRunning;
        bool run = IsPumpRunning;
        int myGeneration = Interlocked.Increment(ref _pumpRunCommitGeneration);
        _ = Task.Run(async () =>
        {
            var hw = HardwareCommunicationService.Instance;
            await _pumpRunCommitLock.WaitAsync();
            try
            {
                if (myGeneration != _pumpRunCommitGeneration) return; // 그 사이 더 최신 요청이 들어옴 - 폐기.
                if (run) hw.SetPump(SetPump, PumpIsWet); else hw.PumpStop();
            }
            finally { _pumpRunCommitLock.Release(); }
            while (myGeneration == _pumpRunCommitGeneration && !hw.IsPumpApplied())
                await Task.Delay(300);
        });
    }

    // 하드웨어 미연결 등으로 클릭 즉시 Cell Pressure<=0.1이면 반복문이 await 없이 첫 회차에 바로
    // break되어(=UI 스레드에 한 번도 양보하지 않고 동기적으로 끝나) 점멸이 전혀 보이지 않는다.
    // 이를 막기 위해 실제 캡처 시간과 무관하게 최소한 이 시간만큼은 저장중 상태(점멸)를 유지한다.
    private static readonly TimeSpan DtSaveMinVisibleDuration = TimeSpan.FromMilliseconds(1600);

    // btn_dtSave 클릭 : 저장 중이 아니면 새로 시작하고, 저장 중이면(다시 누르면) 중지 요청으로 처리한다.
    private void OnSaveDtClicked()
    {
        if (IsDtSaving) _dtSaveCts?.Cancel();
        else _ = OnSaveDtAsync();
    }

    // btn_dtSave : Cell Pressure(AI02)를 Main과 동일한 저장간격(recipe.IntervalSec, sw.md m_arrRcp[0,3])
    // 으로 기록해 독립된 xlsx 파일(sheet1=raw: No/Time/Pressure, sheet2=recipe: 저장 당시 DT 화면의
    // Tank/Cell Pressure·펌프·온도 설정값)로 저장한다(Main 그래프/crossover 계산과는 무관, 사용자 요청으로
    // CSV에서 xlsx+recipe 시트로 변경). 클릭 후 최소 1분은 무조건 기록하고, 1분이 지난 뒤부터
    // Cell Pressure가 1.0bar 이하면 그 시점에 종료한다(1분 이내에는 압력이 낮아도 종료하지 않음).
    // 저장 중 버튼을 다시 누르면(OnSaveDtClicked) 그 시점까지의 데이터로 조기 종료한다.
    // 저장 중에는 아이콘이 녹색/원래색으로 점멸하고 버튼 아래 "saving..."이 표시되며, 완료/종료
    // 되면(정상/조기중지 모두) 완료 팝업을 띄운다. Main Work Start가 진행 중이면(IsMainWorking)
    // CanExecute에 의해 버튼 자체가 비활성화되어 서로 겹쳐 쓸 수 없다.
    private async Task OnSaveDtAsync()
    {
        _dtSaveCts = new CancellationTokenSource();
        var ct = _dtSaveCts.Token;
        IsDtSaving = true;
        LedStatus = DtLedStatus.Blue; // 사용자 요청 : DT 화면 저장 측정 중에는 blue
        _dtSaveBlinkOn = true;
        OnPropertyChanged(nameof(DtSaveIconOpacity));
        _dtSaveBlinkTimer.Start();
        var visibleSw = Stopwatch.StartNew();
        string? fullPath = null;
        try
        {
            // sw.md "출력.xlsx 작업 저장값" : raw 시트 저장간격은 m_arrRcp[0,3](Interval Time) = recipe.IntervalSec.
            // 값이 없으면(레시피 미로딩 등) 기본 5초로 저장한다.
            var interval = TimeSpan.FromSeconds(IntervalSec > 0 ? IntervalSec : 5);
            var rows = new List<DtSaveRow>();
            var sw = Stopwatch.StartNew();
            int no = 0;
            try
            {
                while (true)
                {
                    double pressure = CellPressure;
                    rows.Add(new DtSaveRow { No = no++, Time = DateTime.Now, Temperature = PresentTemp, PressureBar = pressure });
                    if (sw.Elapsed >= DtSaveMinDuration && pressure <= DtSaveEarlyStopBar) break;
                    await Task.Delay(interval, ct);
                }
            }
            catch (OperationCanceledException)
            {
                // 저장 버튼을 다시 눌러 중지한 경우 - 그때까지 기록한 데이터는 그대로 저장한다.
            }

            FilePaths.EnsureFolders();
            string path = Path.Combine(FilePaths.OutputDir, $"DT_{DateTime.Now:yyMMdd_HHmmss}.xlsx");
            var result = TryComputeDtResult(rows);
            DtSaveWorkbook.Save(path, rows, SetTankPressure, SetCellPressure, SetPump, SetTemp, result);
            fullPath = path;
            StatusText = $"DT save completed - {Path.GetFileName(path)}";
        }
        catch (Exception ex)
        {
            Views.CustomMessageBox.Show($"저장 중 오류가 발생했습니다: {ex.Message}", "btn_dtSave", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            var remaining = DtSaveMinVisibleDuration - visibleSw.Elapsed;
            if (remaining > TimeSpan.Zero) await Task.Delay(remaining);
            _dtSaveBlinkTimer.Stop();
            IsDtSaving = false;
            LedStatus = DtLedStatus.Yellow; // 사용자 요청 : 저장 종료 후 평상시 상태로 복귀
            _dtSaveCts?.Dispose();
            _dtSaveCts = null;
        }

        if (fullPath != null)
        {
            _dtSaveCompletedFilePath = fullPath;
            DtSaveCompletedFileName = Path.GetFileName(fullPath);
            DtSaveCompletePopupVisible = true;
        }
    }

    // 사용자 요청 : DT 화면 결과 계산은 Recipe 화면에 "현재 입력되어 있는" 값(두께/직경)을 그대로
    // 적용한다 - Recipe를 아직 저장(Save)하지 않았거나 "New"로 초기화해 CurrentRecipe가 null이어도
    // (OnFileNew) LiveRecipeThicknessUm/DiameterMm(RcpViewModel이 입력할 때마다 동기화)로 계산한다.
    // 저장된 CurrentRecipe만 있고 Rcp 화면을 아예 열지 않은 예외적인 경우를 대비해 CurrentRecipe를
    // 보조 폴백으로 둔다. WorkEngine.RunRealAsync/RunSimulatedAsync와 동일하게 PressureOffsetBar=1.0,
    // 윈도우는 목표압력(SetCellPressure) ±PressureToleranceBar를 쓴다. 압력 변화/윈도우 데이터가 부족해 계산이 안 되면
    // null을 반환해 raw만 저장한다.
    private ResultRow? TryComputeDtResult(List<DtSaveRow> rows)
    {
        double thicknessUm = LiveRecipeThicknessUm > 0 ? LiveRecipeThicknessUm : CurrentRecipe?.ThicknessUm ?? 0;
        double diameterMm = LiveRecipeDiameterMm > 0 ? LiveRecipeDiameterMm : CurrentRecipe?.DiameterMm ?? 0;
        if (thicknessUm <= 0 || diameterMm <= 0) return null;
        try
        {
            double interval = IntervalSec > 0 ? IntervalSec : 5;
            var t = rows.Select(r => r.No * interval).ToList();
            var p = rows.Select(r => r.PressureBar).ToList();
            double areaM2 = MembraneGeometry.AreaM2(diameterMm);
            var (lo, hi) = PressureTolerance.WindowAround(SetCellPressure, PressureToleranceBar);
            double cellVolumeDm3 = CurrentRecipe?.CellVolumeDm3 ?? 0.075;
            var calc = CrossoverCalculator.Compute(t, p, areaM2, cellVolumeDm3, thicknessUm, SetTemp, 1.0, lo, hi);
            return new ResultRow
            {
                BlockNo = 1,
                FluxUmolM2S = calc.FluxUmolM2S,
                PermeanceGpu = calc.PermeanceGpu,
                PermeabilityBarrer = calc.PermeabilityBarrer,
                DpBar = calc.DpBar,
                NPointsWindow = calc.NPointsWindow,
                EosModel = calc.EosModel,
            };
        }
        catch (InvalidOperationException)
        {
            return null; // 압력 변화/윈도우 내 데이터 부족 - 계산 없이 raw만 저장
        }
    }

    private void OnOpenDtSaveFile()
    {
        DtSaveCompletePopupVisible = false;
        try { new Views.XlsxViewerWindow(_dtSaveCompletedFilePath).Show(); }
        catch (Exception ex)
        {
            Views.CustomMessageBox.Show($"파일을 열 수 없습니다: {ex.Message}", "btn_dtSave", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    // 사용자 요청 : "RS-485 COM" 버튼을 누르면 감지된 COM 포트 목록을 보여주고 탭해서 고를 수 있게 한다.
    private void OnOpenComPortPicker()
    {
        ComPortOptions.Clear();
        foreach (var port in System.IO.Ports.SerialPort.GetPortNames().OrderBy(p => p))
            ComPortOptions.Add(port);
        ComPortOptionsEmpty = ComPortOptions.Count == 0;
        ComPortPickerVisible = true;
    }

    private void OnSelectComPort(string port)
    {
        HwConfig.Rs485ComPort = port;
        OnPropertyChanged(nameof(Rs485ComPortDisplay));
        ComPortPickerVisible = false;
    }

    private void SyncBlocksFromRecipe()
    {
        Blocks.Clear();
        if (_currentRecipe == null) return;
        foreach (var b in _currentRecipe.Blocks)
        {
            Blocks.Add(new RecipeBlockDisplay
            {
                Temperature = b.Temperature,
                Pressure = b.Pressure,
                IsWet = b.IsWet,
            });
        }
        if (Blocks.Count > 0) Blocks[0].IsActive = true;
    }

    // Work Start 중에는 현재 측정 중인 블록을 가리키고, 작업 시작 전/완료(또는 중지) 후에는
    // SetActiveBlock(0)으로 첫 번째 블록을 "선택된" 기본 상태로 되돌린다(RecipeBlockDisplay.TabFontSize).
    public void SetActiveBlock(int index)
    {
        for (int i = 0; i < Blocks.Count; i++) Blocks[i].IsActive = i == index;
    }

    // 그래프 좌표 변환: 시간(0~ChartMaxTimeSec), 압력(0~ChartMaxPressureBar) -> 플롯 픽셀.
    // 현재(가장 마지막) 블록 시리즈에 점을 추가한다.
    public void AddChartPoint(double timeSec, double pressureBar)
    {
        if (ChartBlocks.Count == 0) return;
        // 사용자 요청 : 가로축을 시작 시점의 고정 추정치가 아니라 실제 측정된 최대 시간 기준으로
        // 늘어나게 한다 - 10분짜리 측정이면 10분이 축 끝, 10시간짜리면 10시간이 축 끝이 되도록
        // timeSec이 현재 축보다 커지면 축 자체를 그만큼 늘린다.
        if (timeSec > ChartMaxTimeSec) ChartMaxTimeSec = timeSec;
        ChartBlocks[^1].RawPoints.Add((timeSec, pressureBar));
        ChartCurrentTimeSec = timeSec;
        ChartCurrentPressureBar = pressureBar;
        HasChartCurrentPoint = true;
        ChartUpdated?.Invoke();
    }

    // 원본(시간/압력) 값을 그 시점의 축(ChartMaxTimeSec/ChartMaxPressureBar) 기준 픽셀 좌표로 환산한다.
    // MainHomeView.xaml.cs가 그릴 때마다 호출해, 축이 늘어나도 모든 점이 같은 기준으로 다시 그려진다.
    public System.Windows.Point ChartPointToPixel(double timeSec, double pressureBar)
    {
        double x = ChartMaxTimeSec <= 0 ? 0 : Math.Clamp(timeSec / ChartMaxTimeSec, 0, 1) * ChartPlotWidth;
        double y = PlotHeight - Math.Clamp(pressureBar / ChartMaxPressureBar, 0, 1) * PlotHeight;
        return new System.Windows.Point(x, y);
    }

    // 레시피 작업을 새로 시작할 때 1회 호출 - 모든 블록이 같은 축을 공유해야 누적해서 겹쳐
    // 그렸을 때 이전 블록 곡선의 좌표가 틀어지지 않는다(블록마다 축을 다시 잡지 않음).
    public void ResetChartForRecipe(double maxPressureBar, double maxTimeSec)
    {
        ChartBlocks.Clear();
        ChartResultsByBlock.Clear();
        ChartMaxPressureBar = Math.Max(maxPressureBar, 1);
        ChartMaxTimeSec = Math.Max(maxTimeSec, 1);
        HasChartCurrentPoint = false;
        ChartUpdated?.Invoke();
    }

    // 사용자 요청 : Hst 화면처럼 블록 하나의 결과 계산이 끝나면(WorkEngine) 곧바로 표시할 수 있도록 저장한다.
    public void SetChartBlockResult(int blockNo, double flux, double permeance, double permeability)
    {
        ChartResultsByBlock[blockNo] = (flux, permeance, permeability);
        ChartUpdated?.Invoke();
    }

    // 블록 하나의 측정을 새로 시작할 때 호출 - 직전 블록은 과거 곡선(40% 투명도)으로 남기고
    // 새 시리즈를 추가한다. Dry=점선/Wet=실선 구분과 범례 라벨은 MainHomeView.xaml.cs에서 그린다.
    public void StartChartBlock(int blockNo, string label, bool isWet, Brush color)
    {
        if (ChartBlocks.Count > 0) ChartBlocks[^1].Opacity = 0.4;
        ChartBlocks.Add(new ChartBlockSeries { BlockNo = blockNo, Label = label, IsWet = isWet, Color = color });
        ChartUpdated?.Invoke();
    }

    // 레시피 전체가 끝나면 마지막 블록도 더 이상 "진행 중"이 아니므로 나머지와 같은 과거(40%) 취급한다.
    public void FinishChartBlocks()
    {
        if (ChartBlocks.Count == 0) return;
        ChartBlocks[^1].Opacity = 0.4;
        ChartUpdated?.Invoke();
    }
}
