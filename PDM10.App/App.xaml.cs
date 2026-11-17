using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Threading;
using PDM10.App.Common;
using PDM10.App.Data;
using PDM10.App.Hardware;
using PDM10.App.IO;
using PDM10.App.Services;

namespace PDM10.App;

public partial class App : Application
{
    public bool ShutdownComputerOnExit { get; set; }

    protected override async void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        base.OnStartup(e);

        // 사용자 요청 : 이중 실행 방지. 같은 ARIO/RS-485 포트를 두 인스턴스가 동시에 잡으면
        // 통신 충돌(타임아웃)이 나므로, 이미 떠있는 인스턴스가 있으면 종료할지 물어보고
        // 확인하면 그 인스턴스를 닫은 뒤(포트를 반납할 시간을 주고) 새 인스턴스를 시작한다.
        if (!EnsureSingleInstance())
        {
            Shutdown();
            return;
        }

        // 화면 전체 버튼 클릭 지점 리플 효과 (마우스오버 배경 제거는 App.xaml의 Button/ToggleButton 기본 스타일에서 처리)
        RippleEffect.Register();

        // 사용자 요청 : USB(C/D 제외 드라이브)를 꽂으면 자동으로 Hst 화면의 "USB로 복사" 창을 띄운다.
        UsbWatcher.Start();

        // sw.md "Loading" : img/Loading.png + 프로그레스바/메시지로 ARIO/RS-485 연결 진행 상태를 보여준다.
        var loading = new LoadingWindow();
        loading.Show();
        IProgress<(double Percent, string Message)> progress =
            new Progress<(double Percent, string Message)>(p => loading.Report(p.Percent, p.Message));

        progress.Report((5, "Loading configuration files..."));

        // sw.md "Loading" : 실행 폴더 구조 확보, DB 초기화, info.pcs/process.pcs/ready.pcs 없으면 초기 생성
        FilePaths.EnsureFolders();
        PdmDatabase.EnsureCreated();
        var info = InfoFile.Load(FilePaths.InfoPcsPath); // 없으면 내부에서 기본값으로 생성
        EnsureTemplateCopied("process.pcs", FilePaths.ProcessPcsPath);
        EnsureTemplateCopied("ready.pcs", FilePaths.ReadyPcsPath);

        // 사용자 요청 : hwconfig.txt는 하드웨어 연결 정보(ARIO IP/Port, RS-485 COM 포트)만 담당한다.
        var hwConfig = HwConfigFile.Load(FilePaths.HwConfigPath); // 없으면 내부에서 기본값으로 생성
        HwConfig.ArioIpAddress = hwConfig.ArioIpAddress;
        HwConfig.ArioPort = hwConfig.ArioPort;
        HwConfig.Rs485ComPort = hwConfig.Rs485ComPort;

        // 사용자 요청 : 구간별 PID 자동전환 - 이후 온도 설정을 적용할 때 사용할
        // PidZoneSchedule을 HardwareCommunicationService 연결 전에 채운다.
        var pidZones = PidZonesFile.Load(FilePaths.PidZonesPath); // 없으면 내부에서 기본값으로 생성
        PidZoneSchedule.BoundaryB1 = pidZones.BoundaryB1;
        PidZoneSchedule.BoundaryB2 = pidZones.BoundaryB2;
        PidZoneSchedule.BoundaryB3 = pidZones.BoundaryB3;
        CopyPidZone(pidZones.Zone1, PidZoneSchedule.Zones[0]);
        CopyPidZone(pidZones.Zone2, PidZoneSchedule.Zones[1]);
        CopyPidZone(pidZones.Zone3, PidZoneSchedule.Zones[2]);
        CopyPidZone(pidZones.Zone4, PidZoneSchedule.Zones[3]);

        // 사용자 요청 : userC_DT의 펌프/온도/Tank·Cell Pressure 설정값(SV)도 마지막 종료 시점 값으로
        // 복원한다 - info.pcs에 저장된다(hwconfig.txt는 연결 정보 전용으로 분리).
        AppState.Instance.SetTemp = info.SetTemp;
        AppState.Instance.SetPump = info.SetPump;
        AppState.Instance.PumpIsWet = info.PumpIsWet;
        AppState.Instance.SetTankPressure = info.SetTankPressure;
        AppState.Instance.SetCellPressure = info.SetCellPressure;
        AppState.Instance.MainFlowRate = info.MainFlowRate; // 사용자 요청 : DT Pump SV와 독립적인 값이라 따로 복원한다.
        AppState.Instance.LoadPressureToleranceSetting(info.PressureToleranceBar);

