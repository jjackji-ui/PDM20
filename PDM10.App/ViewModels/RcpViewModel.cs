using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using PDM10.App.Common;
using PDM10.App.IO;
using PDM10.App.Services;

namespace PDM10.App.ViewModels;

// userC_Rcp : Recipe 생성/수정 (ui.pdf 참고). \Recipe\*.rcp 파일 New/Open/Save 연동.
// New/Open/Save 시 AppState.CurrentRecipe에도 반영되어 mainWin(pn_Rcp/pn_subRcp/cht_Main)과 Work Start가 참조한다.
public class RcpViewModel : ViewModelBase
{
    private string _recipeName = "";
    private double _thicknessUm;
    private double _diameterMm = 50;
    private readonly List<(string Name, double DiameterMm, double GasVolumeMl)> _cellTypePresets;
    private int _intervalSec;
    private string _materialType = "";
    private string _manufacturer = "";

    public string RecipeName { get => _recipeName; set => SetField(ref _recipeName, value); }
    public ObservableCollection<string> CellTypeOptions { get; } = new();

    private string _selectedCellType = "Manual";
    public string SelectedCellType
    {
        get => _selectedCellType;
        set
        {
            if (!SetField(ref _selectedCellType, value)) return;
            OnPropertyChanged(nameof(IsManualCellType));
            IsCellDetailsExpanded = value == "Manual";
            OnPropertyChanged(nameof(IsCellDetailsVisible));
            OnPropertyChanged(nameof(IsCellDetailsToggleVisible));
            OnPropertyChanged(nameof(MaterialFieldsTop));
            if (value == "Manual") return;

            var preset = _cellTypePresets.FirstOrDefault(p => p.Name == value);
            if (preset.Name == null) return;
            DiameterMm = preset.DiameterMm;
            CellVolumeMl = preset.GasVolumeMl;
        }
    }

    public bool IsManualCellType => SelectedCellType == "Manual";
    private bool _isCellDetailsExpanded = true;
    public bool IsCellDetailsExpanded
    {
        get => _isCellDetailsExpanded;
        set
        {
            if (!SetField(ref _isCellDetailsExpanded, value)) return;
            OnPropertyChanged(nameof(IsCellDetailsVisible));
            OnPropertyChanged(nameof(MaterialFieldsTop));
            OnPropertyChanged(nameof(CellDetailsToggleIcon));
        }
    }

    public bool IsCellDetailsVisible => IsManualCellType || IsCellDetailsExpanded;
    public bool IsCellDetailsToggleVisible => !IsManualCellType;
    public double MaterialFieldsTop => IsCellDetailsVisible ? 358 : 238;
    public string CellDetailsToggleIcon => IsCellDetailsExpanded ? "\uE70E" : "\uE70D";

    // 사용자 요청 : DT 화면의 결과 계산이 Recipe 화면에 "현재 입력되어 있는" 값을 그대로 쓸 수 있도록,
    // 저장 여부와 무관하게 값이 바뀔 때마다 AppState.LiveRecipeThicknessUm/DiameterMm에 동기화한다.
    public double ThicknessUm
    {
        get => _thicknessUm;
        set { if (SetField(ref _thicknessUm, value)) AppState.Instance.LiveRecipeThicknessUm = value; }
    }
    public double DiameterMm
    {
        get => _diameterMm;
        set { if (SetField(ref _diameterMm, value)) AppState.Instance.LiveRecipeDiameterMm = value; }
    }

    // 사용자 요청 : Cell Volume은 Rcp 화면(MBR Thickness/Diameter 옆)에 있는 값이므로 recipe마다
    // 따로 저장한다(.rcp 파일) - 예전처럼 hwconfig.txt를 공유하는 전역 설정이 아니다.
    private double _cellVolumeDm3 = 0.075;
    public double CellVolumeDm3
    {
        get => _cellVolumeDm3;
        set { if (SetField(ref _cellVolumeDm3, value)) OnPropertyChanged(nameof(CellVolumeMl)); }
    }
    // 사용자 요청 : Recipe 화면의 입력/표시 단위는 ml로 바꾸되, 내부 저장(recipe.rcp/CellVolumeDm3)과
    // 계산 알고리즘(crossover.py/intake.py 기준, dm³ 단위)은 그대로 dm³를 쓴다 - 화면 경계에서만
    // ml<->dm³ 환산한다(1dm³=1000ml).
    public double CellVolumeMl
    {
        get => _cellVolumeDm3 * 1000;
        set => CellVolumeDm3 = value / 1000;
    }
    // 사용자 요청 : Interval Time 편집 UI는 Recipe 화면에서 없앴지만(Main 화면으로 이동), 저장/로드
    // 시 값이 유지되도록 프로퍼티 자체는 그대로 둔다(ReloadFromAppState가 CurrentRecipe에서 동기화).
    public int IntervalSec { get => _intervalSec; set => SetField(ref _intervalSec, value); }
    public string MaterialType { get => _materialType; set => SetField(ref _materialType, value); }
    public string Manufacturer { get => _manufacturer; set => SetField(ref _manufacturer, value); }

