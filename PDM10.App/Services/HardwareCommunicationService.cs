using System.Diagnostics;
using System.IO.Ports;
using System.Threading;
using System.Windows.Threading;
using PDM10.App.Data;
using PDM10.App.Hardware;
using PDM10.App.IO;

namespace PDM10.App.Services;

// 시작 연결 결과 요약 (LoadingWindow 종료 후 팝업 메시지박스에 표시)
public readonly record struct ConnectionResult(bool ArioOk, bool Dm420Ok, bool Tm22cbOk, string? Rs485Port);

// agents.md/sw.md 통신 계층: ARIO(Modbus TCP) + TM2-22CB/DM420PR(RS-485 RTU, 공유버스, 순차 명령).
// 500ms 주기로 AI/DI/PV를 읽어 AppState에 반영하고, DO/SV/펌프 명령은 이 서비스를 통해서만 내보낸다.
public class HardwareCommunicationService
{
    public static HardwareCommunicationService Instance { get; } = new();

    private readonly ArioTcpClient _ario = new();
    private readonly Rs485Bus _bus = new();
    private readonly Tm22cbClient _tm22cb;
    private readonly Dm420prClient _dm420pr;
    private readonly DispatcherTimer _timer;

    private ushort _doState; // DO08N 8비트 전체 상태 (레지스터 1개를 통째로 씀)
    private int _arioConsecutiveFailures;
    // 사용자 요청("온도가 망가져도 펌프는 되고, 펌프가 망가져도 온도는 되게") : TM2-22CB와 DM420PR은
    // 같은 RS-485 버스(같은 COM 포트)를 공유하지만 서로 별개 장치다 - 예전엔 "RS-485 연결됨/안됨"
    // 하나로만 판단해서, 한쪽 장치가 응답을 안 하면(예: TM2 케이블을 뺌) 3회 연속 실패 판정 후
    // 버스 전체를 닫아버려 멀쩡한 다른 장치(펌프)까지 명령이 안 나갔다 - 실패 카운터/연결 상태를
    // 장치별로 따로 추적한다. 물리적으로는 같은 포트를 공유하므로 포트 자체는 공용으로 열고 닫되,
    // "이 장치가 지금 응답하는가"와 그에 따른 재시도/차단은 완전히 독립적으로 판단한다.
    private int _tm22cbConsecutiveFailures;
    private int _dm420prConsecutiveFailures;
    // 사용자 보고(진단 표시줄이 몇 초 간격으로 깜빡임) : 가열 조작량(MV)은 AppState에 sticky하게 보관되는
    // 값이 없어 Poll()의 이번 틱 읽기 결과가 실패하면 바로 "-"로 표시됐다 - PresentTemp/DeviceSv 등
    // 다른 값들처럼 마지막 성공값을 들고 있다가, 실패한 틱에는 이 값을 그대로 보여준다.
    private int? _lastHeatingMv;
    private bool _arioConnected;
    private bool _tm22cbConnected;
    private bool _dm420prConnected;
    // 사용자 보고 : SV 반영 확인(재시도) 로직이 짧은 시간에 통신을 여러 번 시도하다 우연히 3회 연속
    // 실패로 집계되면 장치 연결 상태가 false로 바뀌는데, 그 이후로는 재연결 시도가 전혀 없으면 앱을
    // 껐다 켜기 전까지 그 장치가 영구히 죽어있었다 - 끊긴 동안 매 틱(500ms, 연결돼 있을 때 값을
    // 읽어오는 주기와 동일)마다 재연결을 시도한다.

    // 사용자 요청 : 구간별 PID 자동전환 - 마지막으로 장치에 적용한 구간 인덱스(같은 구간이면 재전송 안 함).
    private int _lastAppliedZoneIndex = -1;
    private CancellationTokenSource? _zoneAutoTuneCts;

    // --- RS-485 이벤트 기반 조정(Reconciliation) : SetTemp/TempRun/TempStop/SetPump/PumpStop가
    // 세팅하는 목표값과, Poll()이 500ms마다 채우는 실제값 캐시를 비교해 다르면 Poll() 안에서(백그라운드
    // 스레드) 재전송한다. 목표값/캐시값은 호출자 스레드와 Poll()의 백그라운드 스레드 양쪽에서 건드리므로
    // 락(_reconcileGate) 하나로 보호한다.
    private readonly object _reconcileGate = new();

    private int? _desiredSv;
    private int? _desiredRunStop;                              // TM2_22CB.VAL_RUN / VAL_STOP
    private (double MlPerMin, bool IsWet, bool Run)? _desiredPump;

    private int? _actualSv;
    private int? _actualRunStopRaw;
    private (int OperatingType, int StopMv, int ManualReset)? _actualSafeConfig;

    // 펌프는 읽기 레지스터가 없어 "마지막으로 예외 없이 전송 성공한 값"을 실제값으로 간주한다.
    private (double MlPerMin, bool IsWet, bool Run)? _lastSentPump;

    // 불일치 지속시간 추적(알람용) - 해소되면 null/false로 리셋.
    private DateTime? _svMismatchSince;
    private DateTime? _runStopMismatchSince;
    private DateTime? _safeConfigMismatchSince;
    private DateTime? _pumpMismatchSince;
    private bool _svAlarmRaised, _runStopAlarmRaised, _safeConfigAlarmRaised, _pumpAlarmRaised;

    private static readonly TimeSpan MismatchAlarmThreshold = TimeSpan.FromSeconds(30);

    // 순수 판단 로직 - 유닛테스트 대상. HardwareCommunicationServiceTestHooks를 통해 테스트 프로젝트에 노출한다.
    internal static bool SafeConfigOk((int OperatingType, int StopMv, int ManualReset)? c) =>
        c is { } v && v.OperatingType == TM2_22CB.VAL_OPERATING_TYPE_HEATING && v.StopMv == 0 && v.ManualReset == 0;

    internal static bool ShouldRaiseAlarm(DateTime? since, DateTime now, bool alarmRaised, TimeSpan threshold) =>
        since is { } s && !alarmRaised && now - s > threshold;

    // ARIO(Modbus TCP)와 RS-485(TM2-22CB/DM420PR)는 물리적으로 분리된 통신 경로라 서로 독립적으로
    // 끊기고 붙을 수 있다. 한쪽이 안 되어도 다른 쪽 실시간 값(예: lb_dtTemp)은 계속 갱신되어야 한다.
    public bool IsArioConnected
    {
        get => _arioConnected;
        private set
        {
            if (_arioConnected == value) return;
            _arioConnected = value;
            IsConnectedChanged?.Invoke(IsConnected);
        }
    }

    public bool IsTm22cbConnected
    {
        get => _tm22cbConnected;
        private set
        {
            if (_tm22cbConnected == value) return;
            _tm22cbConnected = value;
            IsConnectedChanged?.Invoke(IsConnected);
        }
    }

    public bool IsDm420prConnected
    {
        get => _dm420prConnected;
        private set
        {
            if (_dm420prConnected == value) return;
            _dm420prConnected = value;
            IsConnectedChanged?.Invoke(IsConnected);
        }
    }

    // 하위 호환 + "RS-485 버스에 뭐라도 살아있는가" 표시용 - 온도/펌프 둘 중 하나라도 연결되면 true.
    public bool IsRs485Connected => IsTm22cbConnected || IsDm420prConnected;

    // WorkEngine/Work Start처럼 "실 하드웨어로 전체 레시피를 자동 진행할 수 있는가"를 판단할 때는
    // 압력(ARIO)과 온도(TM2-22CB)/펌프(DM420PR)가 모두 필요하므로 셋 다 연결된 경우만 true.
    public bool IsConnected => IsArioConnected && IsTm22cbConnected && IsDm420prConnected;

    public event Action<bool>? IsConnectedChanged;

    private HardwareCommunicationService()
    {
        _tm22cb = new Tm22cbClient(_bus);
        _dm420pr = new Dm420prClient(_bus);
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _timer.Tick += (_, _) => Poll();
    }