        // pn_Rcp: "초기 로딩된 후나 다른창에 있다가 mainWin으로 오면 다시 데이터를 가져와 표시" - 마지막 recipe 복원
        if (!string.IsNullOrWhiteSpace(info.LastRecipeName))
        {
            var lastPath = FilePaths.RecipePath(info.LastRecipeName);
            if (File.Exists(lastPath))
            {
                try { AppState.Instance.CurrentRecipe = RecipeFile.Load(lastPath); }
                catch { /* 손상된 파일이면 무시하고 빈 상태로 시작 */ }
            }
        }
        // 직전 recipe가 없거나 로드 실패했다면 디폴트 recipe로 시작(사용자 지정: 30/9/Dry, 60/9/Dry, 30/9/Wet, 60/9/Wet)
        AppState.Instance.CurrentRecipe ??= CreateDefaultRecipe();

        // hw.md 통신 계층 연결 시도 : ARIO(Modbus TCP) -> RS-485(DM420PR, TM2-22CB) 순서로 시도하고
        // 진행 상태를 LoadingWindow에 보고한다. HardwareCommunicationService.Instance를 여기(UI 스레드)에서
        // 처음 생성해야 내부 DispatcherTimer가 올바른 스레드에 바인딩된다. 실패해도(hw.md 재시도 정책만큼
        // 시도 후) 앱은 계속 진행한다 - 실 하드웨어 없이도 시뮬레이션으로 쓸 수 있어야 한다.
        var result = await HardwareCommunicationService.Instance.TryConnectAsync(progress);

        // 프로그램 시작 시에는 컨트롤러에 저장된 SV를 변경하지 않고, 이전 세션의 RUN 상태만 정지한다.
        // 펌프도 정지 상태로 맞춰 앱 시작 동작이 온도 목표를 새로 지정하지 않게 한다.
        // 사용자 요청 : 로딩 시 읽어서 보여주던 진단값(Heating_OFF Offset/Hysteresis/Operating Type/
        // 통신쓰기 여부/CH1 전체 파라미터)은 DT 화면의 "CH1 파라미터" 화면(IO 모니터와 동일한 방식)에서
        // 필요할 때만 읽도록 옮기고 여기서는 제거했다 - TempStop/PumpStop만 로딩 시 수행한다.
        // 버그 수정 : 이 구간이 RS-485(온도컨트롤러/모터드라이버)와 실제로 통신하는데도(TempStop/PumpStop)
        // 진행 메시지가 없어 "TM-22CB 연결 확인"(90%) 뒤 화면이 바뀌지 않다가 곧바로 최종
        // 요약(100%)으로 건너뛰는 것처럼 보였다.
        progress.Report((95, "Initializing temperature/pump to safe state..."));
        // 사용자 보고(전체 브랜치 리뷰 반영) : 반영 확인을 기다리지 않는 것과, 통신 자체를 UI 스레드에서
        // 하는 것은 다른 문제다 - TempStop/PumpStop도 최대 1초짜리 블로킹 RS-485 쓰기라(장치가
        // 응답 없으면 그만큼 로딩화면이 멈춘다), 루프 없이 딱 한 번씩만 보내더라도 백그라운드 스레드에서
        // 수행한다.
        var hw = HardwareCommunicationService.Instance;
        await Task.Run(() =>
        {
            hw.TempStop();
            hw.PumpStop();
        });
        AppState.Instance.IsTempRunning = false; // DT 화면 토글도 실제 상태와 맞춘다(사용자 보고 : 토글이 ON으로 남아있어 혼동).

        // 사용자 요청 : 연결 결과를 별도 팝업이 아니라 로딩창 메시지 안에 띄우고 최소 1초간 보여준다.
        // LoadingWindow.Report가 메시지별 최소 1초 표시를 자체적으로 보장하므로, 그 큐가 비워질(=이 메시지가
        // 실제로 1초 이상 보였을) 때까지 기다린다.
        progress.Report((100, BuildConnectionSummary(result)));
        await loading.WaitUntilIdleAsync();

