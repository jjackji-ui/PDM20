# RS-485 쓰기-검증 이벤트 기반 재설계

- 작성일: 2026-09-15
- 배경: 실사용 중 `App.xaml.cs`의 시작 시퀀스(`EnsureTempSafeOutputConfig`/`TempStop` 반영 확인 `while(true)` 루프)가 몇 분째 풀리지 않고 멈추는 문제가 발생했다. 원인 조사 결과, 이 루프에는 애초에 타임아웃이 없다: "쓰기 → 200~800ms 대기 → 자체 동기 읽기로 재확인 → 안 맞으면 무한 반복"하는 패턴이 `App.xaml.cs`(시작), `WorkEngine.cs`(레시피 블록 시작, 2곳), `AppState.CommitTempSvAsync`, `AppState.OnToggleTempRun` 5곳에 거의 동일하게 흩어져 있고, 목표값과 실제값이 영원히 다른 상황(예: TM-22CB의 통신쓰기(Comm Write)가 DISABLE이라 쓰기가 조용히 무시됨)이면 정말로 무한정 대기한다. 이 패턴은 며칠 전 "RS-485 순간 오류로 쓰기가 씹힐 수 있어 반영될 때까지 재시도"하려는 의도로 사용자가 직접 요청해 추가된 것이었다.
- 이번 재설계는 그 의도(반영될 때까지 계속 시도)는 유지하되, 구조를 "호출부마다 자체적으로 쓰고 재확인"에서 "중앙 한 곳(Poll)에서 목표값과 폴링 캐시값을 비교해 조정"으로 바꿔 (1) 불필요한 중복 통신을 없애고 (2) 실제 타임아웃 없는 무한 대기 구조를 없애고 (3) 오래 안 맞으면 알람으로 운영자에게 알린다.

## 범위

- **포함**: 온도 SV, RUN/STOP, 안전설정(Operating Type/Stop MV/Manual Reset) — TM-22CB. 펌프 속도/Wet·Dry/RUN·STOP — DM420PR.
- **제외**: 이번에 추가한 PID 구간 오토튜닝(`HardwareCommunicationService.RunZoneAutoTuneAsync`)은 이미 자체 취소 토큰과 타임아웃(10초 조기실패, 60분 상한)을 갖고 있어 이번 범위에서 제외한다. 필요하면 이후 별도로 이 설계 위에 올릴 수 있다.
- 펌프(DM420PR)는 현재 장치에서 값을 다시 읽어오는 레지스터/메서드가 전혀 없다(쓰기 레지스터만 정의됨). 따라서 펌프는 "장치에서 읽은 실제값"이 아니라 "우리가 마지막으로 예외 없이 전송에 성공한 값"을 기준으로 비교한다.

## 핵심 아이디어

`HardwareCommunicationService.Poll()`은 이미 500ms마다 DispatcherTimer로 PV(CH1/CH2)·RunStop(bool)·SV를 읽어 `AppState`에 반영하고 있다. 여기에 RunStop **원시값**과 안전설정 3개 레지스터를 추가로 읽어 내부에 캐시해두고, 다음 두 가지로 나눈다:

1. **이벤트(쓰기 트리거)**: `SetTemp`/`TempRun`/`TempStop`/`SetPump`/`PumpStop`는 **외부 시그니처를 그대로 유지**한다 — 호출부(WorkEngine, DT 화면 등 수십 곳)는 코드를 바꿀 필요가 없다. 내부 동작만 바뀐다: 호출되면 "목표값(desired)"을 저장하고, 그 자리에서 1회 쓰기를 시도한다(기존과 동일하게 최대 Modbus 타임아웃 1초). 루프도 재시도도 여기서는 하지 않는다.
2. **조정(Reconciliation)**: `Poll()`의 매 틱(500ms)마다, 방금 읽은 "실제값 캐시"와 "목표값"을 비교해서 다르면 그때 딱 한 번 다시 쓴다(같으면 아무것도 안 함). 이게 유일한 재시도 지점이다.

이 둘을 합치면: 목표값이 바뀐 그 순간 한 번 시도하고, 그 뒤로는 500ms마다 "아직도 안 맞으면 한 번 더" 자연스럽게 재시도되며, 매 시도는 Modbus 자체 타임아웃(1초)으로 항상 유한하다. 기존의 "호출부가 직접 Sleep하며 자체 재확인 루프를 도는" 5곳은 이제 통신을 하지 않는 가벼운 "캐시값이 목표와 같아질 때까지 기다리는" 헬퍼로 교체된다.