    // sw.md Loading : ARIO(Modbus TCP) -> RS-485(DM420PR, TM2-22CB) 순서로 연결을 시도하며,
    // 진행 상태를 progress로 보고한다(LoadingWindow가 프로그레스바/메시지로 표시).
    // hw.md 통신 재시도 정책(3회)을 시작 연결에도 그대로 적용하고, 모두 실패해도 앱은 계속 진행한다
    // (실 하드웨어 없이도 시뮬레이션으로 쓸 수 있어야 하므로 Loading 단계에서 막지 않는다).
    // 소켓/시리얼 I/O는 백그라운드 스레드에서 수행하고(UI가 멎지 않도록), 결과 반영(_timer.Start() 등
    // UI 스레드 전용 객체 조작)은 호출자의 동기화 컨텍스트로 복귀한 뒤(=await 이후) 수행한다.
    public async Task<ConnectionResult> TryConnectAsync(IProgress<(double Percent, string Message)>? progress = null)
    {
        bool arioOk = await ConnectArioAsync(progress);
        var (_, dm420Ok, tmOk, port) = await ConnectRs485Async(progress);

        _arioConsecutiveFailures = 0;
        _tm22cbConsecutiveFailures = 0;
        _dm420prConsecutiveFailures = 0;
        IsArioConnected = arioOk;
        IsTm22cbConnected = tmOk;
        IsDm420prConnected = dm420Ok;
        // 사용자 요청 : 시작 시 LED Yellow가 안 켜지는 문제 - AppState 생성자 시점에는 아직 연결이
        // 안 되어 있어 SetDigitalOutput이 무시했던 기본 상태(LedStatus=Yellow 등)를 연결 성공 직후 다시 적용한다.
        if (arioOk) AppState.Instance.SyncDigitalOutputsToHardware();
        if (arioOk || dm420Ok || tmOk) _timer.Start();

        return new ConnectionResult(arioOk, dm420Ok, tmOk, port);
    }

    private async Task<bool> ConnectArioAsync(IProgress<(double Percent, string Message)>? progress)
    {
        for (int attempt = 1; attempt <= CommPolicy.RetryCount; attempt++)
        {
            progress?.Report((25, $"Connecting to network module (Modbus TCP)... ({attempt}/{CommPolicy.RetryCount})"));
            bool ok = await Task.Run(() =>
            {
                try { _ario.Connect(HwConfig.ArioIpAddress, HwConfig.ArioPort, timeoutMs: 3000); return true; }
                catch { _ario.Disconnect(); return false; }
            });
            if (ok)
            {
                progress?.Report((45, "Network module connected"));
                return true;
            }
        }
        progress?.Report((45, "Network module connection failed - proceeding to next step"));
        return false;
    }

    // hwconfig.txt에 저장된 마지막 포트를 시도하고(없으면 시스템에서 감지되는 첫 포트), 성공하면 다음
    // 시작을 위해 hwconfig.txt에 저장한다.
    // 사용자 요청 : 시작 시 RS-485 대기화면이 길다 - 여러 포트를 돌아가며 hw.md 재시도 정책(3회)만큼
    // 반복 시도하던 것을, 연결되면(성공 시) 바로 다음 단계로 넘어가는 건 이미 그렇던 대로 두고, 실패하면
    // 그 자리에서 더 기다리지 않고 한 번만 시도한 뒤 곧바로 포기한다 - 여기서 대기가 길어지면 다른
    // 시퀀스/명령을 놓칠 수 있다는 지적. 이후 재연결은 이 로딩 단계가 아니라 정상 동작 중
    // PollRs485()의 5초 주기 재연결 루틴("다음 루틴")에 맡긴다. 포트가 바뀌어 이 재연결도 실패하는
    // 경우는 DT 화면의 수동 COM 포트 선택(OpenComPortPickerCommand)으로 대응한다.
    private async Task<(bool Opened, bool Dm420Ok, bool Tm22cbOk, string? Port)> ConnectRs485Async(
        IProgress<(double Percent, string Message)>? progress)
    {
        string port = HwConfig.Rs485ComPort;
        if (string.IsNullOrWhiteSpace(port))
        {
            var detected = SerialPort.GetPortNames();
            port = detected.Length > 0 ? detected[0] : "";
        }
        if (string.IsNullOrWhiteSpace(port))
        {
            progress?.Report((90, "RS-485 connection failed - proceeding to next step"));
            return (false, false, false, null);
        }

        progress?.Report((55, $"Connecting to RS-485 ({port})..."));

        bool opened = await Task.Run(() =>
        {
            try { _bus.Open(port); return true; }
            catch { return false; }
        });

        bool dm420Ok = false, tmOk = false;
        if (opened)
        {
            dm420Ok = await Task.Run(() =>
            {
                try { _bus.ReadHoldingRegisters(DM420PR_Params.SlaveAddr, DM420PR_Params.REG_JOG_SPEED, 1); return true; }
                catch { return false; }
            });
            progress?.Report((75, dm420Ok ? "Pump Driver connected" : "Pump Driver not responding"));

            tmOk = await Task.Run(() =>
            {
                // lb_dtTemp가 Poll() 첫 tick(최대 500ms) 전에도 값을 보여주도록 확인 겸 첫 읽기값을 바로 반영한다.
                try
                {
                    // PV를 읽기 전에 CH1 Input Type의 실제 현재값을 캐시해 올바른 스케일로 해석한다.
                    _tm22cb.RefreshScale();
                    AppState.Instance.PresentTemp = _tm22cb.ReadPresentTemp();
                    return true;
                }
                catch (Exception ex)
                {
                    AppState.Instance.StatusText = $"Temperature Controller PV read failed: {ex.Message}";
                    return false;
                }
            });
            progress?.Report((90, tmOk ? "Temperature Controller connected" : "Temperature Controller not responding"));
        }

        if (dm420Ok || tmOk)
        {
            if (HwConfig.Rs485ComPort != port)
            {
                HwConfig.Rs485ComPort = port;
                HwConfigFile.Save(new HwConfigData
                {
                    ArioIpAddress = HwConfig.ArioIpAddress,
                    ArioPort = HwConfig.ArioPort,
                    Rs485ComPort = port,
                }, FilePaths.HwConfigPath);
            }
            return (true, dm420Ok, tmOk, port);
        }

        if (opened) _bus.Close();
        progress?.Report((90, "RS-485 connection failed - proceeding to next step"));
        return (false, false, false, null);
    }

    public void Disconnect()
    {
        _timer.Stop();
        _ario.Disconnect();
        _bus.Close();
        IsArioConnected = false;
        IsTm22cbConnected = false;
        IsDm420prConnected = false;
    }

    // 사용자 보고 : 실행 파일 반응 속도가 느려짐(로딩도 오래 걸리고 클릭해도 몇 초 후에 반응).
    // 원인 : 이 폴링이 DispatcherTimer(UI 스레드)에서 동기적으로 실제 Modbus TCP(ARIO)/RS-485(TM2-22CB)
    // 통신(블로킹 I/O, 최대 1초 타임아웃)을 수행하고 있어서, 통신이 끝날 때까지 그 500ms 동안 UI 전체가
    // 멈췄다. 최근 온도 상시 감시(과열 시 매 tick TempStop 재전송)와 CH1 출력 상태 읽기가 추가되면서
    // 한 tick에 통신 왕복이 여러 번 겹쳐 문제가 더 심해졌다. 실제 통신(Task.Run)은 백그라운드 스레드에서
    // 하고, AppState 갱신(UI 바인딩 알림 필요)만 await 이후(원래 UI 스레드로 복귀) 처리하도록 분리한다.
    // 사용자 보고 : ARIO(아날로그)와 RS-485를 같은 tick(같은 Task.Run) 안에서 순차로 읽다 보니, RS-485가
    // 노이즈로 재시도(레지스터당 최대 3회)에 걸려 늦어지면 이미 다 읽어놓은 아날로그 값의 화면 반영까지
    // 덩달아 늦어지고, 그동안 _pollInFlight 가드 때문에 다음 500ms tick들도 통째로 건너뛰어져 "아날로그
    // 읽는 게 느리다"로 보였다 - ARIO와 RS-485를 완전히 독립된 폴링(각자 자기 in-flight 가드)으로
    // 분리해, 한쪽이 느려져도 다른 쪽은 자기 주기대로 계속 갱신되게 한다.
    private bool _arioPollInFlight;
    private bool _rs485PollInFlight;

    private void Poll()
    {
        PollArio();
        PollRs485();
    }

    private async void PollArio()
    {
        if (_arioPollInFlight) return; // 이전 tick의 통신이 아직 안 끝났으면 이번 tick은 건너뛴다(중첩 방지).
        if (!IsArioConnected) return;
        _arioPollInFlight = true;
        try
        {
            (ushort ch1, ushort ch2)? arioAnalog = null;
            ushort? arioDigital = null;
            Exception? arioEx = null;

            await Task.Run(() =>
            {
                try
                {
                    arioAnalog = _ario.ReadAnalogInputsRaw();
                    arioDigital = _ario.ReadDigitalInputsRaw();
                }
                catch (Exception ex) { arioEx = ex; }
            });

            // 여기부터 다시 UI 스레드 - AppState 갱신(및 그에 따른 바인딩 알림)은 여기서만 수행한다.
            if (arioEx == null && arioAnalog is { } a && arioDigital is { } di)
            {
                AppState.Instance.TankPressureRaw = a.ch1;
                AppState.Instance.CellPressureRaw = a.ch2;
                AppState.Instance.TankPressure = ArioTcpClient.RawToBar(a.ch1);
                AppState.Instance.CellPressure = ArioTcpClient.RawToBar(a.ch2);

                // hw.md/sw.md : m_bDI01~03 모두 "on=1, off=0" 동일 규칙(DI04N 사용 예 : bool p1On = (value & MASK_Px) != 0).
                // WaterOk만 "== 0"으로 반대로 되어 있어 DI03이 배선되지 않아 raw bit가 0(신호 없음)일 때
                // 오히려 WaterOk=true(OK)로 표시되던 버그를 수정한다(사용자 요청).
                AppState.Instance.Emg = (di & ARIO.DI04N.MASK_P1) != 0;
                AppState.Instance.Door = (di & ARIO.DI04N.MASK_P2) != 0;
                AppState.Instance.WaterOk = (di & ARIO.DI04N.MASK_P3) != 0;

                _arioConsecutiveFailures = 0;
            }
            else
            {
                OnArioPollFailure();
            }

            if (!IsArioConnected && !IsRs485Connected) _timer.Stop();
        }
        finally
        {
            _arioPollInFlight = false;
        }
    }