    // 사용자 요청 : N2 Pressure/Fuzz Count(질소 퍼지 목표압력/반복 횟수)는 Main 화면에서 편집한다
    // (AppState.N2PressureBar/PurgeCount가 CurrentRecipe에 직접 반영). 이 화면엔 편집 UI가 없지만,
    // 저장(OnFileSave)/로드 시 값이 유지되도록 여기서도 추적한다.
    private int _n2PressureBar = 4;
    public int N2PressureBar { get => _n2PressureBar; set => SetField(ref _n2PressureBar, value); }
    private int _purgeCount = 3;
    public int PurgeCount { get => _purgeCount; set => SetField(ref _purgeCount, value); }

    public ObservableCollection<RecipeBlockDisplay> Blocks { get; private set; } = new()
    {
        new() { Temperature = 30, Pressure = 5, IsWet = false, IsActive = true },
    };

    public RecipeBlockDisplay SelectedBlock => Blocks.FirstOrDefault(b => b.IsActive) ?? Blocks[0];

    // 사용자 요청 : 블록이 최대 10개 다 차면 '+' 아이콘 아래에 "Max" 글자를 표기한다.
    public bool IsAtMaxBlocks => Blocks.Count >= 10;
    public Visibility MaxBlockLabelVisibility => IsAtMaxBlocks ? Visibility.Visible : Visibility.Collapsed;

    public ICommand FileNewCommand { get; }
    public ICommand FileOpenCommand { get; }
    public ICommand FileSaveCommand { get; }
    public ICommand DeleteBlockCommand { get; }
    public ICommand AddBlockCommand { get; }
    public ICommand SelectBlockCommand { get; }
    public ICommand SortBlocksCommand { get; }
    public ICommand ToggleCellInfoCommand { get; }
    public ICommand ToggleCellDetailsCommand { get; }

    // 사용자 요청 : 정보(i) 아이콘을 누르면 키보드 자리(같은 위치/크기)에 D:\System\cell.pcs 내용을
    // 그대로 보여준다 - 키보드와 서로 배타적으로 표시되며(CellInfoVisible=true면 키보드는 숨김),
    // recipe 블록이나 변수 입력란에 포커스가 가면(RcpView.xaml.cs RcpTextBox_GotFocus) 자동으로
    // 다시 꺼져 키보드가 보이게 된다.
    private bool _cellInfoVisible;
    public bool CellInfoVisible
    {
        get => _cellInfoVisible;
        set { if (SetField(ref _cellInfoVisible, value)) { OnPropertyChanged(nameof(KeyboardVisible)); OnPropertyChanged(nameof(LogoVisible)); } }
    }
    // 사용자 요청 : 키보드는 실제로 입력이 필요한 순간(recipe 블록/변수 입력란에 포커스가 있을 때)에만
    // 보이고, 그 외(초기 화면 등)에는 logo_660 이미지를 기본으로 띄운다 - RcpTextBox_GotFocus/LostFocus가
    // 이 값을 켜고 끈다.
    private bool _keyboardNeeded;
    public bool KeyboardNeeded
    {
        get => _keyboardNeeded;
        set { if (SetField(ref _keyboardNeeded, value)) { OnPropertyChanged(nameof(KeyboardVisible)); OnPropertyChanged(nameof(LogoVisible)); } }
    }
    public bool KeyboardVisible => KeyboardNeeded && !CellInfoVisible;
    // 사용자 요청 : 키보드/정보 패널 자리(224,80,660,326)의 기본(디폴트) 화면 - 둘 다 필요 없을 때 표시.
    public bool LogoVisible => !KeyboardNeeded && !CellInfoVisible;
    private string _cellPcsContent = "";
    public string CellPcsContent { get => _cellPcsContent; set => SetField(ref _cellPcsContent, value); }

