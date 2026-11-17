using System.Windows;
using System.Windows.Input;
using PDM10.App.Common;
using PDM10.App.Data;
using PDM10.App.Services;

namespace PDM10.App.ViewModels;

public enum ActiveView { Main, Rcp, Hst, Dt }
public enum MainButtonMode { Start, Stop, Main }

public class MainViewModel : ViewModelBase
{
    private ActiveView _currentView = ActiveView.Main;
    private bool _isWorking;
    private bool _isShutdownPopupVisible;
    private CancellationTokenSource? _workCts;

    public MainViewModel()
    {
        NavigateCommand = new RelayCommand(p => Navigate((string)p!));
        MainToggleCommand = new RelayCommand(_ => OnMainToggle());
        PowCommand = new RelayCommand(_ => IsShutdownPopupVisible = true);
        ProgramExitCommand = new RelayCommand(_ => OnExitConfirm(shutdownPc: false));
        PcShutdownCommand = new RelayCommand(_ => OnExitConfirm(shutdownPc: true));
        ShutdownCancelCommand = new RelayCommand(_ => IsShutdownPopupVisible = false);

        // 사용자 요청 : USB가 꽂히면 Hst 화면으로 자동 이동한다(복사 창은 HstViewModel이 같은 이벤트로 띄움).
        // Navigate()를 그대로 써서 Rcp 화면에서 저장 안 한 변경이 있으면 기존과 동일하게 저장 여부부터 묻는다.
        AppState.Instance.UsbInserted += () => Navigate("Hst");
    }

    public ActiveView CurrentView
    {
        get => _currentView;
        private set
        {
            if (SetField(ref _currentView, value))
            {
                OnPropertyChanged(nameof(IsMainVisible));
                OnPropertyChanged(nameof(IsRcpVisible));
                OnPropertyChanged(nameof(IsHstVisible));
                OnPropertyChanged(nameof(IsDtVisible));
                OnPropertyChanged(nameof(MainButtonMode));
                OnPropertyChanged(nameof(RcpButtonImage));
                OnPropertyChanged(nameof(HstButtonImage));
                OnPropertyChanged(nameof(DtButtonImage));
            }
        }
    }

    public bool IsWorking
    {
        get => _isWorking;
        private set
        {
            if (SetField(ref _isWorking, value))
            {
                OnPropertyChanged(nameof(MainButtonMode));
                AppState.Instance.IsMainWorking = value; // btn_dtSave가 Main 작업 중엔 못 쓰도록 미러링
            }
        }
    }

    public bool IsMainVisible => CurrentView == ActiveView.Main;
    public bool IsRcpVisible => CurrentView == ActiveView.Rcp;
    public bool IsHstVisible => CurrentView == ActiveView.Hst;
    public bool IsDtVisible => CurrentView == ActiveView.Dt;

    // pn_Menu btn_Rcp/Hst/DT : 해당 화면이 활성화되어 있으면 _On 아이콘, 아니면 기본 아이콘(사용자 요청)
    public string RcpButtonImage => IsRcpVisible ? "/img/btn_Rcp_On.png" : "/img/btn_Rcp.png";
    public string HstButtonImage => IsHstVisible ? "/img/btn_Hst_On.png" : "/img/btn_Hst.png";
    public string DtButtonImage => IsDtVisible ? "/img/btn_DT_On.png" : "/img/btn_DT.png";

    public bool IsShutdownPopupVisible
    {
        get => _isShutdownPopupVisible;
        private set => SetField(ref _isShutdownPopupVisible, value);
    }

    // ui.md: 작업중이면 Stop, Main 화면+대기중이면 Start, 다른 화면이면 Main(홈으로) 버튼이 활성화.
    // 사용자 요청 : 작업 중(IsWorking)이더라도 Main 화면이 아닌 다른 화면(Rcp/Hst/Dt)에 가 있으면
    // 항상 Home(Main) 버튼으로만 표시한다 - 다른 화면에서 실수로 Stop이 눌리는 걸 막기 위해
    // CurrentView를 IsWorking보다 먼저 확인한다.
    public MainButtonMode MainButtonMode =>
        CurrentView != ActiveView.Main ? MainButtonMode.Main :
        IsWorking ? MainButtonMode.Stop :
        MainButtonMode.Start;

    public ICommand NavigateCommand { get; }
    public ICommand MainToggleCommand { get; }
    public ICommand PowCommand { get; }
    public ICommand ProgramExitCommand { get; }
    public ICommand PcShutdownCommand { get; }
    public ICommand ShutdownCancelCommand { get; }

    private void Navigate(string target)
    {
        if (!ConfirmLeaveRcpIfDirty()) return;
        CurrentView = target switch
        {
            "Rcp" => ActiveView.Rcp,
            "Hst" => ActiveView.Hst,
            "Dt" => ActiveView.Dt,
            _ => ActiveView.Main,
        };
    }