## 데이터 모델과 스레드 안전성

목표값(`_desired*`)은 공개 메서드(UI 스레드 등 호출자 스레드)에서 쓰이고, 실제값 캐시(`_actual*`)는 `Poll()`의 백그라운드 스레드(`Task.Run` 내부)에서 쓰인다 - 두 스레드가 같은 변수를 건드리므로 락으로 보호한다. 기존 `Rs485Bus`가 통신 자체를 `_gate` 락 하나로 직렬화하는 것과 같은 방식으로, 이 목표값/캐시값 묶음도 전용 락 하나(`_reconcileGate`)로 보호한다 - 필드 하나하나에 `volatile`/`Interlocked`를 적용하는 대신(튜플 타입은 `volatile` 자체가 안 됨), 읽기/쓰기 전체를 감싸는 단순한 락 하나로 처리한다.

`HardwareCommunicationService`에 필드 추가(모두 private):

```csharp
private readonly object _reconcileGate = new();

// 목표값 - SetTemp/TempRun/TempStop/SetPump/PumpStop가 이벤트로 세팅한다(_reconcileGate로 보호).
private int? _desiredSv;
private int? _desiredRunStop;                              // TM2_22CB.VAL_RUN / VAL_STOP
private (double MlPerMin, bool IsWet, bool Run)? _desiredPump;

// 실제값 캐시 - Poll()이 500ms마다 채운다(온도만 장치에서 직접 읽은 값).
private int? _actualSv;
private int? _actualRunStopRaw;
private (int OperatingType, int StopMv, int ManualReset)? _actualSafeConfig;

// 펌프는 읽기 레지스터가 없어 "마지막으로 예외 없이 전송 성공한 값"을 실제값으로 간주한다.
private (double MlPerMin, bool IsWet, bool Run)? _lastSentPump;

// 불일치 지속시간 추적(알람용) - 해소되면 null로 리셋.
private DateTime? _svMismatchSince;
private DateTime? _runStopMismatchSince;
private DateTime? _safeConfigMismatchSince;
private DateTime? _pumpMismatchSince;
private bool _svAlarmRaised, _runStopAlarmRaised, _safeConfigAlarmRaised, _pumpAlarmRaised;

private static readonly TimeSpan MismatchAlarmThreshold = TimeSpan.FromSeconds(30);
```

## `Poll()` 확장과 조정 로직의 위치 (중요: 반드시 백그라운드 스레드에서)

`Poll()`은 지금도 "실제 통신은 `Task.Run`(백그라운드 스레드)에서 하고, `AppState` 갱신처럼 가벼운 UI 바인딩 알림만 `await` 이후(UI 스레드)에서 한다"는 원칙으로 이미 한 번 리팩터링된 코드다(그 전엔 UI 스레드에서 직접 통신하다 앱이 멈추는 문제가 있었다). **조정(비교 후 재전송)의 실제 쓰기도 이 원칙을 그대로 따라야 한다** - 재전송이 필요할 때 그 쓰기를 UI 스레드 쪽(`await` 이후)에서 하면, 같은 문제(불일치가 있을 때마다 최대 1초씩 UI가 멈춤)가 그대로 재현된다.

그래서 조정은 전부 기존 `Task.Run` 블록 **안에서** 일어난다:

```csharp
await Task.Run(() =>
{
    // ... 기존 읽기(ReadPresentTempBoth/ReadRunStop/ReadCurrentSv) 그대로 ...
    try { safeConfigRaw = (_tm22cb.ReadOperatingType(), _tm22cb.ReadStopMv(), _tm22cb.ReadManualReset()); }
    catch (Exception ex) { safeConfigEx = ex; }

    if (pollRs485)
    {
        int? desiredSv; int? desiredRunStop; (double MlPerMin, bool IsWet, bool Run)? desiredPump;
        lock (_reconcileGate) { desiredSv = _desiredSv; desiredRunStop = _desiredRunStop; desiredPump = _desiredPump; }

        if (desiredSv is { } dsv && deviceSvEx == null && deviceSv != dsv) TryWriteSv(dsv);
        if (desiredRunStop is { } drs && heatingOnRawEx == null && (int)heatingOnRaw != drs) TryWriteRunStop(drs);
        if (safeConfigEx == null && !SafeConfigOk(safeConfigRaw)) TryWriteSafeConfig();
        if (desiredPump is { } dp && _lastSentPump != dp) TryWritePump(dp);
    }
});
```