    public RcpViewModel()
    {
        _cellTypePresets = LoadCellTypePresets();
        foreach (var preset in _cellTypePresets)
            CellTypeOptions.Add(preset.Name);
        CellTypeOptions.Add("Manual");

        FileNewCommand = new RelayCommand(_ => OnFileNew());
        FileOpenCommand = new RelayCommand(_ => OnFileOpen());
        FileSaveCommand = new RelayCommand(_ => OnFileSave());
        DeleteBlockCommand = new RelayCommand(_ => OnDeleteBlock(), _ => Blocks.Count > 1);
        AddBlockCommand = new RelayCommand(_ => OnAddBlock(), _ => Blocks.Count < 10);
        SelectBlockCommand = new RelayCommand(p => OnSelectBlock((RecipeBlockDisplay)p!));
        SortBlocksCommand = new RelayCommand(_ => SortBlocks());
        ToggleCellInfoCommand = new RelayCommand(_ => OnToggleCellInfo());
        ToggleCellDetailsCommand = new RelayCommand(_ =>
        {
            if (!IsManualCellType) IsCellDetailsExpanded = !IsCellDetailsExpanded;
        });

        if (AppState.Instance.CurrentRecipe != null) LoadFromData(AppState.Instance.CurrentRecipe);
        else SnapshotSaved();

        // 사용자 요청 : 저장하지 않은 변경사항이 있으면 화면을 나갈 때 물어본다(MainViewModel.Navigate 참고).
        AppState.Instance.RecipeHasUnsavedChanges = () => IsDirty;
        AppState.Instance.RequestRecipeSave = OnFileSave;
    }

    // 사용자 요청 : 저장/로드 시점의 스냅샷과 현재 값을 비교해 변경 여부를 판단한다(각 컨트롤마다
    // PropertyChanged를 개별로 걸 필요 없이 화면을 나갈 때 한 번만 값으로 비교하면 되므로 더 단순하다).
    private RecipeData? _savedSnapshot;
    public bool IsDirty => !RecipeEquals(_savedSnapshot, ToData());
    private void SnapshotSaved() => _savedSnapshot = ToData();

    private static bool RecipeEquals(RecipeData? a, RecipeData? b)
    {
        if (a == null || b == null) return a == b;
        if (a.Name != b.Name || a.CellType != b.CellType || a.ThicknessUm != b.ThicknessUm || a.DiameterMm != b.DiameterMm ||
            a.CellVolumeDm3 != b.CellVolumeDm3 ||
            a.IntervalSec != b.IntervalSec || a.MaterialType != b.MaterialType || a.Manufacturer != b.Manufacturer ||
            a.N2PressureBar != b.N2PressureBar || a.PurgeCount != b.PurgeCount)
            return false;
        if (a.Blocks.Count != b.Blocks.Count) return false;
        for (int i = 0; i < a.Blocks.Count; i++)
        {
            var x = a.Blocks[i];
            var y = b.Blocks[i];
            if (x.Temperature != y.Temperature || x.Pressure != y.Pressure || x.IsWet != y.IsWet) return false;
        }
        return true;
    }

    // 사용자 요청: userC_Rcp는 항상 mainWin(AppState.CurrentRecipe)의 현재 recipe를 그대로 보여준다.
    // 화면이 다시 보일 때마다(Visibility 전환) 호출한다 - userC_Hst의 ReloadList와 동일 패턴.
    public void ReloadFromAppState()
    {
        if (AppState.Instance.CurrentRecipe != null) LoadFromData(AppState.Instance.CurrentRecipe);
    }

    // 사용자 요청: Dry 블록을 먼저(저온->고온), 그 다음 Wet 블록을(저온->고온) 자동 정렬해
    // 화면에 보여주고 저장한다. Blocks를 통째로 새 컬렉션으로 교체하면(특히 Add 직후 연달아
    // 호출될 때) ItemsControl의 컨테이너 생성이 꼬여 탭이 사라지는 현상이 있었다 - 같은
    // ObservableCollection 인스턴스에서 Move()만 사용해 제자리 재배열한다(바인딩 재연결 없음).
    private void SortBlocks()
    {
        var sorted = Blocks.OrderBy(b => b.IsWet).ThenBy(b => b.Temperature).ToList();
        for (int i = 0; i < sorted.Count; i++)
        {
            int oldIndex = Blocks.IndexOf(sorted[i]);
            if (oldIndex != i) Blocks.Move(oldIndex, i);
        }
        OnPropertyChanged(nameof(SelectedBlock));
    }