    // 사용자 요청 : Rcp 화면에서 값을 바꾸고 저장하지 않은 채(FileSaveCommand 미실행) 다른 화면으로
    // 나가려 하면 저장할지 물어본다. RcpViewModel은 RcpView 안에서 생성되어 여기서 직접 참조할 수
    // 없으므로 AppState에 등록해둔 콜백(RecipeHasUnsavedChanges/RequestRecipeSave)으로 확인한다.
    private bool ConfirmLeaveRcpIfDirty()
    {
        if (CurrentView != ActiveView.Rcp) return true;
        if (AppState.Instance.RecipeHasUnsavedChanges?.Invoke() != true) return true;

        var answer = Views.CustomMessageBox.Show(
            "You have unsaved changes. Save before leaving?",
            "Unsaved Changes", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning);
        if (answer == MessageBoxResult.Cancel) return false;
        if (answer == MessageBoxResult.Yes) AppState.Instance.RequestRecipeSave?.Invoke();
        return true;
    }

    private void OnMainToggle()
    {
        switch (MainButtonMode)
        {
            case MainButtonMode.Start:
                _ = OnStartAsync();
                break;
            case MainButtonMode.Stop:
                OnStop();
                break;
            case MainButtonMode.Main:
                if (!ConfirmLeaveRcpIfDirty()) return;
                CurrentView = ActiveView.Main;
                break;
        }
    }

    // sw.md "Work Start" : recipe 미로딩 확인 -> 하드웨어 연결 확인(미연결 시 시뮬레이션 확인) -> WorkEngine 실행
    private async Task OnStartAsync()
    {
        var recipe = AppState.Instance.CurrentRecipe;
        if (recipe == null || recipe.Blocks.Count == 0)
        {
            Views.CustomMessageBox.Show("Recipe를 만들거나 불러오세요", "btn_start", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (AppState.Instance.IsDtSaving)
        {
            Views.CustomMessageBox.Show("DT 화면에서 저장이 진행 중입니다. 완료 후 다시 시도하세요.", "btn_start", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (AppState.Instance.IsPidTuningInProgress)
        {
            Views.CustomMessageBox.Show("PID 구간 튜닝이 진행 중입니다. 완료 후 다시 시도하세요.", "btn_start", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        bool simulate = false;
        if (!HardwareService.IsConnected)
        {
            var answer = Views.CustomMessageBox.Show(
                "The hardware is not connected. Would you like to continue in simulation mode?",
                "", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes) return;
            simulate = true;
        }

        _workCts = new CancellationTokenSource();
        IsWorking = true;
        CurrentView = ActiveView.Main; // 작업 중에는 mainWin(cht_Main)을 보여줌
        // 사용자 요청 : 장비 LED는 평상시 yellow, 메인 실측정 중 green, 시뮬레이션 중 blue, 종료 후 다시 yellow.
        AppState.Instance.LedStatus = simulate ? DtLedStatus.Blue : DtLedStatus.Green;
        // 사용자 요청 : Hst 화면 History/Log에 표시할 사용자 이벤트 - 시작 버튼을 눌러 측정을 시작한 시점.
        MeasurementRepository.InsertEvent($"User started measurement: {recipe.Name}{(simulate ? " (simulated)" : "")}");
        try
        {
            if (simulate)
                await new WorkEngine().RunSimulatedAsync(recipe, _workCts.Token);
            else
                await new WorkEngine().RunRealAsync(recipe, _workCts.Token);
        }
        catch (OperationCanceledException)
        {
            if (!AppState.Instance.Emg)
                AppState.Instance.StatusText = "Work stopped.";
        }
        catch (Exception ex)
        {
            Views.CustomMessageBox.Show($"작업 중 오류가 발생했습니다: {ex.Message}", "Work Start", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            IsWorking = false;
            AppState.Instance.LedStatus = AppState.Instance.Emg ? DtLedStatus.Red : DtLedStatus.Yellow;
            _workCts?.Dispose();
            _workCts = null;
        }
    }

    private void OnStop()
    {
        // sw.md "Work Stop" / "일시정지·비상정지 공통 안전동작" : 취소를 요청하면 WorkEngine.RunRealAsync/
        // RunSimulatedAsync의 catch(OperationCanceledException)가 temp_Stop()/mot_Stop() 및 밸브 안전상태
        // 전환(ApplySafetyStop)까지 수행한다.
        MeasurementRepository.InsertEvent("User stopped measurement");
        _workCts?.Cancel();
    }

    // 버그 수정 : 여기서 PrepareForShutdown()을 직접(동기) 호출하면 UI 스레드가 그대로 멈춰서(가스
    // 배출 대기까지 포함하면 최대 수십 초) 화면 변화나 메시지 없이 오래 멈춰있는 것처럼 보였다
    // (App.xaml.cs의 main.Closing에 이미 LoadingWindow+백그라운드 정리 로직이 있는데 이 경로만 빠져
    // 있었음). PrepareForShutdown 직접 호출을 없애고 Application.Current.Shutdown()을 호출했었는데,
    // 실제로는 종료 화면도 안 뜨고 가스 배출도 없이 바로 꺼졌다 - Application.Shutdown()은 애플리케이션
    // 자체를 강제 종료하는 동작이라, main.Closing 핸들러의 e.Cancel=true(취소 후 백그라운드 정리)가
    // 첫 await 이후까지 온전히 지켜지지 않는다. 대신 main.Close()를 호출하면 창을 닫는 정상 경로(이미
    // 검증된 X 버튼/Alt+F4와 동일 경로)를 타서 main.Closing이 끝까지 기다려진다.
    private void OnExitConfirm(bool shutdownPc)
    {
        ((App)System.Windows.Application.Current).ShutdownComputerOnExit = shutdownPc;
        System.Windows.Application.Current.MainWindow?.Close();
    }
}