    private async void PollRs485()
    {
        if (_rs485PollInFlight) return; // 이전 tick의 통신이 아직 안 끝났으면 이번 tick은 건너뛴다(중첩 방지).
        _rs485PollInFlight = true;
        try
        {
            // 사용자 요청("온도가 망가져도 펌프는 되고, 펌프가 망가져도 온도는 되게") : TM2-22CB(온도)와
            // DM420PR(펌프)의 연결 판정/재시도를 완전히 독립적으로 한다. 물리적으로는 같은 RS-485 포트를
            // 공유하므로 포트 자체는 공용으로 열고 닫지만, "이 장치가 지금 응답하는가"는 장치별로 따로 본다.
            bool pollTm22cb = IsTm22cbConnected;
            bool pollDm420pr = IsDm420prConnected;

            // 사용자 요청 : 연결돼 있을 때 값을 읽어오는 주기(500ms)와 똑같이, 끊긴 동안의 재연결
            // 시도도 매 틱(500ms)마다 한다. 재연결 시도 자체는 아래에서 Task.Run(백그라운드 스레드)으로
            // 수행하고 _rs485PollInFlight로 중첩만 막으므로, 한 번의 시도가 500ms보다 오래 걸려도(포트
            // 타임아웃 등) UI 스레드나 ARIO 폴링 등 다른 작업을 기다리게 하지 않는다.
            bool tryReconnectTm22cb = !pollTm22cb;
            bool tryReconnectDm420pr = !pollDm420pr;

            bool tm22cbReconnected = false;
            bool dm420prReconnected = false;

            double? presentTemp = null;
            bool? ch1Running = null;
            int? ch1RunStopRaw = null;
            int? deviceSv = null;
            Exception? presentTempEx = null;
            Exception? ch1RunStopEx = null;
            Exception? deviceSvEx = null;
            (int OperatingType, int StopMv, int ManualReset)? safeConfigRaw = null;
            Exception? safeConfigEx = null;
            int? heatingMv = null;
            Exception? heatingMvEx = null;

            await Task.Run(() =>
            {
                // 장치 둘 다 끊긴 상태에서 포트 자체도 닫혀있으면(OnTm22cbPollFailure/OnDm420prPollFailure가
                // 둘 다 실패했을 때만 포트를 닫는다) 먼저 한 번만 연다 - 장치별 프로브는 그 다음에 각각 한다.
                if ((tryReconnectTm22cb || tryReconnectDm420pr) && !_bus.IsOpen)
                {
                    try { _bus.Open(HwConfig.Rs485ComPort); }
                    catch { /* 포트 자체를 못 열면 아래 프로브도 전부 실패로 끝남 - 다음 틱에 다시 시도 */ }
                }

                // 사용자 보고(실기 진단) : PID 구간 오토튜닝 중에도 Poll()이 이 읽기들을 계속 시도하면
                // RunZoneAutoTuneAsync 자신의 통신과 같은 RS-485 버스를 두고 경쟁해(둘 다 lock으로 직렬화는
                // 되지만 그만큼 서로 대기시간이 늘어나) 오토튜닝 쪽 요청이 1초 타임아웃을 넘겨버리는
                // TimeoutException이 실제로 재현됐다 - 오토튜닝 중에는 Poll()이 이 틱의 TM2 읽기 자체를
                // 건너뛴다(오토튜닝이 필요한 통신은 전부 자체적으로 한다).
                if (pollTm22cb && _zoneAutoTuneCts == null)
                {
                    // 사용자 보고 : "TM2 연결이 끊겼다는데 온도값은 계속 읽힌다" - CH1 RUN 상태를 온도 읽기와
                    // 같은 try 블록에 묶으면, 그게 실패할 때 이미
                    // 성공한 온도값까지 통째로 버려지고 실패로 집계되어 TM2가 끊긴 것으로 처리됐다 -
                    // 온도(CH1)와 RUN 상태는 독립적으로 시도/집계한다.
                    try { presentTemp = _tm22cb.ReadPresentTemp(); }
                    catch (Exception ex) { presentTempEx = ex; }
                    // CH1 RUN/STOP은 상태 표시용으로만 읽는다. 냉각 Fan은 CH1 RUN 상태와 연동하지 않는다.
                    try { ch1RunStopRaw = _tm22cb.ReadRunStop(); ch1Running = ch1RunStopRaw == TM2_22CB.VAL_RUN; }
                    catch (Exception ex) { ch1RunStopEx = ex; }
                    try { deviceSv = _tm22cb.ReadCurrentSv(); } // 사용자 요청 : IO 모니터 SV(설정)를 실제 장치값으로 표시
                    catch (Exception ex) { deviceSvEx = ex; }
                    try { safeConfigRaw = _tm22cb.ReadSafeOutputConfig(); }
                    catch (Exception ex) { safeConfigEx = ex; }

                    // 사용자 요청 : "진단 표시줄이 팝업 들어가자마자부터 보여야 한다" - 오토튜닝 중이 아닐 때도
                    // PID 구간 팝업이 열려 있으면 이 폴링 틱에서 가열 조작량(%)까지 같이 읽어 진단 표시줄을
                    // 채운다(팝업이 닫혀 있으면 불필요한 추가 통신이므로 건너뛴다).
                    if (AppState.Instance.PidZonesVisible)
                    {
                        try { heatingMv = _tm22cb.ReadHeatingMv(); }
                        catch (Exception ex) { heatingMvEx = ex; }
                    }
                }
                else if (tryReconnectTm22cb && _bus.IsOpen)
                {
                    // 사용자 보고 : 재연결 시도. 실제 응답이 오는지 프로브 읽기로 확인한다 - 포트는 열렸어도
                    // 장치가 응답 안 하면(케이블 분리, 전원 차단 등) 여전히 끊긴 것으로 봐야 한다.
                    try
                    {
                        // 사용자 요청(히스테리시스 0.5도) : 재연결 때도 Input Type 실제값을 다시 읽어
                        // 스케일을 갱신해야 한다(재연결 사이 DAQMaster로 값이 바뀌었을 수도 있음).
                        _tm22cb.RefreshScale();
                        _tm22cb.ReadPresentTemp();
                        tm22cbReconnected = true;
                    }
                    catch { /* 아직 응답 없음 - 다음 틱에 다시 시도 */ }
                }

                if (tryReconnectDm420pr && _bus.IsOpen)
                {
                    try
                    {
                        _bus.ReadHoldingRegisters(DM420PR_Params.SlaveAddr, DM420PR_Params.REG_JOG_SPEED, 1);
                        dm420prReconnected = true;
                    }
                    catch { /* 아직 응답 없음 - 다음 틱에 다시 시도 */ }
                }

                // 사용자 요청(RS-485 이벤트 기반 재설계) : 목표값(_desired*)과 방금 읽은 실제값을 비교해
                // 다르면 그 자리에서(백그라운드 스레드, Task.Run 델리게이트 안) 한 번 더 쓴다. UI 스레드로
                // 돌아온 뒤(아래 anySuccess 판단부)에서는 절대 통신하지 않는다.
                // 사용자 보고(전체 브랜치 리뷰 반영) : PID 구간 오토튜닝(RunZoneAutoTuneAsync)은 _desired*를
                // 거치지 않고 장치에 직접 SV/RUN/PID를 쓴다 - 오토튜닝이 진행 중일 때도 이 조정 로직이 계속
                // 돌면, 오토튜닝이 설정한 값(대표온도/RUN)을 매 틱마다 예전 목표값(예: 시작 시 30도/STOP)으로
                // 되돌려써서 오토튜닝이 엉뚱한 온도로 진행되거나 RUN 확인 루프가 영원히 STOP만 읽어 멈춘다 -
                // 오토튜닝 중에는 TM2 재조정을 건너뛴다(펌프 재조정은 TM2와 무관하므로 계속한다).
                if (pollTm22cb && _zoneAutoTuneCts == null)
                {
                    int? desiredSv; int? desiredRunStop;
                    lock (_reconcileGate) { desiredSv = _desiredSv; desiredRunStop = _desiredRunStop; }

                    if (desiredSv is { } dsv && deviceSvEx == null && deviceSv != dsv) TryWriteSv(dsv);
                    if (desiredRunStop is { } drs && ch1RunStopEx == null && ch1RunStopRaw != drs) TryWriteRunStop(drs);
                    if (safeConfigEx == null && !SafeConfigOk(safeConfigRaw)) TryWriteSafeConfig();
                }
                if (pollDm420pr)
                {
                    (double MlPerMin, bool IsWet, bool Run)? desiredPump;
                    (double MlPerMin, bool IsWet, bool Run)? lastSentPump;
                    lock (_reconcileGate) { desiredPump = _desiredPump; lastSentPump = _lastSentPump; }
                    if (desiredPump is { } dp && lastSentPump != dp) TryWritePump(dp);
                }
            });

            // 여기부터 다시 UI 스레드 - AppState 갱신(및 그에 따른 바인딩 알림)은 여기서만 수행한다.
            if (pollTm22cb && _zoneAutoTuneCts == null)
            {
                // 사용자 보고 : 두 읽기 중 하나만 실패해도 TM2 전체가 끊긴 걸로 처리되던 문제 수정 -
                // 각각 독립적으로 반영하고, 최소 하나라도 성공하면 연속 실패 카운트를 리셋한다(장치와
                // 실제로 통신이 되고 있다는 뜻이므로). 온도 표시(PresentTemp)가 실제 통신 상태를 보여주는
                // 핵심 값이므로, RUN 상태 읽기 하나만 계속 실패하는 걸로 TM2 전체를 끊긴 걸로 처리하지 않는다.
                bool anySuccess = false;
                if (presentTempEx == null && presentTemp is { } pv) { AppState.Instance.PresentTemp = pv; anySuccess = true; }
                if (ch1RunStopEx == null && ch1Running is { } on) { AppState.Instance.IsCh1Running = on; anySuccess = true; }
                if (deviceSvEx == null && deviceSv is { } sv) { AppState.Instance.DeviceSv = sv; anySuccess = true; }
                if (safeConfigEx == null && safeConfigRaw is { } sc) anySuccess = true;

                lock (_reconcileGate)
                {
                    if (ch1RunStopEx == null) _actualRunStopRaw = ch1RunStopRaw;
                    if (deviceSvEx == null) _actualSv = deviceSv;
                    if (safeConfigEx == null) _actualSafeConfig = safeConfigRaw;
                }

                if (anySuccess) _tm22cbConsecutiveFailures = 0;
                else OnTm22cbPollFailure();

                UpdateMismatchAlarms();

                // 사용자 요청 : PID 구간 팝업을 열면(오토튜닝 시작 전이라도) 곧바로 CH1/SV/RUN/가열출력이
                // 보여야 한다 - 오토튜닝 중에는 이 블록 자체가 건너뛰어지므로(위 if 조건), 그때는
                // RunZoneAutoTuneAsync의 UpdateTuneDiagnostics 호출이 대신 표시줄을 채운다.
                // 사용자 보고(몇 초 간격으로 값이 "-"로 깜빡임) : 이번 틱의 읽기 결과(presentTemp 등)를
                // 그대로 썼더니, RS-485 순간 오류(이 장비에서 정상적으로 가끔 발생 - 코드 전체가 재시도
                // 구조인 이유) 한 번만으로도 그 값이 "-"로 표시됐다 - 위에서 이미 갱신한 sticky한
                // AppState 값(PresentTemp/DeviceSv/IsCh1Running, 실패한 틱엔 마지막
                // 성공값을 그대로 유지)과 _lastHeatingMv를 그대로 써서 DT 화면 다른 값들과 동일하게
                // 순간 오류에 깜빡이지 않게 한다.
                if (heatingMvEx == null && heatingMv is { } mvv) _lastHeatingMv = mvv;
                if (AppState.Instance.PidZonesVisible)
                {
                    string ch1Str = AppState.Instance.PresentTemp.ToString("0.0");
                    string svStr = AppState.Instance.DeviceSv?.ToString() ?? "-";
                    string runStr = AppState.Instance.IsCh1Running ? "ON" : "OFF";
                    string mvStr = _lastHeatingMv?.ToString() ?? "-";
                    AppState.Instance.TuneDiagnosticsText =
                        $"CH1 {ch1Str}℃  |  SV {svStr}℃  |  RUN {runStr}  |  가열출력 {mvStr}%  |  오토튜닝 대기";
                }
            }
            else if (tryReconnectTm22cb && tm22cbReconnected)
            {
                // 사용자 보고 : 재연결 성공 - 다음 tick부터는 위 정상 폴링 경로로 값이 다시 갱신된다.
                _tm22cbConsecutiveFailures = 0;
                IsTm22cbConnected = true;
                AppState.Instance.StatusText = "TM2-22CB (temperature) communication recovered.";
            }

            if (tryReconnectDm420pr && dm420prReconnected)
            {
                _dm420prConsecutiveFailures = 0;
                IsDm420prConnected = true;
                AppState.Instance.StatusText = "DM420PR (pump) communication recovered.";
            }

            // 사용자 요청 : 온도/펌프가 둘 다 끊긴 경우에만 포트를 닫는다 - 하나라도 살아있으면 포트를
            // 계속 열어둬서(다음 틱마다 재사용) 살아있는 쪽 통신이 방해받지 않게 한다.
            if (!IsTm22cbConnected && !IsDm420prConnected && _bus.IsOpen)
            {
                try { _bus.Close(); } catch { /* 이미 닫혀있는 경우 - 무시 */ }
            }

            if (!IsArioConnected && !IsRs485Connected) _timer.Stop();
        }
        finally
        {
            _rs485PollInFlight = false;
        }
    }

