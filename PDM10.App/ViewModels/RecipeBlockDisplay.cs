using System.Windows;
using System.Windows.Media;
using PDM10.App.Common;

namespace PDM10.App.ViewModels;

// mainWin pn_subRcp / userC_Rcp tab_rcpList 표시용 (m_arrRcp[1~10,] 블록 1개에 대응, ui.pdf 참고)
public class RecipeBlockDisplay : ViewModelBase
{
    private int _temperature;
    private double _pressure;
    private bool _isWet;
    private bool _isActive;

    public int Temperature
    {
        get => _temperature;
        set { if (SetField(ref _temperature, value)) { OnPropertyChanged(nameof(TempLabel)); OnPropertyChanged(nameof(TempColor)); } }
    }
    public double Pressure
    {
        get => _pressure;
        set { if (SetField(ref _pressure, value)) OnPropertyChanged(nameof(PressureLabel)); }
    }
    public bool IsWet
    {
        get => _isWet;
        set { if (SetField(ref _isWet, value)) { OnPropertyChanged(nameof(DryWetText)); OnPropertyChanged(nameof(DryWetIcon)); } }
    }
    public bool IsActive
    {
        get => _isActive;
        set
        {
            if (SetField(ref _isActive, value))
            {
                OnPropertyChanged(nameof(TabPadding));
                OnPropertyChanged(nameof(TabOpacity));
                OnPropertyChanged(nameof(ActiveBorderThickness));
                OnPropertyChanged(nameof(ActiveLabelsVisibility));
                OnPropertyChanged(nameof(CompactVisibility));
                OnPropertyChanged(nameof(TabFontSize));
                OnPropertyChanged(nameof(TabWidth));
            }
        }
    }

    public string TempLabel => $"{Temperature}°C";
    public string PressureLabel => Pressure.ToString("0.#");
    public string DryWetText => IsWet ? "Wet" : "Dry";
    // 사용자 요청 : img/icon_Dry.png(빗금 친 물방울) / img/icon_Wet.png(물방울) 아이콘으로 표시.
    public string DryWetIcon => IsWet ? "/img/icon_Wet.png" : "/img/icon_Dry.png";

    public Brush TempColor => ColorForTemp(Temperature);

    // 39도 이하 파랑, 40~49/50~59/60~69/70~79/80이상 순서로 색상 (ui.pdf cht_Main 색상 규칙)
    // cht_Main 누적 그래프(WorkEngine)도 블록 구분을 위해 동일 색상표를 재사용한다.
    public static Brush ColorForTemp(int temperature) => new SolidColorBrush(temperature switch
    {
        <= 39 => Color.FromRgb(0x2D, 0x6C, 0xDF),
        <= 49 => Color.FromRgb(0x2F, 0xAE, 0x60),
        <= 59 => Color.FromRgb(0x8B, 0xC3, 0x4A),
        <= 69 => Color.FromRgb(0xF5, 0xA6, 0x23),
        <= 79 => Color.FromRgb(0xFF, 0x7A, 0x00),
        _ => Color.FromRgb(0xE5, 0x39, 0x35),
    });

    public Thickness TabPadding => IsActive ? new Thickness(16, 6, 16, 6) : new Thickness(8, 4, 8, 4);
    public double TabWidth => IsActive ? 152 : double.NaN;
    public double TabOpacity => IsActive ? 1.0 : 0.55;
    // mainWin(현재 측정/선택 블록)·userC_Rcp(현재 편집 블록) 공용 : 활성 블록만 크게 표시.
    public double TabFontSize => IsActive ? 27 : 18;
    public Thickness ActiveBorderThickness => IsActive ? new Thickness(0, 0, 0, 3) : new Thickness(0);
    public Visibility ActiveLabelsVisibility => IsActive ? Visibility.Visible : Visibility.Collapsed;
    public Visibility CompactVisibility => IsActive ? Visibility.Collapsed : Visibility.Visible;
}