(`Tm22cbClient`에 `ReadOperatingType`/`ReadStopMv`/`ReadManualReset` 3개 읽기 메서드 신규 추가 - 기존 `IsSafeOutputConfigOk()`가 이미 이 3개를 읽고 있으므로 그 내부 로직을 재사용/분리한다.)

UI 스레드 복귀 후(`await` 다음)에는 캐시 갱신 + 알람 판단만 한다(통신 없음, 가벼움):

```csharp
lock (_reconcileGate)
{
    if (heatingOnRawEx == null) _actualRunStopRaw = heatingOnRaw;
    if (deviceSvEx == null) _actualSv = deviceSv;
    if (safeConfigEx == null) _actualSafeConfig = safeConfigRaw;
}
CheckMismatchAlarm(ref _svMismatchSince, ref _svAlarmRaised, _desiredSv is { } d1 && _actualSv != d1, "온도 설정값(SV)");
CheckMismatchAlarm(ref _runStopMismatchSince, ref _runStopAlarmRaised, _desiredRunStop is { } d2 && _actualRunStopRaw != d2, "RUN/STOP");
CheckMismatchAlarm(ref _safeConfigMismatchSince, ref _safeConfigAlarmRaised, !IsSafeConfigApplied(), "안전설정(Operating Type/Stop MV/Manual Reset)");
CheckMismatchAlarm(ref _pumpMismatchSince, ref _pumpAlarmRaised, _desiredPump is { } d3 && _lastSentPump != d3, "펌프");
```

`TryWriteSv`/`TryWriteRunStop`/`TryWriteSafeConfig`/`TryWritePump`(전부 파라미터로 목표값을 받는 형태)는 지금 `SetTemp`/`TempRun`/`TempStop`/`EnsureTempSafeOutputConfig`/`SetPump`/`PumpStop`가 하던 것과 동일한 한 번짜리 try/catch 쓰기(성공 시 `_rs485ConsecutiveFailures = 0`, 실패 시 `OnRs485PollFailure()`)이며, 이벤트 발생 시(공개 메서드 호출 시, 호출자 스레드)와 `Poll()` 조정 시(백그라운드 스레드) 양쪽에서 공유한다 - 실제 `_tm22cb`/`Rs485Bus` 호출 자체는 `Rs485Bus._gate` 락으로 이미 직렬화되어 있으므로 이 메서드들 안에서 `_reconcileGate`를 잡을 필요는 없다(목표값을 읽을 때만 `_reconcileGate`로 스냅샷을 뜬다). `TryWriteSafeConfig`는 앱 시작 직후(연결되면 바로) 첫 `Poll()` 틱에서도 자동으로 한 번 시도된다 - 별도로 아무도 "이벤트"를 안 걸어도 무조건 확인 대상이기 때문이다.

## 공개 API (시그니처 유지, 동작만 변경)

```csharp
public void SetTemp(double tempC)
{
    if (!IsRs485Connected) return;
    int target = Math.Clamp((int)Math.Round(tempC), 30, 80);
    lock (_reconcileGate) { _desiredSv = target; }
    ApplyPidZoneIfNeeded(tempC); // 기존 유지(구간별 PID 전환)
    TryWriteSv(target);
}

public void TempRun() { SetDesiredRunStop(TM2_22CB.VAL_RUN); }
public void TempStop() { SetDesiredRunStop(TM2_22CB.VAL_STOP); }

private void SetDesiredRunStop(int target)
{
    if (!IsRs485Connected) return;
    lock (_reconcileGate) { _desiredRunStop = target; }
    TryWriteRunStop(target);
}

public void SetPump(double mlPerMin, bool isWet)
{
    if (!IsRs485Connected) return;
    var target = (mlPerMin, isWet, Run: true);
    lock (_reconcileGate) { _desiredPump = target; }
    TryWritePump(target);
}

public void PumpStop()
{
    if (!IsRs485Connected) return;
    (double, bool, bool) target;
    lock (_reconcileGate) { target = _desiredPump is { } p ? (p.MlPerMin, p.IsWet, false) : (0, false, false); _desiredPump = target; }
    TryWritePump(target);
}
```

