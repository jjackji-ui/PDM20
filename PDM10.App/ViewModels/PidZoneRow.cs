using System.Windows;
using PDM10.App.Common;
using PDM10.App.Hardware;

namespace PDM10.App.ViewModels;

// DT 화면 "PID 구간 설정" 팝업의 구간 1행(PidZoneSchedule.Zones[ZoneIndex]에 대응).
public class PidZoneRow(int zoneIndex) : ViewModelBase
{
    public int ZoneIndex { get; } = zoneIndex;

    private string _rangeLabel = "";
    public string RangeLabel { get => _rangeLabel; set => SetField(ref _rangeLabel, value); }

    private bool _isTuned;
    public bool IsTuned { get => _isTuned; set => SetField(ref _isTuned, value); }

    private string _pidDisplay = "";
    public string PidDisplay { get => _pidDisplay; set => SetField(ref _pidDisplay, value); }

    private string _statusText = "";
    public string StatusText { get => _statusText; set => SetField(ref _statusText, value); }

    private bool _isTuningInProgress;
    public bool IsTuningInProgress
    {
        get => _isTuningInProgress;
        set { if (SetField(ref _isTuningInProgress, value)) { OnPropertyChanged(nameof(TuneButtonVisibility)); OnPropertyChanged(nameof(CancelButtonVisibility)); } }
    }

    public Visibility TuneButtonVisibility => IsTuningInProgress ? Visibility.Collapsed : Visibility.Visible;
    public Visibility CancelButtonVisibility => IsTuningInProgress ? Visibility.Visible : Visibility.Collapsed;

    public void RefreshFrom(PidZoneEntry entry, double boundaryB1, double boundaryB2)
    {
        double low = ZoneIndex switch { 0 => 30, 1 => boundaryB1, _ => boundaryB2 };
        double high = ZoneIndex switch { 0 => boundaryB1, 1 => boundaryB2, _ => 80 };
        RangeLabel = $"{low:0.#}~{high:0.#}°C";
        IsTuned = entry.IsTuned;
        PidDisplay = entry.IsTuned
            ? $"P={entry.ProportionalBandRaw} I={entry.IntegralTimeSec}s D={entry.DerivationTimeSec}s"
            : "미실행";
        StatusText = entry.IsTuned ? "튜닝완료" : "미실행";
    }
}