    // 사용자 요청(RS-485 이벤트 기반 재설계) : UI 스레드에서(통신 없이, 가볍게) 각 필드의 불일치
    // 지속시간을 확인하고, 30초 넘게 지속됐으면 알람을 한 번만 기록한다. 해소되면 다음 tick에 자동으로
    // 리셋되어(mismatch=false) 다음에 또 오래 불일치하면 다시 알람이 뜰 수 있다.
    private void UpdateMismatchAlarms()
    {
        lock (_reconcileGate)
        {
            CheckMismatchAlarm(ref _svMismatchSince, ref _svAlarmRaised,
                _desiredSv is { } d1 && _actualSv != d1, "Temperature setpoint (SV)");
            CheckMismatchAlarm(ref _runStopMismatchSince, ref _runStopAlarmRaised,
                _desiredRunStop is { } d2 && _actualRunStopRaw != d2, "RUN/STOP");
            CheckMismatchAlarm(ref _safeConfigMismatchSince, ref _safeConfigAlarmRaised,
                !SafeConfigOk(_actualSafeConfig), "Safe config (Operating Type/Stop MV/Manual Reset)");
            CheckMismatchAlarm(ref _pumpMismatchSince, ref _pumpAlarmRaised,
                _desiredPump is { } d3 && _lastSentPump != d3, "Pump");
        }
    }

    private void CheckMismatchAlarm(ref DateTime? since, ref bool alarmRaised, bool mismatched, string label)
    {
        if (!mismatched) { since = null; alarmRaised = false; return; }
        since ??= DateTime.Now;
        if (ShouldRaiseAlarm(since, DateTime.Now, alarmRaised, MismatchAlarmThreshold))
        {
            MeasurementRepository.InsertAlarm(null, "CONFIG_MISMATCH",
                $"{label} has not been applied to the device for over {MismatchAlarmThreshold.TotalSeconds:0}s (still retrying).");
            AppState.Instance.StatusText = $"[ALARM] {label} apply delayed - still retrying";
            alarmRaised = true;
        }
    }

    // hw.md CommPolicy : 3회 재시도 실패(누적) 시 단절로 판단.
    private void OnArioPollFailure()
    {
        _arioConsecutiveFailures++;
        if (_arioConsecutiveFailures < CommPolicy.RetryCount) return;

        IsArioConnected = false;
        MeasurementRepository.InsertAlarm(null, "COMM_FAIL", "ARIO(Modbus TCP) 통신 3회 재시도 실패로 단절 처리됨");
        _ario.Disconnect();
    }

    // 사용자 요청("온도가 망가져도 펌프는 되고, 펌프가 망가져도 온도는 되게") : TM2/DM420PR 실패를
    // 각각 따로 집계한다 - 어느 한쪽이 3회 연속 실패해도 다른 쪽 명령/폴링은 계속된다. 포트 자체는
    // 여기서 닫지 않는다(PollRs485가 "둘 다 끊겼을 때만" 닫는다) - 살아있는 다른 장치가 계속 그 포트를
    // 써야 하기 때문이다.
    private void OnTm22cbPollFailure()
    {
        _tm22cbConsecutiveFailures++;
        if (_tm22cbConsecutiveFailures < CommPolicy.RetryCount) return;

        IsTm22cbConnected = false;
        MeasurementRepository.InsertAlarm(null, "COMM_FAIL", "TM2-22CB(온도컨트롤러) 통신 3회 재시도 실패로 단절 처리됨");
    }