        // 사용자 요청 : 연결 실패한 통신이 있으면 팝업으로도 알린다(로딩창 텍스트만으로는 놓치기 쉬움).
        // 영어로 표시한다.
        if (!result.ArioOk || !result.Dm420Ok || !result.Tm22cbOk)
        {
            var failed = new List<string>();
            if (!result.ArioOk) failed.Add("Network module (Modbus TCP)");
            if (!result.Dm420Ok) failed.Add("Pump Driver");
            if (!result.Tm22cbOk) failed.Add("Temperature Controller");
            Views.CustomMessageBox.Show(
                $"Failed to connect to the following:\n{string.Join("\n", failed)}",
                "Connection Failed", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        var main = new MainWindow();
        MainWindow = main;
        // 창이 어떤 경로로 닫히든(전원 버튼, 이중 실행 감지로 강제 종료, Alt+F4 등) 하드웨어는
        // 항상 안전 상태(온도/펌프 정지, DO 전체 Off)로 두고 종료되도록 한다.
        // 사용자 보고 : 종료(shutdown) 시 정지되는(멎는) 문제 - PrepareForShutdown이 RS-485/ARIO에
        // 동기/블로킹으로 여러 번 통신하는데(SetTemp 3회+TempStop+PumpStop+DO, 총 5~6회 왕복) 이걸
        // Closing 이벤트(UI 스레드)에서 그대로 기다리고 있었다. 실제 종료를 한 번 취소(e.Cancel=true)하고
        // 백그라운드에서 정리를 마친 뒤 다시 Close()를 호출해, UI를 막지 않으면서도 정리가 끝나기 전에
        // 앱이 먼저 죽어버리는 일이 없도록 한다.
        bool shutdownCleanupDone = false;
        main.Closing += async (_, e) =>
        {
            if (shutdownCleanupDone) return;
            e.Cancel = true;
            // 사용자 보고 : 종료 버튼을 누르면 오래 걸림 - PrepareForShutdown이 RS-485/ARIO에 순차로 여러
            // 번(SetTemp 3회+TempStop+PumpStop+DO, 총 5~6회) 통신하는데, 그중 하나라도 응답이 늦거나
            // 실패해서 타임아웃되면(최근 겪은 통신 지연 문제들과 같은 계열) 종료 전체가 그만큼 밀렸다.
            // 상한 시간을 둬서, 정리가 늦어져도 그 이상은 기다리지 않고 종료를 진행한다 - 정리 작업
            // 자체는 백그라운드에서 계속 진행되니(Task.Run) 이미 보낸 명령까지 씹히는 건 아니고, 앱이
            // 무한정 멈춰 보이는 것만 막는다. 사용자 요청으로 종료 시 Tank/Cell 잔압 배출 대기(최대 15초,
            // PrepareForShutdown 내부 - 사용자 실측상 10초면 충분해 2분에서 줄임)가 추가되어, 상한
            // 시간도 5초 -> 30초(15초+나머지 단계 여유)로 늘렸다.
            // 사용자 요청 : 종료 시에도 로딩 화면처럼 진행 단계를 프로그레스바로 보여준다.
            var shutdownWindow = new LoadingWindow();
            shutdownWindow.Report(0, "Shutting down...");
            shutdownWindow.Show();
            var shutdownProgress = new Progress<(double Percent, string Message)>(p => shutdownWindow.Report(p.Percent, p.Message));

            var cleanupTask = Task.Run(() => HardwareCommunicationService.Instance.PrepareForShutdown(shutdownProgress));
            await Task.WhenAny(cleanupTask, Task.Delay(TimeSpan.FromSeconds(30)));
            // 사용자 요청 : Rcp 화면에서 저장하지 않은 변경사항이 있으면 종료 전에 자동으로 저장한다
            // (지금까지는 저장 버튼을 직접 누르지 않으면 재시작 시 그 편집 내용이 사라졌다 - RcpViewModel이
            // 등록해둔 콜백을 재사용, 확인창 없이 바로 저장). RcpViewModel.OnFileSave가 info.pcs의
            // LastRecipeName도 같이 갱신하므로 다음 시작 때 이 recipe가 정상적으로 다시 불려온다.
            if (AppState.Instance.RecipeHasUnsavedChanges?.Invoke() == true)
                AppState.Instance.RequestRecipeSave?.Invoke();
            AppState.SaveSettingsOnShutdown();
            shutdownCleanupDone = true;
            // 사용자 요청 : 마지막 메시지("종료 준비 완료" 등)도 최소 1초는 보여준 뒤 닫는다.
            await shutdownWindow.WaitUntilIdleAsync();
            shutdownWindow.Close();
            if (ShutdownComputerOnExit)
            {
                try
                {
                    using var shutdownProcess = Process.Start(new ProcessStartInfo
                    {
                        FileName = "shutdown.exe",
                        Arguments = "/s /t 0",
                        UseShellExecute = false,
                        CreateNoWindow = true,
                    }) ?? throw new InvalidOperationException("Could not start the Windows shutdown process.");
                    await shutdownProcess.WaitForExitAsync();
                    if (shutdownProcess.ExitCode != 0)
                        throw new InvalidOperationException($"Windows shutdown failed with exit code {shutdownProcess.ExitCode}.");
                }
                catch (Exception ex)
                {
                    Views.CustomMessageBox.Show(
                        $"PC shutdown failed: {ex.Message}",
                        "Shutdown Failed", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
            main.Close();
        };
        main.Show();
        loading.Close();
    }

    // 창 제목("PERMEUS PDM10")으로 다른 인스턴스를 찾는다 - 디버거로 dotnet 호스트를 통해 띄우든
    // 빌드된 exe를 직접 띄우든 프로세스 이름과 무관하게 항상 정확히 매칭된다.
    private static bool EnsureSingleInstance()
    {
        var current = Process.GetCurrentProcess();
        var others = Process.GetProcesses()
            .Where(p => p.Id != current.Id)
            .Where(p =>
            {
                try { return p.MainWindowTitle == "PERMEUS PDM10"; }
                catch { return false; }
            })
            .ToList();
        if (others.Count == 0) return true;

        var answer = Views.CustomMessageBox.Show(
            "PERMEUS PDM10이 이미 실행 중입니다.\n기존 프로그램을 종료하고 새로 시작하시겠습니까?",
            "PERMEUS PDM10",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes) return false;

        foreach (var p in others)
        {
            try
            {
                if (p.HasExited) continue;
                p.CloseMainWindow();
                if (!p.WaitForExit(3000)) p.Kill();
            }
            catch { /* 이미 종료됐거나 접근 불가 - 무시하고 계속 진행 */ }
        }
        // ARIO 소켓/RS-485 COM 포트를 OS가 완전히 반납할 시간을 짧게 준다.
        System.Threading.Thread.Sleep(500);
        return true;
    }

    private static string BuildConnectionSummary(ConnectionResult result)
    {
        string Line(string label, bool ok) => $"{label} : {(ok ? "Connected" : "Connection failed")}";

        var lines = new List<string>
        {
            Line("Network module (Modbus TCP)", result.ArioOk),
            Line("Pump Driver", result.Dm420Ok),
            Line("Temperature Controller", result.Tm22cbOk),
        };
        if (result.Rs485Port != null) lines.Add($"RS-485 Port : {result.Rs485Port}");
        return string.Join("\n", lines);
    }

    private static RecipeData CreateDefaultRecipe() => new()
    {
        Name = "Default",
        ThicknessUm = 2,
        DiameterMm = 50,
        IntervalSec = 20,
        Blocks = new List<RecipeBlockData>
        {
            new() { Index = 1, Temperature = 30, Pressure = 9, IsWet = false },
            new() { Index = 2, Temperature = 60, Pressure = 9, IsWet = false },
            new() { Index = 3, Temperature = 30, Pressure = 9, IsWet = true },
            new() { Index = 4, Temperature = 60, Pressure = 9, IsWet = true },
        },
    };

    private static void EnsureTemplateCopied(string templateFileName, string destPath)
    {
        if (File.Exists(destPath)) return;
        var templatePath = Path.Combine(AppContext.BaseDirectory, "Templates", templateFileName);
        if (File.Exists(templatePath)) File.Copy(templatePath, destPath);
    }

    private static void CopyPidZone(PidZoneEntryData src, PidZoneEntry dst)
    {
        dst.IsTuned = src.IsTuned;
        dst.ProportionalBandRaw = src.ProportionalBandRaw;
        dst.IntegralTimeSec = src.IntegralTimeSec;
        dst.DerivationTimeSec = src.DerivationTimeSec;
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        var path = Path.Combine(Path.GetTempPath(), "pdm10_crash.log");
        File.WriteAllText(path, e.Exception.ToString());
        e.Handled = true;
        Current.Shutdown();
    }
}