안전설정(Operating Type/Stop MV/Manual Reset)은 SV처럼 "상황에 따라 달라지는 목표값"이 아니라 "항상 그래야 하는 고정값"이다 - 별도의 `_desired`/`TempRun` 트리거 없이 `ReconcileSafeConfig`가 **RUN/STOP과 무관하게 매 Poll() 틱마다 무조건** 확인·교정한다. 기존 `App.xaml.cs` 시작 시퀀스가 RUN/STOP을 정하기도 전에 안전설정부터 무조건 검증하던 것과 동일한 동작이다.

## 대기 헬퍼 (기존 5곳이 이걸로 교체됨)

```csharp
public bool IsSvApplied(int targetSv) { lock (_reconcileGate) return _actualSv == targetSv; }
public bool IsRunStopApplied(int targetRunStop) { lock (_reconcileGate) return _actualRunStopRaw == targetRunStop; }
public bool IsSafeConfigApplied() { lock (_reconcileGate) return SafeConfigOk(_actualSafeConfig); }
public bool IsPumpApplied() { lock (_reconcileGate) return _lastSentPump == _desiredPump; }

private static bool SafeConfigOk((int OperatingType, int StopMv, int ManualReset)? c) =>
    c is { } v && v.OperatingType == TM2_22CB.VAL_OPERATING_TYPE_HEATING && v.StopMv == 0 && v.ManualReset == 0;

// 통신을 직접 하지 않는다(Poll()이 이미 조정 중) - 캐시값만 짧은 간격으로 확인한다.
// 취소되지 않는 한 스스로 포기하지 않는다(오래 지속되는 불일치에 대한 알림은 Poll()의
// CheckMismatchAlarm이 담당하고, 이 헬퍼는 계속 기다린다 - 사용자 결정: "재시도는 멈추지 않는다").
public async Task WaitUntilAppliedAsync(Func<bool> isApplied, CancellationToken ct)
{
    while (!isApplied())
    {
        ct.ThrowIfCancellationRequested();
        await Task.Delay(300, ct);
    }
}
```

4개 호출부는 값이 실제로 반영될 때까지 **블로킹 대기**가 필요해서 `WaitUntilAppliedAsync`로 교체한다: `WorkEngine.cs`(레시피 블록 시작, `ct` 있음 - 온도/RUN이 실제로 반영된 뒤에야 압력 채우기 등 다음 단계로 넘어가야 하므로 대기가 맞다), `AppState.CommitTempSvAsync`(`IsSvApplied`, generation 취소 로직 유지), `AppState.OnToggleTempRun`(`IsSafeConfigApplied`+`IsRunStopApplied`, generation 유지).

**`App.xaml.cs` 시작 시퀀스는 다르다 - 사용자 요청(오늘 실사용 중 재확인) : 시작 화면은 값이 실제로 반영될 때까지 기다리면 안 된다.** RS-485 연결(`TryConnectAsync`, 포트 열기+프로브 읽기 성공)까지만 확인하고, SV=30/STOP 반영 자체는 목표값만 세팅해서 이벤트를 걸어두고 곧장 다음 단계(메인 화면 표시)로 넘어간다 - 실제 반영은 이후 `Poll()`이 백그라운드에서 계속 조정한다(30초 넘게 안 맞으면 위에서 정의한 알람이 뜨지만, 그동안 화면은 막혀있지 않는다):

```csharp
hw.SetTemp(30);   // 목표값만 세팅 + 1회 시도. 대기하지 않는다.
hw.TempStop();    // 마찬가지.
hw.PumpStop();
// WaitUntilAppliedAsync를 호출하지 않는다 - 여기서 더 이상 아무것도 기다리지 않고 바로 다음 단계로 진행.
```

이렇게 하면 "TM-22CB가 응답은 하는데 설정이 안 맞아서(예: 통신쓰기 DISABLE) 영원히 대기"하던 오늘 겪은 문제가 시작 화면에서는 아예 발생할 수 없다 - 최악의 경우에도 앱은 정상적으로 뜨고, 화면 어딘가(StatusText)에 "안전설정 반영 지연" 알람만 보이는 상태가 된다.

`TryReadCurrentSv`/`TryVerifySafeOutputConfig`/`TryReadCurrentRunStop`(옛 자체-재확인용 메서드)는 이 5곳 외 다른 사용처가 없음을 확인했으므로 교체 후 삭제한다.

## 알람