    private void OnDm420prPollFailure()
    {
        _dm420prConsecutiveFailures++;
        if (_dm420prConsecutiveFailures < CommPolicy.RetryCount) return;

        IsDm420prConnected = false;
        MeasurementRepository.InsertAlarm(null, "COMM_FAIL", "DM420PR(펌프 드라이버) 통신 3회 재시도 실패로 단절 처리됨");
    }

    // --- 수동 제어 (userC_DT) : 각 장치가 실제로 물려 있는 버스 기준으로 게이트한다(ARIO/RS-485 상호 독립).
    // RS-485/ARIO 모두 물리 통신이라 언제든 타임아웃이 날 수 있으므로, Poll()과 동일하게 예외를 잡아
    // 실패 카운터로 넘긴다 - 그러지 않으면 키패드에서 SV 하나 입력했다가 타임아웃 나는 순간 앱이 죽는다.

    public void SetDigitalOutput(ushort mask, bool on)
    {
        if (!IsArioConnected) return;
        try
        {
            _doState = on ? (ushort)(_doState | mask) : (ushort)(_doState & ~mask);
            _ario.WriteDigitalOutputsRaw(_doState);
            _arioConsecutiveFailures = 0;
        }
        catch { OnArioPollFailure(); }
    }

    // 사용자 요청 : N2/H2/Cell 압력이 급격히 바뀌는 충전/배기/평형 구간에서는 500ms 폴링(Poll())보다
    // 빠르게(100ms 이하) 확인해야 안전 임계값을 놓치지 않는다 - Poll() 주기와 무관하게 즉시 AI(Tank/
    // Cell 압력)를 다시 읽어 AppState도 함께 갱신한다(WorkEngine의 빠른 감시 루프 전용).
    public void RefreshPressuresNow()
    {
        if (!IsArioConnected) return;
        try
        {
            var a = _ario.ReadAnalogInputsRaw();
            AppState.Instance.TankPressureRaw = a.ch1;
            AppState.Instance.CellPressureRaw = a.ch2;
            AppState.Instance.TankPressure = ArioTcpClient.RawToBar(a.ch1);
            AppState.Instance.CellPressure = ArioTcpClient.RawToBar(a.ch2);
            _arioConsecutiveFailures = 0;
        }
        catch { OnArioPollFailure(); }
    }

    // sw.md "Ending" : 장비 종료시 DO는 '0'으로(전체 Off), 온도 끄고, 펌프 끈다.
    // ApplySafetyStop(WorkEngine, 일시정지/비상정지용)과 달리 Vent도 닫는다 - 작업 중단이 아니라 완전 종료이므로.
    // 사용자 요청 : 종료 시 로딩 화면처럼 진행 단계를 보여준다 - TryConnectAsync와 같은 방식으로 progress를 보고한다.
    public void PrepareForShutdown(IProgress<(double Percent, string Message)>? progress = null)
    {
        // 사용자 요청(전체 브랜치 리뷰 반영) : 진행 중인 구간 오토튜닝이 있으면 종료 전에 반드시
        // 멈춘다 - 그대로 두면 장치가 튜닝 루틴을 돌리는 도중에 SetTemp(30)/TempStop()이 끼어들고,
        // 앱이 사라진 뒤에도 AUTO_TUNING_EXECUTE가 켜진 채로 컨트롤러에 남을 수 있다.
        CancelZoneAutoTune();
        if (IsTm22cbConnected)
        {
            try { _tm22cb.StopAutoTuning(); } catch { /* 종료 경로 - 실패해도 이후 단계는 계속 진행 */ }
        }

        // 사용자 요청 : 온도컨트롤러가 전원 재인가 시 직전 RUN/SV 상태를 그대로 이어서 시작하는 것으로
        // 보인다(TempStop만으로는 다음 전원 투입 때 컨트롤러가 마지막 SV까지 다시 가열할 수 있음).
        // 종료 시 SV를 최소값(30)으로 내려 다음 전원 인가 때의 위험을 줄인다.
        progress?.Report((10, "Stopping temperature control..."));
        SetTemp(30);
        AppState.Instance.SetTemp = 30; // DT 화면 표시값/hwconfig.txt 저장값도 함께 맞춘다(SaveSettingsOnShutdown이 뒤이어 실행됨).
        TempStop();
        AppState.Instance.IsTempRunning = false; // DT 화면 토글도 실제 상태와 맞춘다(사용자 보고 : 토글이 ON으로 남아있어 혼동).

        // 사용자 요청 : 종료 시 펌프를 Dry 방향 23ml/m으로 10초 동작시켜(WorkEngine.RunPumpPurgeAsync와
        // 같은 취지 - 습윤 경로에 남아있을 수 있는 액체 정리) 그대로 정지한다.
        progress?.Report((20, "Running pump (dry mode)..."));
        SetPump(23, false);
        Thread.Sleep(10000);

        progress?.Report((30, "Stopping pump..."));
        PumpStop();

        // 사용자 요청 : 종료 시 Tank/Cell에 압력(0.2bar 이상)이 남아있으면 Cell+Vent 밸브를 열어
        // 0.2bar 이하가 될 때까지 기다린 뒤 종료한다(전원이 꺼진 채로 가스가 갇혀있지 않도록). 최대
        // 2분까지만 기다리고, 그 이상 걸리면(밸브 이상 등) 종료 자체를 무한정 막지는 않는다.
        var state = AppState.Instance;
        if (state.TankPressure > 0.2 || state.CellPressure > 0.2)
        {
            state.CellOn = true;
            state.VentOn = true;
            var sw = Stopwatch.StartNew();
            // 사용자 요청 : 2분은 너무 길다 - 실측상 10초면 가스가 다 빠진다. 15초(약간의 여유)로 줄인다.
            while ((state.TankPressure > 0.2 || state.CellPressure > 0.2) && sw.Elapsed.TotalSeconds < 15)
            {
                progress?.Report((60, $"Releasing gas... (Tank {state.TankPressure:0.0} bar, Cell {state.CellPressure:0.0} bar)"));
                Thread.Sleep(500);
            }
        }

        progress?.Report((85, "Resetting digital outputs..."));
        if (IsArioConnected)
        {
            try
            {
                _doState = 0;
                _ario.WriteDigitalOutputsRaw(_doState);
                _arioConsecutiveFailures = 0;
            }
            catch { OnArioPollFailure(); }
        }

        progress?.Report((100, "Shutdown preparation complete"));
    }

    public void SetTemp(double tempC)
    {
        // 사용자 보고(전체 브랜치 리뷰 반영) : 연결이 끊긴 순간 들어온 명령이 그냥 사라지면(IsRs485Connected
        // 체크를 목표값 세팅보다 먼저 하면) 재연결돼도 아무도 그 목표를 기억하지 못해 영원히 반영 안 된다 -
        // 목표값은 연결 여부와 무관하게 항상 기록하고, 실제 쓰기 시도만 연결 상태로 가드한다(재연결되면
        // Poll()이 다음 틱에 알아서 조정한다).
        int target = Math.Clamp((int)Math.Round(tempC), 30, 80);
        lock (_reconcileGate) { _desiredSv = target; }
        if (!IsTm22cbConnected) return;
        ApplyPidZoneIfNeeded(tempC);
        TryWriteSv(target);
    }

    private void TryWriteSv(int target)
    {
        try { _tm22cb.SetTemp(target); _tm22cbConsecutiveFailures = 0; }
        catch { OnTm22cbPollFailure(); }
    }

    // 사용자 요청 : 목표온도가 바뀔 때(레시피 블록/DT 화면 수동 설정/ApplySafetyStop·PrepareForShutdown의
    // SetTemp(30) 복귀 등 SetTemp를 부르는 모든 경로) PidZoneSchedule 구간에 맞는 PID(비례대/적분/미분)를
    // 먼저 장치에 써서, 한 세트뿐인 CH1 PID가 구간에 맞게 자동전환되게 한다. 튜닝 안 된 구간이면 장치값을
    // 그대로 둔다(검증 안 된 값이 들어가지 않도록).
    private void ApplyPidZoneIfNeeded(double tempC)
    {
        int idx = PidZoneSchedule.ResolveZoneIndex(tempC);
        if (idx == _lastAppliedZoneIndex) return;
        var zone = PidZoneSchedule.Zones[idx];
        if (!zone.IsTuned) return;

        try
        {
            _tm22cb.WriteHeatingPid(zone.ProportionalBandRaw, zone.IntegralTimeSec, zone.DerivationTimeSec);
            Thread.Sleep(200);
            _tm22cb.WriteHeatingPid(zone.ProportionalBandRaw, zone.IntegralTimeSec, zone.DerivationTimeSec);
            _lastAppliedZoneIndex = idx;
            _tm22cbConsecutiveFailures = 0;
        }
        catch { OnTm22cbPollFailure(); } // 실패 시 _lastAppliedZoneIndex를 갱신하지 않아 다음 SetTemp 때 재시도된다.
    }