    // tab_rcpList의 블록을 탭하면 그 블록을 편집 대상으로 전환한다. 전환 시점에 직전까지
    // 편집하던 블록의 최종 온도/Dry-Wet 값을 기준으로 재정렬해 순서를 항상 최신으로 유지한다.
    private void OnSelectBlock(RecipeBlockDisplay block)
    {
        SortBlocks();
        foreach (var b in Blocks) b.IsActive = ReferenceEquals(b, block);
        OnPropertyChanged(nameof(SelectedBlock));
    }

    private void LoadFromData(RecipeData data)
    {
        RecipeName = data.Name;
        ThicknessUm = data.ThicknessUm;
        DiameterMm = data.DiameterMm;
        CellVolumeDm3 = data.CellVolumeDm3;
        if (!string.IsNullOrWhiteSpace(data.CellType) && CellTypeOptions.Contains(data.CellType))
            SelectedCellType = data.CellType;
        else
            SelectCellTypeForCurrentValues();
        IntervalSec = data.IntervalSec;
        MaterialType = data.MaterialType;
        Manufacturer = data.Manufacturer;
        N2PressureBar = data.N2PressureBar;
        PurgeCount = data.PurgeCount;

        var blocks = data.Blocks.Select((b, i) => new RecipeBlockDisplay
        {
            Temperature = b.Temperature,
            Pressure = b.Pressure,
            IsWet = b.IsWet,
            IsActive = i == 0,
        }).ToList();
        if (blocks.Count == 0) blocks.Add(new RecipeBlockDisplay { IsActive = true });
        Blocks = new ObservableCollection<RecipeBlockDisplay>(blocks);
        OnPropertyChanged(nameof(Blocks));
        OnPropertyChanged(nameof(SelectedBlock));
        NotifyMaxBlocksChanged();
        SortBlocks();
        SnapshotSaved();
    }

    private void NotifyMaxBlocksChanged()
    {
        OnPropertyChanged(nameof(IsAtMaxBlocks));
        OnPropertyChanged(nameof(MaxBlockLabelVisibility));
    }

    private RecipeData ToData() => new()
    {
        Name = RecipeName,
        CellType = SelectedCellType,
        ThicknessUm = ThicknessUm,
        DiameterMm = DiameterMm,
        CellVolumeDm3 = CellVolumeDm3,
        IntervalSec = IntervalSec,
        MaterialType = MaterialType,
        Manufacturer = Manufacturer,
        N2PressureBar = N2PressureBar,
        PurgeCount = PurgeCount,
        Blocks = Blocks.Select((b, i) => new RecipeBlockData
        {
            Index = i + 1,
            Temperature = b.Temperature,
            Pressure = b.Pressure,
            IsWet = b.IsWet,
        }).ToList(),
    };

    private void OnFileNew()
    {
        // ui.pdf btn_rcpFileNew : 전체 데이터 초기화, tab_rcpList는 1개만 남김
        RecipeName = "";
        ThicknessUm = 0;
        DiameterMm = 0;
        SelectedCellType = "Manual";
        IntervalSec = 0;
        MaterialType = "";
        Manufacturer = "";
        N2PressureBar = 0;
        PurgeCount = 0;
        Blocks = new ObservableCollection<RecipeBlockDisplay> { new() { Temperature = 0, Pressure = 0, IsWet = false, IsActive = true } };
        OnPropertyChanged(nameof(Blocks));
        OnPropertyChanged(nameof(SelectedBlock));
        NotifyMaxBlocksChanged();
        AppState.Instance.CurrentRecipe = null;
        SnapshotSaved();
    }

    // 사용자 요청 : 정보(i) 아이콘 클릭 - D:\System\cell.pcs 내용을 그대로 읽어 키보드 자리에 보여준다.
    // 다시 누르면 닫힌다(토글). 파일이 없으면 안내 문구를 대신 보여준다.
    private void OnToggleCellInfo()
    {
        if (CellInfoVisible) { CellInfoVisible = false; return; }
        const string path = @"D:\System\cell.pcs";
        try
        {
            CellPcsContent = File.Exists(path) ? FormatCellInfo(File.ReadAllText(path)) : $"파일을 찾을 수 없습니다: {path}";
        }
        catch (Exception ex)
        {
            CellPcsContent = $"파일을 읽는 중 오류가 발생했습니다: {ex.Message}";
        }
        CellInfoVisible = true;
    }