```csharp
private void CheckMismatchAlarm(ref DateTime? since, ref bool alarmRaised, bool mismatched, string label)
{
    if (!mismatched) { since = null; alarmRaised = false; return; }
    since ??= DateTime.Now;
    if (!alarmRaised && DateTime.Now - since.Value > MismatchAlarmThreshold)
    {
        MeasurementRepository.InsertAlarm(null, "CONFIG_MISMATCH", $"{label}이(가) {MismatchAlarmThreshold.TotalSeconds:0}초 넘게 장치에 반영되지 않고 있습니다(계속 재시도 중).");
        AppState.Instance.StatusText = $"[알람] {label} 반영 지연 - 계속 재시도 중";
        alarmRaised = true;
    }
}
```

- 알람은 불일치가 시작된 지 30초 넘었을 때 **한 번만** 기록한다(스팸 방지). 해소되면 `since`/`alarmRaised`가 리셋되어 다음에 또 오래 안 맞으면 다시 알람이 뜰 수 있다.
- 기존 `OnRs485PollFailure`(3회 연속 통신 자체 실패 시 `COMM_FAIL` 알람 + 버스 닫음)와는 다른 상황이다 - 여기서 다루는 건 "통신은 되는데(쓰기 자체는 예외 없이 성공) 값이 반영이 안 되는" 경우다. 계속 재시도하며, 버스를 닫지 않는다(사용자 결정 - "계속 재시도").
- 이 알람은 DB 로그 + `AppState.StatusText` 갱신만 한다(작업을 막는 모달 팝업은 띄우지 않는다) - 재시도가 백그라운드에서 계속 진행 중이라는 점과 일관되게, 조용히 알리는 정도로 한다.

## 에러 처리

- 각 `TryWrite*` 메서드는 기존 스타일 그대로: 예외를 잡아 `OnRs485PollFailure()`로 집계하고 밖으로 던지지 않는다.
- `IsRs485Connected`가 꺼지면(3회 연속 통신 실패) 목표값(`_desired*`)은 그대로 유지된다 - 재연결되면(Poll()의 기존 5초 재연결 로직) 다음 폴링 틱에서 자동으로 다시 조정이 재개된다(재연결 후 목표값을 다시 세팅할 필요 없음).

## 테스트

- `SafeConfigOk((int,int,int)?)`은 순수 함수이므로 그대로 유닛테스트(정상/OperatingType만 틀림/StopMv만 틀림/ManualReset만 틀림/null 등).
- `CheckMismatchAlarm`은 지금 예시 코드처럼 `DateTime.Now`와 `MeasurementRepository.InsertAlarm`/`AppState.Instance`를 직접 건드리면 테스트하기 어렵다 - "30초 넘게 불일치가 지속됐는가"라는 순수 판단만 별도 함수로 분리한다: `static bool ShouldRaiseAlarm(DateTime? since, DateTime now, bool alarmRaised, TimeSpan threshold)`. 이 함수만 유닛테스트하고(시각을 인자로 주입하므로 실제 시간 대기 없이 테스트 가능), 알람 기록/상태 텍스트 갱신 같은 부수효과는 `CheckMismatchAlarm`(테스트 대상 아님, 하드웨어 클래스 내부)이 그대로 호출한다.
- `WaitUntilAppliedAsync`는 순수 로직(캐시 비교 + 취소)이므로 페이크 `isApplied` 델리게이트로 테스트 가능(예: 처음엔 false를 반환하다가 N번째 호출부터 true를 반환하는 델리게이트로 "결국 반환한다"를 확인, 취소 토큰을 미리 취소해두고 `OperationCanceledException`이 나는지 확인).
- 실제 RS-485 쓰기/읽기(`TryWrite*`, `Poll()` 전체)는 기존과 동일하게 하드웨어 의존이라 유닛테스트 대상이 아니다 - 빌드 확인 + 실기 체크리스트로 검증한다.

## 범위 밖 (Out of scope)

- `RunZoneAutoTuneAsync`(PID 구간 오토튜닝)를 이 조정 구조로 옮기는 것은 이번에 하지 않는다.
- 펌프에 읽기 레지스터를 새로 추가하는 것(DM420PR 프로토콜이 지원하는지 여부 확인 포함)은 이번 범위 밖이다 - 지금은 로컬 캐시(마지막 전송 성공값) 기준으로만 비교한다.
- 알람을 작업 일시정지로 연결하는 것(sw.md의 "알람 발생시 일시정지" 정책과의 통합)은 이번 범위 밖이다 - 이번 알람은 DB 로그 + 상태 텍스트 표시만 한다.