    private void TryWriteSafeConfig()
    {
        try { _tm22cb.EnsureSafeOutputConfig(); _tm22cbConsecutiveFailures = 0; }
        catch { OnTm22cbPollFailure(); }
    }

    public bool IsSafeConfigApplied() { lock (_reconcileGate) return SafeConfigOk(_actualSafeConfig); }

    // 사용자 요청 : "TM1(CH1)의 모든 파라미터 값을 읽어달라" + "어드레스 값도" + "IO 모니터처럼 큰 화면에
    // 전체 파라미터 다 나오게" - DT 화면의 CH1 파라미터 화면(OpenTm22cbParamsCommand)을 열 때 이 하나로
    // 통신 국번/통신쓰기 여부/장치 정보/CH1 전체 파라미터를 한 번에 읽어온다.
    // 사용자 보고("PV는 정상 폴링되는데 이 화면은 계속 읽기 실패") 조사 : Tm22cbClient.ReadAllCh1ParametersReport
    // 내부는 이미 구간별로 예외를 잡아 던지지 않도록 되어 있어, 여기서 예외가 난다면 그 자체가 원인 파악에
    // 중요한 단서다 - 뭉뚱그려 null을 반환하지 않고 실제 예외 종류/메시지를 그대로 화면에 보여준다.
    public string ReadAllTempCh1ParametersReport()
    {
        if (!IsTm22cbConnected) return "읽기 실패 (IsTm22cbConnected=false - TM2-22CB 연결이 끊긴 상태로 기록되어 있음)";
        try
        {
            var v = _tm22cb.ReadAllCh1ParametersReport();
            _tm22cbConsecutiveFailures = 0;
            return v;
        }
        catch (Exception ex)
        {
            OnTm22cbPollFailure();
            return $"읽기 실패 (예외 발생 : {ex.GetType().Name} - {ex.Message})";
        }
    }

    public void TempRun() => SetDesiredRunStop(TM2_22CB.VAL_RUN);
    public void TempStop() => SetDesiredRunStop(TM2_22CB.VAL_STOP);

    private void SetDesiredRunStop(int target)
    {
        lock (_reconcileGate) { _desiredRunStop = target; }
        if (!IsTm22cbConnected) return;
        TryWriteRunStop(target);
    }

    private void TryWriteRunStop(int target)
    {
        try { if (target == TM2_22CB.VAL_RUN) _tm22cb.Run(); else _tm22cb.Stop(); _tm22cbConsecutiveFailures = 0; }
        catch { OnTm22cbPollFailure(); }
    }

    public bool IsSvApplied(int targetSv) { lock (_reconcileGate) return _actualSv == targetSv; }
    public bool IsRunStopApplied(int targetRunStop) { lock (_reconcileGate) return _actualRunStopRaw == targetRunStop; }

    public void SetPump(double mlPerMin, bool isWet)
    {
        var target = (mlPerMin, isWet, Run: true);
        lock (_reconcileGate) { _desiredPump = target; }
        if (!IsDm420prConnected) return;
        TryWritePump(target);
    }

    public void PumpStop()
    {
        (double MlPerMin, bool IsWet, bool Run) target;
        lock (_reconcileGate)
        {
            target = _desiredPump is { } p ? (p.MlPerMin, p.IsWet, false) : (0, false, false);
            _desiredPump = target;
        }
        if (!IsDm420prConnected) return;
        TryWritePump(target);
    }

    // 사용자 보고 : Dry->Wet 전환 등 펌프를 "처음" 켜는 순간에만 소리가 난다 - 이 최초 호출(SetPump/
    // WorkEngine의 조기 펌프 기동)과 Poll()의 500ms 조정 루프가 같은 목표값을 동시에 감지해, 서로 다른
    // 스레드에서 각각 Dm420prClient.SetSpeed()(레지스터 3개를 순서대로 쓰는, 원자적이지 않은 시퀀스)를
    // 동시에 호출할 수 있었다. _lastSentPump는 SetSpeed()가 끝난 뒤에야 갱신되므로, 그 사이(RS-485
    // 왕복 수백ms) Poll()이 여전히 "아직 안 보냈다"고 보고 똑같은 목표로 또 SetSpeed()를 호출 - 두
    // 호출의 레지스터 쓰기 3개씩이 뒤섞이는 것을 막는다.
    // 이제 펌프 명령 실행 전체를 전용 락(_pumpCommandGate)으로 감싸 동시 실행을 막고, 락을 잡은 뒤
    // 목표가 이미 반영되어 있으면(다른 스레드가 먼저 끝냄) 그대로 반환해 중복 전송 자체를 없앤다.
    private readonly object _pumpCommandGate = new();

    private void TryWritePump((double MlPerMin, bool IsWet, bool Run) target)
    {
        lock (_pumpCommandGate)
        {
            lock (_reconcileGate)
            {
                if (_lastSentPump == target) return;
            }
            try
            {
                if (target.Run)
                {
                    _dm420pr.SetSpeed(target.MlPerMin, target.IsWet);
                }
                else
                {
                    _dm420pr.Stop();
                }
                lock (_reconcileGate) { _lastSentPump = target; }
                _dm420prConsecutiveFailures = 0;
            }
            catch { OnDm420prPollFailure(); }
        }
    }

    public bool IsPumpApplied() { lock (_reconcileGate) return _lastSentPump == _desiredPump; }

    // 통신을 직접 하지 않는다(Poll()이 이미 조정 중) - 캐시값만 짧은 간격으로 확인한다. 취소되지 않는
    // 한 스스로 포기하지 않는다(오래 지속되는 불일치에 대한 알림은 UpdateMismatchAlarms가 담당하고,
    // 이 헬퍼는 계속 기다린다 - 사용자 결정: "재시도는 멈추지 않는다").
    public async Task WaitUntilAppliedAsync(Func<bool> isApplied, CancellationToken ct)
    {
        while (!isApplied())
        {
            ct.ThrowIfCancellationRequested();
            await Task.Delay(300, ct);
        }
    }