    internal static string FormatCellInfo(string content)
    {
        return string.Join(Environment.NewLine, content.Split('\n').Select(line =>
        {
            string normalizedLine = line.TrimEnd('\r');
            int slash = normalizedLine.IndexOf('/');
            if (slash < 0) return normalizedLine;

            int comma = normalizedLine.IndexOf(',', slash + 1);
            if (comma < 0) return normalizedLine;

            string diameter = normalizedLine[(slash + 1)..comma].Trim();
            string gasVolume = normalizedLine[(comma + 1)..].Trim();
            if (!double.TryParse(diameter, NumberStyles.Float, CultureInfo.InvariantCulture, out _) ||
                !double.TryParse(gasVolume, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
                return normalizedLine;

            return $"{normalizedLine[..(slash + 1)]} MBR Diameter: {diameter}mm, Gas Volume: {gasVolume}ml";
        }));
    }

    internal static List<(string Name, double DiameterMm, double GasVolumeMl)> ParseCellTypePresets(string content)
    {
        var presets = new List<(string Name, double DiameterMm, double GasVolumeMl)>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string sourceLine in content.Split('\n'))
        {
            string line = sourceLine.Trim();
            int slash = line.IndexOf('/');
            if (slash <= 0) continue;

            int comma = line.IndexOf(',', slash + 1);
            if (comma < 0) continue;

            string name = line[..slash].Trim();
            string diameterText = line[(slash + 1)..comma].Trim();
            string volumeText = line[(comma + 1)..].Trim();
            if (name.Length == 0 || name.Equals("Manual", StringComparison.OrdinalIgnoreCase) || !names.Add(name) ||
                !double.TryParse(diameterText, NumberStyles.Float, CultureInfo.InvariantCulture, out double diameter) ||
                !double.TryParse(volumeText, NumberStyles.Float, CultureInfo.InvariantCulture, out double volume) ||
                !double.IsFinite(diameter) || !double.IsFinite(volume))
                continue;

            presets.Add((name, diameter, volume));
        }
        return presets;
    }

    private static List<(string Name, double DiameterMm, double GasVolumeMl)> LoadCellTypePresets()
    {
        const string path = @"D:\System\cell.pcs";
        return File.Exists(path) ? ParseCellTypePresets(File.ReadAllText(path)) : new();
    }

    private void SelectCellTypeForCurrentValues()
    {
        var preset = _cellTypePresets.FirstOrDefault(p =>
            Math.Abs(p.DiameterMm - DiameterMm) < 0.000001 &&
            Math.Abs(p.GasVolumeMl - CellVolumeMl) < 0.000001);
        SelectedCellType = preset.Name ?? "Manual";
    }

    private void OnFileOpen()
    {
        FilePaths.EnsureFolders();
        var dlg = new OpenFileDialog
        {
            InitialDirectory = FilePaths.RecipeDir,
            Filter = "Recipe files (*.rcp)|*.rcp",
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            var data = RecipeFile.Load(dlg.FileName);
            LoadFromData(data);
            AppState.Instance.CurrentRecipe = data;
            // 버그 수정 : 열기만 하고 편집을 하지 않으면 LoadFromData가 곧바로 SnapshotSaved()를 불러
            // IsDirty가 false가 되므로, Save 버튼도 안 누르고 종료 시 자동저장(RecipeHasUnsavedChanges
            // 확인)도 걸리지 않아 info.pcs의 마지막 recipe 파일명이 갱신되지 않았다(사용자 보고 : "불러오기
            // 한 뒤 값이 저장 안됨"). 열기에 성공하면 편집 여부와 무관하게 여기서 바로 갱신한다.
            UpdateLastRecipeName(data.Name);
        }
        // 사용자 보고 : 엑셀 등 다른 프로그램에서 같은 .rcp 파일을 열어둔 채로 여기서도 열려고 하면
        // "다른 프로세스가 사용 중" IOException이 그대로 영어 메시지로 떠서 원인을 알기 어려웠다 -
        // 원인을 바로 알 수 있는 한국어 안내로 바꾼다.
        catch (IOException)
        {
            Views.CustomMessageBox.Show("다른 프로그램(엑셀 등)에서 이 recipe 파일을 열어 사용 중입니다. 닫고 다시 시도하세요.", "btn_rcpFileOpen", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            Views.CustomMessageBox.Show($"recipe 파일을 여는 중 오류: {ex.Message}", "btn_rcpFileOpen", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OnFileSave()
    {
        if (string.IsNullOrWhiteSpace(RecipeName))
        {
            Views.CustomMessageBox.Show("Recipe Name을 입력하세요.", "btn_rcpFileSave", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        SortBlocks();
        var data = ToData();
        // 버그 수정 : 이 저장에 try/catch가 없어서, 엑셀 등 다른 프로그램이 같은 .rcp 파일을 열어둔
        // 상태로 저장을 누르면 IOException이 그대로 앱을 죽였다(App.xaml.cs의 전역 예외 처리기가
        // 잡아 크래시 로그를 남기고 종료). 열기(OnFileOpen)와 동일하게 안내 후 저장을 취소한다.
        try
        {
            RecipeFile.Save(data, FilePaths.RecipePath(RecipeName));
            // 버그 수정 : 여기서 저장해도 info.pcs의 LastRecipeName이 갱신되지 않아, Work Start를 한 번도
            // 하지 않고 종료하면 다음 시작 시 이 저장 내용이 아니라 이전 LastRecipeName(또는 기본 recipe)이
            // 불려와 "수정/저장한 게 없어진 것처럼" 보였다(사용자 보고). 저장할 때마다 여기서도 갱신한다.
            UpdateLastRecipeName(RecipeName);
        }
        catch (IOException)
        {
            Views.CustomMessageBox.Show("다른 프로그램(엑셀 등)에서 이 recipe 파일을 열어 사용 중입니다. 닫고 다시 시도하세요.", "btn_rcpFileSave", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        AppState.Instance.CurrentRecipe = data;
        SnapshotSaved();
    }

    // OnFileOpen/OnFileSave 공용 - info.pcs의 "마지막 recipe 파일명"을 갱신해 다음 시작 때 이 recipe가
    // 다시 불려오도록 한다. 다른 필드(SerialNo 등)는 그대로 두기 위해 먼저 불러온 뒤 이 값만 바꿔 저장한다.
    private static void UpdateLastRecipeName(string recipeName)
    {
        var info = InfoFile.Load(FilePaths.InfoPcsPath);
        info.LastRecipeName = recipeName;
        InfoFile.Save(info, FilePaths.InfoPcsPath);
    }

    private void OnDeleteBlock()
    {
        var active = SelectedBlock;
        Blocks.Remove(active);
        if (Blocks.Count > 0 && !Blocks.Any(b => b.IsActive)) Blocks[0].IsActive = true;
        OnPropertyChanged(nameof(SelectedBlock));
        NotifyMaxBlocksChanged();
    }

    // 사용자 요청 : '+'로 블록을 추가하면 새 블록의 온도 텍스트박스에 바로 포커스를 주고 전체 선택해
    // 곧바로 숫자를 눌러 입력할 수 있게 한다 - 포커스는 시각 트리(ItemsControl 컨테이너)에 접근해야
    // 하므로 뷰모델이 아니라 코드비하인드(RcpView.xaml.cs)에서 처리한다.
    public event Action<RecipeBlockDisplay>? BlockAdded;

    private void OnAddBlock()
    {
        // ui.pdf btn_rcpBlPlus : 초기값 온도 30, 압력 5, wet.
        // 사용자 요청 : 새 블록은 항상 맨 끝에 추가되어야 하므로 SortBlocks()를 호출하지 않는다
        // (호출하면 온도/Dry-Wet 기준 정렬 때문에 중간 어딘가로 옮겨갈 수 있다). 정렬은 블록을
        // 선택하거나(OnSelectBlock) 저장할 때(OnFileSave)만 적용된다.
        foreach (var b in Blocks) b.IsActive = false;
        var newBlock = new RecipeBlockDisplay { Temperature = 30, Pressure = 5, IsWet = true, IsActive = true };
        Blocks.Add(newBlock);
        OnPropertyChanged(nameof(SelectedBlock));
        NotifyMaxBlocksChanged();
        BlockAdded?.Invoke(newBlock);
    }
}