    // 사용자 요청 : 구간 대표온도로 오토튜닝을 실행해 결과 PID를 읽어와 해당 구간에 저장한다.
    // AUTO_TUNING_EXECUTE가 1로 반영된 뒤 다시 0으로 돌아오면 장치가 튜닝을 끝낸 것으로 본다(매뉴얼에
    // 자동 종료가 명시되어 있지 않아, 최초 1 확인 후 0으로 복귀를 종료 조건으로 삼고 60분 타임아웃을
    // 둔다 - sw.md 공통 타임아웃 관례와 동일).
    // 사용자 요청(전체 브랜치 리뷰 반영) :
    //  - 재진입 방지 : 이미 다른 구간이 튜닝 중이면 즉시 거절한다.
    //  - StartAutoTuning 호출 직전에 장치의 현재 PID를 스냅샷해둔다(preTunePid) - 이 구간이 한 번도
    //    튜닝된 적이 없어도(IsTuned=false) 되돌릴 "직전 상태"가 있어야 한다. ApplyPidZoneIfNeeded는
    //    튜닝 안 된 구간에는 아무것도 쓰지 않으므로(검증 안 된 값 유입 방지 원칙), _lastAppliedZoneIndex
    //    무효화만으로는 중단된 튜닝이 남긴 값을 되돌릴 방법이 없다 - 성공(v==0) 경로를 제외한 모든 종료
    //    경로(조기실패/타임아웃/취소/통신오류)에서 이 스냅샷을 그대로 다시 써서 장치를 원상복구한다.
    //  - StartAutoTuning 호출 직후부터는(성공 이전까지) 장치 PID가 튜닝 루틴에 넘어가 더 이상 알 수
    //    없는 상태가 된다 - 위 복구와 별개로 _lastAppliedZoneIndex도 무효화(-1)해, 다음 SetTemp가
    //    반드시 재확인·재전송하도록 한다(성공 경로는 튜닝 결과가 이미 장치에 반영된 상태이므로 그
    //    구간 인덱스로 다시 채운다).
    //  - RUN 진입은 WorkEngine/OnToggleTempRun과 동일하게 EnsureSafeOutputConfig+RUN을 실제 반영될
    //    때까지 재시도한다 - 이 확인 없이 오토튜닝을 시작하면 출력이 막힌 채로 최대 1시간을 낭비할 수
    //    있다. AppState.SetTemp/IsTempRunning도 WorkEngine과 동일한 순서로(RUN 확인 루프보다 먼저)
    //    맞춰, 재시도 도중이나 취소/오류 시에도 DT 화면이 "정지"로 잘못 보이지 않게 한다.
    //  - AUTO_TUNING_EXECUTE가 시작 10초 안에도 1로 안 읽히면(레지스터가 즉시 자동 복귀되는 유형일 수
    //    있음) 60분을 그냥 흘려보내지 않고 조기에 실패 처리한다.
    //  - 블로킹 RS-485 통신을 Task.Run으로 백그라운드 스레드에서 수행한다(Poll()이 이미 겪은 문제 -
    //    UI 스레드에서 직접 블로킹 I/O를 하면 최대 1초씩 화면이 멈춘다 - 와 동일한 이유).
    public async Task<(bool Success, string Message)> RunZoneAutoTuneAsync(int zoneIndex, IProgress<string>? progress)
    {
        if (!IsTm22cbConnected) return (false, "TM2-22CB(온도컨트롤러)가 연결되어 있지 않습니다.");
        if (zoneIndex < 0 || zoneIndex >= PidZoneSchedule.Zones.Length) return (false, "잘못된 구간 번호입니다.");
        if (_zoneAutoTuneCts != null) return (false, "이미 다른 구간의 오토튜닝이 진행 중입니다.");

        double repTemp = PidZoneSchedule.RepresentativeTempFor(zoneIndex);
        _zoneAutoTuneCts = new CancellationTokenSource();
        var ct = _zoneAutoTuneCts.Token;

        (ushort P, ushort I, ushort D)? preTunePid = null;

        async Task RestorePreTunePidAsync()
        {
            if (preTunePid is not { } pid) return;
            // 사용자 요청(리뷰 반영) : 복구 시도 자체가 실패해도(취소된 ct는 넘기지 않는다 - 이미
            // 취소된 토큰으로 Task.Run을 걸면 아예 실행되지 않는다) 원래 실패 사유(취소/타임아웃/
            // 통신오류)를 그대로 보고한다.
            try { await Task.Run(() => _tm22cb.WriteHeatingPid(pid.P, pid.I, pid.D)); }
            catch { /* 복구 실패는 무시 - 다음 SetTemp가 어차피 _lastAppliedZoneIndex=-1로 재확인한다 */ }
        }

        // 사용자 보고 : 오토튜닝이 실패/취소/타임아웃으로 끝났는데 DT 화면에 가보니 히터가 계속 켜져
        // 있었다 - 성공 이외의 모든 종료 경로에서 반드시 호출해 히터를 끈다. TempStop()은 desired
        // state(_desiredRunStop)도 함께 STOP으로 맞춰두므로, 이후 Poll()이 재개돼도 다시 RUN으로
        // 되돌리지 않는다. 취소된 ct는 넘기지 않는다(이미 취소된 토큰으로 Task.Run을 걸면 실행 자체가
        // 안 된다) - TempStop 내부(TryWriteRunStop)가 이미 자체 예외를 삼키므로 여기선 추가 try/catch가
        // 필요 없다.
        async Task StopHeaterAsync()
        {
            await Task.Run(TempStop);
            AppState.Instance.IsTempRunning = false;
        }

        // 사용자 보고(실기 진단) : 어느 단계에서 실패했는지 알아야 원인을 좁힐 수 있다 - 각 단계 진입
        // 직전에 갱신해두고, 실패 시(catch) 메시지에 그대로 포함한다(임시 진단용).
        string currentStep = "SV 설정";
        try
        {
            await Task.Run(() =>
            {
                _tm22cb.SetTemp(repTemp);
                Thread.Sleep(200);
                _tm22cb.SetTemp(repTemp);
            }, ct);
            AppState.Instance.SetTemp = (int)Math.Round(repTemp);
            AppState.Instance.IsTempRunning = true;

            // 사용자 보고(실기 진단) : 이 두 루프가 개별 통신 실패를 그대로 밖으로 던져서, RS-485 순간
            // 오류 한 번(이 장비에서는 정상적으로 발생하는 것으로 보임 - 코드 전체가 재시도 구조인 이유)
            // 만으로도 오토튜닝 전체가 "통신 오류"로 중단됐다. WorkEngine/OnToggleTempRun 등 다른 모든
            // 유사 루프처럼, 개별 호출의 순간 오류는 삼키고 다음 반복에서 조용히 재시도한다(취소는
            // 그대로 밖으로 전파되어야 하므로 별도로 구분한다).
            // 사용자 보고(실시간 진단 표시줄이 비어 보임) : 안전설정/RUN 확인 단계에서 오래 머무르면
            // 표시줄이 계속 비어 있었다 - 이 단계에 들어서자마자 한 번 갱신해 튜닝 시작 직후 값을 보여준다.
            // 사용자 보고(전체 구간 튜닝 실패 - TimeoutException) : 처음에는 이 루프들의 반복마다(300ms/
            // 800ms 주기로) 갱신을 걸었더니 CH1/SV/RUN/가열출력을 읽는 통신 4건이 매 반복 추가되어
            // RS-485 버스가 밀렸고, 바로 다음 "PID 스냅샷 읽기" 단계가 타임아웃으로 실패했다 - 루프
            // 반복마다가 아니라 각 단계 진입 시 한 번만 갱신한다.
            await Task.Run(() => UpdateTuneDiagnostics(0), ct);

            // 사용자 보고("오토튜닝 안돼" - 1~2분 동안 화면이 그대로 멈춰 아무 표시도 없었음) : 이 아래
            // 두 확인 루프가 hw.md의 통신 타임아웃(3분) 정책과 달리 while(true)로 무한 재시도만 하고
            // 있었다 - CLAUDE.md/hw.md가 명시한 3분 타임아웃을 여기도 적용해, 장치가 계속 응답이
            // 없거나(전원 차단 등) 안전설정/RUN이 끝내 반영되지 않으면 조용히 영원히 도는 대신 명확한
            // 실패로 끝낸다. progress?.Report도 단계 진입 시 남겨 StatusText가 최소한 "지금 이 단계
            // 중"이라는 걸 보여주게 한다(이전엔 이 구간에서 아무 보고도 없었다).
            currentStep = "안전설정 확인";
            progress?.Report("안전설정 확인 중...");
            var safeConfigTimeout = Stopwatch.StartNew();
            // 사용자 보고(타임아웃 메시지의 진단 재읽기까지 실패해 상세가 비어 있었음) : 루프 안에서
            // 조용히 삼키던 예외를 매 반복 여기에 남겨둔다 - "값이 틀림"과 "애초에 통신 자체가 안 됨"을
            // 구분하려면 타임아웃 시점의 단발성 재확인 한 번보다, 3분 내내 실제로 무엇에 실패했는지가
            // 더 정확하다.
            Exception? lastSafeConfigEx = null;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                if (safeConfigTimeout.Elapsed > TimeSpan.FromMinutes(3))
                {
                    string detail;
                    if (lastSafeConfigEx != null)
                    {
                        detail = $" (반복 중 마지막 오류 : {lastSafeConfigEx.GetType().Name} - {lastSafeConfigEx.Message})";
                    }
                    else
                    {
                        try
                        {
                            var cfg = await Task.Run(() => _tm22cb.ReadSafeOutputConfig(), ct);
                            detail = $" (현재값 : OperatingType={cfg.OperatingType}, StopMv={cfg.StopMv}, ManualReset={cfg.ManualReset} / 목표값 : OperatingType={TM2_22CB.VAL_OPERATING_TYPE_HEATING}, StopMv=0, ManualReset=0)";
                        }
                        catch (Exception exDiag) { detail = $" (진단 읽기도 실패 : {exDiag.GetType().Name} - {exDiag.Message})"; }
                    }
                    await StopHeaterAsync();
                    return (false, $"안전설정 확인이 3분 내에 반영되지 않아 오토튜닝을 중단했습니다.{detail}");
                }
                try { await Task.Run(() => _tm22cb.EnsureSafeOutputConfig(), ct); }
                catch (OperationCanceledException) { throw; }
                catch (Exception exWrite) { lastSafeConfigEx = exWrite; }
                await Task.Delay(300, ct);
                bool ok;
                try { ok = await Task.Run(() => _tm22cb.IsSafeOutputConfigOk(), ct); }
                catch (OperationCanceledException) { throw; }
                catch (Exception exRead) { ok = false; lastSafeConfigEx = exRead; }
                if (ok) break;
            }
            await Task.Run(() => UpdateTuneDiagnostics(0), ct);

            currentStep = "RUN 확인";
            progress?.Report("RUN 확인 중...");
            var runConfirmTimeout = Stopwatch.StartNew();
            Exception? lastRunConfirmEx = null;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                if (runConfirmTimeout.Elapsed > TimeSpan.FromMinutes(3))
                {
                    string detail;
                    if (lastRunConfirmEx != null)
                    {
                        detail = $" (반복 중 마지막 오류 : {lastRunConfirmEx.GetType().Name} - {lastRunConfirmEx.Message})";
                    }
                    else
                    {
                        try
                        {
                            var runStopNow = await Task.Run(() => _tm22cb.ReadRunStop(), ct);
                            detail = $" (현재값 : RunStop={runStopNow} / 목표값 : RunStop={TM2_22CB.VAL_RUN})";
                        }
                        catch (Exception exDiag) { detail = $" (진단 읽기도 실패 : {exDiag.GetType().Name} - {exDiag.Message})"; }
                    }
                    await StopHeaterAsync();
                    return (false, $"RUN 확인이 3분 내에 반영되지 않아 오토튜닝을 중단했습니다.{detail}");
                }
                try { await Task.Run(() => _tm22cb.Run(), ct); }
                catch (OperationCanceledException) { throw; }
                catch (Exception exWrite) { lastRunConfirmEx = exWrite; }
                await Task.Delay(800, ct);
                int runStopVal;
                try { runStopVal = await Task.Run(() => _tm22cb.ReadRunStop(), ct); }
                catch (OperationCanceledException) { throw; }
                catch (Exception exRead) { lastRunConfirmEx = exRead; continue; }
                if (runStopVal == TM2_22CB.VAL_RUN) break;
            }

            await Task.Run(() => UpdateTuneDiagnostics(0), ct);

            currentStep = "PID 스냅샷 읽기";
            var snapshot = await Task.Run(() => _tm22cb.ReadHeatingPid(), ct);
            preTunePid = (snapshot.ProportionalBandRaw, snapshot.IntegralTimeSec, snapshot.DerivationTimeSec);

            // 이 지점부터(StartAutoTuning 호출 이후) 성공 이전까지는 장치 PID가 알 수 없는 상태다.
            _lastAppliedZoneIndex = -1;
            currentStep = "오토튜닝 시작 명령";
            await Task.Run(() => _tm22cb.StartAutoTuning(), ct);
            progress?.Report($"오토튜닝 시작 (대표온도 {repTemp:0.#}도)");

            currentStep = "오토튜닝 시작 확인(10초 이내)";
            bool sawStarted = false;
            var startCheck = Stopwatch.StartNew();
            while (!sawStarted && startCheck.Elapsed < TimeSpan.FromSeconds(10))
            {
                ct.ThrowIfCancellationRequested();
                await Task.Delay(1000, ct);
                ushort v0;
                try { v0 = await Task.Run(() => _tm22cb.ReadAutoTuningExecute(), ct); }
                catch { continue; }
                if (v0 == 1) sawStarted = true;
            }
            if (!sawStarted)
            {
                try { await Task.Run(() => _tm22cb.StopAutoTuning(), ct); } catch { /* 시작 자체가 안 됐다면 무해 */ }
                await RestorePreTunePidAsync();
                await StopHeaterAsync();
                return (false, "오토튜닝이 시작되지 않았습니다.");
            }

            currentStep = "오토튜닝 진행 확인";
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed < TimeSpan.FromMinutes(60))
            {
                ct.ThrowIfCancellationRequested();
                await Task.Delay(1000, ct);

                ushort v;
                try { v = await Task.Run(() => _tm22cb.ReadAutoTuningExecute(), ct); }
                catch { continue; } // 순간 통신 오류는 다음 폴링에서 재시도

                await Task.Run(() => UpdateTuneDiagnostics(v), ct);

                if (v == 0)
                {
                    var (p, i, d) = await Task.Run(() => _tm22cb.ReadHeatingPid(), ct);
                    var zone = PidZoneSchedule.Zones[zoneIndex];
                    zone.IsTuned = true;
                    zone.ProportionalBandRaw = p;
                    zone.IntegralTimeSec = i;
                    zone.DerivationTimeSec = d;
                    // 방금 튜닝된 값이 이미 장치에 반영된 상태이므로 다음 SetTemp에서 중복 전송하지 않는다.
                    _lastAppliedZoneIndex = zoneIndex;
                    // 사용자 보고 : 오토튜닝이 성공으로 끝났는데도 DT 화면에 히터가 계속 ON으로 표시됐다 -
                    // 다른 모든 종료 경로(실패/타임아웃/취소)와 동일하게 성공 시에도 히터를 끈다.
                    await StopHeaterAsync();
                    progress?.Report("오토튜닝 완료");
                    return (true, "오토튜닝이 완료되어 이 구간에 저장했습니다.");
                }
                progress?.Report($"오토튜닝 진행 중... ({sw.Elapsed:mm\\:ss} 경과)");
            }

            await Task.Run(() => _tm22cb.StopAutoTuning(), ct);
            await RestorePreTunePidAsync();
            await StopHeaterAsync();
            return (false, "오토튜닝이 60분 내에 끝나지 않아 중단했습니다.");
        }
        catch (OperationCanceledException)
        {
            try { await Task.Run(() => _tm22cb.StopAutoTuning()); } catch { /* 취소 처리 중 순간 통신 오류는 무시 - 사용자가 다시 시도 가능 */ }
            await RestorePreTunePidAsync();
            await StopHeaterAsync();
            return (false, "사용자가 취소했습니다.");
        }
        catch (Exception ex)
        {
            // 이 메서드 내 다른 하드웨어 호출이 실패해도 다른 public 메서드와 같은 규칙(예외를 밖으로
            // 내보내지 않고 OnTm22cbPollFailure로 집계)을 지킨다 - 오토튜닝은 TM2(온도)만 다루므로 펌프
            // 연결 상태에는 영향을 주지 않는다.
            // 사용자 보고(실기 진단) : "통신 오류"로만 뭉뚱그리면 원인을 못 좁힌다 - ReadAllTempCh1ParametersReport와
            // 같은 방식으로 실제 예외 종류/메시지를 그대로 보여준다(임시 진단용 - 원인 파악되면 되돌려도 됨).
            OnTm22cbPollFailure();
            await RestorePreTunePidAsync();
            await StopHeaterAsync();
            return (false, $"통신 오류로 오토튜닝이 중단되었습니다. [{currentStep} 단계] (예외 발생 : {ex.GetType().Name} - {ex.Message})");
        }
        finally
        {
            _zoneAutoTuneCts = null;
        }
    }

    public void CancelZoneAutoTune() => _zoneAutoTuneCts?.Cancel();

    // 사용자 요청 : 오토튜닝 중에는 Poll()이 쉬어서 DT 화면 평소 실시간 표시가 멈추므로, 오토튜닝이 이미
    // 쥐고 있는 통신으로 직접 CH1 온도·SV·RUN 여부·가열 조작량·오토튜닝 상태를 읽어 보여준다. 이
    // 메서드 자체도 블로킹 RS-485 읽기라 반드시 Task.Run 델리게이트 안에서만 호출한다. 실패해도(순간
    // 통신 오류) 튜닝 자체를 막지 않도록 예외를 여기서 삼킨다 - 다음 주기에 다시 시도된다.
    // 사용자 보고(실기 진단 : 온도가 실제로 오르는데 표시줄이 멈춰있음) : 이 메서드가 Task.Run 델리게이트
    // "안에서" AppState.Instance.TuneDiagnosticsText를 직접 썼더니, WPF 바인딩이 UI 스레드가 아닌
    // 곳에서의 갱신을 거부하며 던지는 예외가 바로 위 try/catch에 조용히 삼켜져 텍스트가 절대 안 바뀌었다 -
    // RS-485 읽기는 그대로 이 스레드에서 하되, 프로퍼티 대입만 UI 스레드로 넘긴다
    // (OnOpenTm22cbParams의 Application.Current.Dispatcher.BeginInvoke와 같은 패턴).
    private void UpdateTuneDiagnostics(ushort autoTuningExecute)
    {
        try
        {
            double ch1 = _tm22cb.ReadPresentTemp();
            int sv = _tm22cb.ReadCurrentSv();
            int runStop = _tm22cb.ReadRunStop();
            int heatingMv = _tm22cb.ReadHeatingMv();
            string text =
                $"CH1 {ch1:0.0}℃  |  SV {sv}℃  |  RUN {(runStop == TM2_22CB.VAL_RUN ? "ON" : "OFF")}  |  가열출력 {heatingMv}%  |  오토튜닝 {(autoTuningExecute == 1 ? "진행중" : "대기")}";
            _timer.Dispatcher.BeginInvoke(() => AppState.Instance.TuneDiagnosticsText = text);
        }
        catch { /* 진단 표시 실패는 튜닝 자체에 영향 주지 않는다 */ }
    }

    // 사용자 요청(전체 브랜치 리뷰 반영) : 구간 경계가 바뀌면 각 구간이 커버하는 온도 범위 자체가
    // 달라지므로, "마지막에 적용한 구간" 캐시가 더 이상 유효하다고 볼 수 없다 - 다음 SetTemp가 무조건
    // 다시 확인·재전송하도록 무효화한다.
    public void InvalidatePidZoneCache() => _lastAppliedZoneIndex = -1;
}
