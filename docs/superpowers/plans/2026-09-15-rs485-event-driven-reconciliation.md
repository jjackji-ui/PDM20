# RS-485 이벤트 기반 조정(Reconciliation) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** TM-22CB(SV/RUN·STOP/안전설정)와 DM420PR(펌프)에 대해, 흩어진 5곳의 "쓰기 후 자체 재확인(타임아웃 없는 while(true))" 패턴을 없애고, `HardwareCommunicationService.Poll()` 한 곳에서 목표값과 폴링 캐시값을 비교해 조정하는 구조로 바꾼다. 목표: 오늘 실제로 발생한 "설정 반영 안 돼서 앱이 영원히 멈춤" 문제가 구조적으로 재발할 수 없게 한다.

**Architecture:** `SetTemp`/`TempRun`/`TempStop`/`SetPump`/`PumpStop`는 시그니처를 유지한 채 "목표값 세팅 + 1회 시도"로 바뀌고, `Poll()`이 500ms마다 캐시된 실제값과 비교해 다르면 재전송한다(배경 스레드에서, 락으로 보호). 통신을 직접 하던 5곳의 대기 루프는 캐시값만 확인하는 가벼운 `WaitUntilAppliedAsync` 헬퍼로 교체하고, 앱 시작 시퀀스는 아예 대기하지 않고 바로 다음 단계로 진행한다.

**Tech Stack:** C# / .NET 10 (net10.0-windows) / WPF / NModbus(RS-485)

## Global Constraints

- 이 프로젝트는 git 저장소다(branch `feature/pid-zone-scheduling`) - 태스크마다 정상적으로 커밋한다.
- 스펙 문서: `docs/superpowers/specs/2026-09-15-rs485-event-driven-reconciliation-design.md` (모든 태스크가 이 문서의 요구사항을 구현한다).
- 안전설정(Operating Type/Stop MV/Manual Reset)은 RUN/STOP과 무관하게 매 Poll() 틱마다 무조건 확인·교정한다(SV처럼 "때에 따라 달라지는 목표값"이 아니라 "항상 그래야 하는 고정값").
- 조정(비교 후 재전송)의 실제 하드웨어 쓰기는 반드시 `Poll()`의 기존 `Task.Run`(백그라운드 스레드) 안에서 일어나야 한다 - UI 스레드(`await` 이후)에서 하면 Poll()이 이미 한 번 고친 "통신으로 UI가 멈추는" 문제가 재발한다.
- 목표값(`_desired*`)/실제값 캐시(`_actual*`)/펌프 마지막 전송값(`_lastSentPump`)은 전용 락 `_reconcileGate` 하나로 보호한다(필드 단위 volatile/Interlocked 대신 단순한 락 하나).
- 불일치가 30초(`MismatchAlarmThreshold`) 넘게 지속되면 `MeasurementRepository.InsertAlarm(null, "CONFIG_MISMATCH", ...)`으로 알람을 한 번만 기록하고 `AppState.Instance.StatusText`를 갱신한다 - 모달 팝업은 띄우지 않고, 재시도는 멈추지 않는다.
- 펌프(DM420PR)는 장치에서 값을 읽어올 방법이 없다 - "마지막으로 예외 없이 전송 성공한 값"(`_lastSentPump`)을 실제값으로 간주한다.
- `App.xaml.cs` 시작 시퀀스는 RS-485 연결(포트 열기+프로브)까지만 확인하고, SV/RUN-STOP/안전설정이 실제로 반영되기를 기다리지 않는다 - 목표값만 세팅하고 곧장 다음 단계로 진행한다.
- `HardwareCommunicationService.RunZoneAutoTuneAsync`(PID 구간 오토튜닝)는 이번 범위 밖이다 - 건드리지 않는다.

---

## Task 1: Tm22cbClient - 안전설정 원시값 읽기 메서드 추가

**Files:**
- Modify: `PDM10.App/Hardware/Tm22cbClient.cs`

**Interfaces:**
- Produces: `Tm22cbClient.ReadSafeOutputConfig() : (int OperatingType, int StopMv, int ManualReset)` - Task 3(HardwareCommunicationService의 Poll() 확장)이 이 메서드를 호출한다.
- 기존 `IsSafeOutputConfigOk()`/`ReadCurrentSv()`/`ReadRunStop()`은 그대로 둔다(`RunZoneAutoTuneAsync`가 여전히 사용 중이므로 삭제하지 않는다).

하드웨어 I/O라 유닛테스트 불가 - 빌드 확인으로 검증.

- [ ] **Step 1: 메서드 추가**

`PDM10.App/Hardware/Tm22cbClient.cs`에서 `IsSafeOutputConfigOk()` 메서드(106~112행) 바로 다음에 추가:

```csharp
    // 사용자 요청(RS-485 이벤트 기반 재설계) : Poll()이 500ms마다 이 3개 레지스터를 읽어 캐시해두고
    // 목표(항상 Heating/0/0)와 비교한다. IsSafeOutputConfigOk()는 그 비교까지 한 번에 하는 bool을
    // 돌려주지만(RunZoneAutoTuneAsync가 여전히 사용), Poll() 쪽은 3개 실제값을 그대로 캐시해뒀다가
    // HardwareCommunicationService.IsSafeConfigApplied()에서 비교하므로 원시값 자체가 필요하다.
    public (int OperatingType, int StopMv, int ManualReset) ReadSafeOutputConfig()
    {
        var opType = bus.ReadHoldingRegisters(TM2_22CB.UnitAddress, TM2_22CB.CH1.REG_OPERATING_TYPE, 1)[0];
        var stopMv = bus.ReadHoldingRegisters(TM2_22CB.UnitAddress, TM2_22CB.CH1.REG_STOP_MV, 1)[0];
        var manualReset = bus.ReadHoldingRegisters(TM2_22CB.UnitAddress, TM2_22CB.CH1.REG_MANUAL_RESET, 1)[0];
        return (opType, stopMv, manualReset);
    }
```

- [ ] **Step 2: 빌드 확인**

Run: `dotnet build PDM10.slnx`
Expected: `오류 0개`.

- [ ] **Step 3: 커밋**

```bash
git add PDM10.App/Hardware/Tm22cbClient.cs
git commit -m "Add Tm22cbClient.ReadSafeOutputConfig for Poll()-based reconciliation"
```

---

## Task 2: HardwareCommunicationService - 조정 상태/락 + Poll() 확장(센싱) + 순수 로직 테스트

**Files:**
- Modify: `PDM10.App/Services/HardwareCommunicationService.cs`
- Test: `PDM10.App.Tests/HardwareReconciliationTests.cs`

**Interfaces:**
- Consumes: `Tm22cbClient.ReadSafeOutputConfig()`(Task 1)
- Produces: `HardwareCommunicationService`의 private 필드 `_reconcileGate`/`_desiredSv`/`_desiredRunStop`/`_desiredPump`/`_actualSv`/`_actualRunStopRaw`/`_actualSafeConfig`/`_lastSentPump`/미스매치 추적 필드들, `private static bool SafeConfigOk((int,int,int)? c)`, `private static bool ShouldRaiseAlarm(DateTime? since, DateTime now, bool alarmRaised, TimeSpan threshold)`. 이 필드/메서드들은 이번 태스크에서는 아직 아무도 값을 채우지 않는(=`_desired*`가 항상 null인) 상태로 남는다 - Task 3이 공개 API를 바꿔 `_desired*`를 실제로 채우기 시작한다. 이번 태스크만으로는 동작이 바뀌지 않는다(안전한 중간 상태).

**주의: `SafeConfigOk`/`ShouldRaiseAlarm`은 순수 함수라 유닛테스트 대상이다. `ReconcileDesiredState`/`Poll()` 본체는 하드웨어 I/O라 테스트 대상이 아니다.**

- [ ] **Step 1: 실패하는 테스트 작성**

`PDM10.App.Tests/HardwareReconciliationTests.cs` 새로 생성:

```csharp
using PDM10.App.Services;
using Xunit;

namespace PDM10.App.Tests;

public class HardwareReconciliationTests
{
    [Theory]
    [InlineData(0, 0, 0, true)]     // Heating/0/0 - 정상
    [InlineData(1, 0, 0, false)]    // Operating Type만 틀림(Cooling)
    [InlineData(0, 5, 0, false)]    // Stop MV만 틀림
    [InlineData(0, 0, 50, false)]   // Manual Reset만 틀림
    public void SafeConfigOk_ChecksAllThreeFields(int opType, int stopMv, int manualReset, bool expected)
    {
        Assert.Equal(expected, HardwareCommunicationServiceTestHooks.SafeConfigOk((opType, stopMv, manualReset)));
    }

    [Fact]
    public void SafeConfigOk_NullIsNotOk()
    {
        Assert.False(HardwareCommunicationServiceTestHooks.SafeConfigOk(null));
    }

    [Fact]
    public void ShouldRaiseAlarm_FalseBeforeThreshold()
    {
        var since = new DateTime(2026, 1, 1, 0, 0, 0);
        var now = since.AddSeconds(29);
        Assert.False(HardwareCommunicationServiceTestHooks.ShouldRaiseAlarm(since, now, alarmRaised: false, TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public void ShouldRaiseAlarm_TrueAfterThreshold()
    {
        var since = new DateTime(2026, 1, 1, 0, 0, 0);
        var now = since.AddSeconds(31);
        Assert.True(HardwareCommunicationServiceTestHooks.ShouldRaiseAlarm(since, now, alarmRaised: false, TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public void ShouldRaiseAlarm_FalseIfAlreadyRaised()
    {
        var since = new DateTime(2026, 1, 1, 0, 0, 0);
        var now = since.AddSeconds(60);
        Assert.False(HardwareCommunicationServiceTestHooks.ShouldRaiseAlarm(since, now, alarmRaised: true, TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public void ShouldRaiseAlarm_FalseIfSinceIsNull()
    {
        Assert.False(HardwareCommunicationServiceTestHooks.ShouldRaiseAlarm(null, DateTime.Now, alarmRaised: false, TimeSpan.FromSeconds(30)));
    }
}
```

- [ ] **Step 2: 테스트 실행해서 실패 확인**

Run: `dotnet test PDM10.App.Tests/PDM10.App.Tests.csproj`
Expected: `HardwareCommunicationServiceTestHooks` 타입이 없어 컴파일 실패.

- [ ] **Step 3: 필드 추가**

`PDM10.App/Services/HardwareCommunicationService.cs`에서 `_zoneAutoTuneCts` 필드 선언(39행) 바로 아래에 추가:

```csharp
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
```

- [ ] **Step 4: 테스트 프로젝트에서 internal 멤버 접근 허용**

`PDM10.App/PDM10.App.csproj`를 열어 `<ItemGroup>` 태그 안(맨 마지막 `</ItemGroup>` 다음, `</Project>` 앞)에 추가:

```xml
  <ItemGroup>
    <InternalsVisibleTo Include="PDM10.App.Tests" />
  </ItemGroup>
```

`PDM10.App.Tests/HardwareReconciliationTests.cs`가 참조하는 `HardwareCommunicationServiceTestHooks`를 같은 테스트 파일 안(클래스 밖, namespace 안)에 추가한다 - `internal static` 멤버를 테스트가 짧게 부를 수 있도록 감싸는 어댑터:

```csharp
internal static class HardwareCommunicationServiceTestHooks
{
    public static bool SafeConfigOk((int OperatingType, int StopMv, int ManualReset)? c) =>
        PDM10.App.Services.HardwareCommunicationService.SafeConfigOk(c);

    public static bool ShouldRaiseAlarm(DateTime? since, DateTime now, bool alarmRaised, TimeSpan threshold) =>
        PDM10.App.Services.HardwareCommunicationService.ShouldRaiseAlarm(since, now, alarmRaised, threshold);
}
```

- [ ] **Step 5: 테스트 실행해서 통과 확인**

Run: `dotnet test PDM10.App.Tests/PDM10.App.Tests.csproj`
Expected: `Passed!` - 새 9개 테스트(4 Theory + 5 Fact) 모두 통과, 기존 19개도 그대로 통과(총 28개).

- [ ] **Step 6: `Poll()`에 안전설정 읽기 + 캐시 갱신 추가**

`PDM10.App/Services/HardwareCommunicationService.cs`의 `Poll()` 메서드를 연다. 기존 변수 선언부(236~246행 부근, `Exception? deviceSvEx = null;` 다음 줄)에 추가:

```csharp
            Exception? deviceSvEx = null;
            (int OperatingType, int StopMv, int ManualReset)? safeConfigRaw = null;
            Exception? safeConfigEx = null;
```

같은 메서드의 `try { deviceSv = _tm22cb.ReadCurrentSv(); } ... catch (Exception ex) { deviceSvEx = ex; }` 블록(275~276행) 바로 다음에 추가:

```csharp
                    try { safeConfigRaw = _tm22cb.ReadSafeOutputConfig(); }
                    catch (Exception ex) { safeConfigEx = ex; }
```

`if (pollRs485) { ... }` 블록(317~342행) 안, 기존 `if (deviceSvEx == null && deviceSv is { } sv) { AppState.Instance.DeviceSv = sv; anySuccess = true; }` 줄(338행) 바로 다음에 추가:

```csharp
                if (deviceSvEx == null && deviceSv is { } sv) { AppState.Instance.DeviceSv = sv; anySuccess = true; }
                if (safeConfigEx == null && safeConfigRaw is { } sc) anySuccess = true;

                lock (_reconcileGate)
                {
                    if (heatingOnRawEx == null) _actualRunStopRaw = null; // Step 3(Task 3)에서 heatingOnRaw를 읽는 코드와 함께 채워진다 - 지금은 자리만 잡아둔다.
                    if (deviceSvEx == null) _actualSv = deviceSv;
                    if (safeConfigEx == null) _actualSafeConfig = safeConfigRaw;
                }
```

**주의:** `heatingOnRaw`(RunStop 원시값)는 이번 태스크에서는 아직 읽지 않는다 - 기존 `heatingOn`(bool, `ReadRunStop() == VAL_RUN`)만 읽고 있어 원시 int가 없다. Task 3에서 `heatingOn` 읽기를 원시값도 같이 가져오도록 바꾸고 `_actualRunStopRaw`를 실제로 채운다. 지금은 컴파일만 되면 된다(`_actualRunStopRaw`가 항상 null이어도 안전 - 이번 태스크는 아직 아무도 참조하지 않는 상태).

- [ ] **Step 7: 빌드 + 테스트 확인**

Run: `dotnet build PDM10.slnx && dotnet test PDM10.App.Tests/PDM10.App.Tests.csproj`
Expected: `오류 0개`, `Passed!`(28/28).

- [ ] **Step 8: 커밋**

```bash
git add PDM10.App/Services/HardwareCommunicationService.cs PDM10.App/PDM10.App.csproj PDM10.App.Tests/HardwareReconciliationTests.cs
git commit -m "Add reconciliation state/lock and safe-config polling to HardwareCommunicationService"
```

---

## Task 3: HardwareCommunicationService - 조정 쓰기(백그라운드) + 공개 API 교체 + 대기 헬퍼

**Files:**
- Modify: `PDM10.App/Services/HardwareCommunicationService.cs`
- Test: `PDM10.App.Tests/HardwareReconciliationTests.cs`(Task 2에서 생성한 파일에 추가)

**Interfaces:**
- Consumes: Task 2의 필드/`SafeConfigOk`/`ShouldRaiseAlarm`
- Produces: 수정된 `SetTemp(double)`/`TempRun()`/`TempStop()`/`SetPump(double,bool)`/`PumpStop()`(시그니처 동일, 동작 변경), `IsSvApplied(int):bool`/`IsRunStopApplied(int):bool`/`IsSafeConfigApplied():bool`/`IsPumpApplied():bool`/`WaitUntilAppliedAsync(Func<bool>, CancellationToken):Task` - Task 4/5/6이 이 5개를 호출한다. `TryReadCurrentSv`/`TryVerifySafeOutputConfig`/`TryReadCurrentRunStop`는 삭제.

하드웨어 I/O라 유닛테스트 불가 - 빌드 확인 + Task 7 실기 체크리스트로 검증.

- [ ] **Step 1: `Poll()`의 RunStop 읽기를 원시값도 같이 가져오도록 변경**

기존:
```csharp
                    try { heatingOn = _tm22cb.ReadRunStop() == TM2_22CB.VAL_RUN; }
                    catch (Exception ex) { heatingOnEx = ex; }
```
다음으로 교체:
```csharp
                    try { heatingOnRaw = _tm22cb.ReadRunStop(); heatingOn = heatingOnRaw == TM2_22CB.VAL_RUN; }
                    catch (Exception ex) { heatingOnEx = ex; }
```

이 블록 위쪽 변수 선언에 `int? heatingOnRaw = null;`을 `bool? heatingOn = null;` 선언 바로 옆에 추가한다(기존 `bool? heatingOn = null;` 줄 다음 줄에 `int? heatingOnRaw = null;` 추가).

Task 2의 Step 6에서 만든 자리표시 줄을 실제로 채운다:
```csharp
                    if (heatingOnRawEx == null) _actualRunStopRaw = null; // Step 3(Task 3)에서 heatingOnRaw를 읽는 코드와 함께 채워진다 - 지금은 자리만 잡아둔다.
```
위 줄을 다음으로 교체:
```csharp
                    if (heatingOnEx == null) _actualRunStopRaw = heatingOnRaw;
```
(RunStop은 `heatingOnEx` 하나로 성공/실패를 이미 판단하고 있으므로 별도 `heatingOnRawEx`를 새로 만들지 않고 기존 `heatingOnEx`를 재사용한다.)

- [ ] **Step 2: `Poll()`의 `Task.Run` 블록 안(백그라운드 스레드)에 조정 쓰기 추가**

`Poll()`의 `await Task.Run(() => { ... });` 블록 맨 끝(`}` 바로 앞, ARIO/RS-485 읽기 코드 다음)에 추가:

```csharp
                if (pollRs485)
                {
                    int? desiredSv; int? desiredRunStop; (double MlPerMin, bool IsWet, bool Run)? desiredPump;
                    lock (_reconcileGate) { desiredSv = _desiredSv; desiredRunStop = _desiredRunStop; desiredPump = _desiredPump; }

                    if (desiredSv is { } dsv && deviceSvEx == null && deviceSv != dsv) TryWriteSv(dsv);
                    if (desiredRunStop is { } drs && heatingOnEx == null && heatingOnRaw != drs) TryWriteRunStop(drs);
                    if (safeConfigEx == null && !SafeConfigOk(safeConfigRaw)) TryWriteSafeConfig();
                    if (desiredPump is { } dp && _lastSentPump != dp) TryWritePump(dp);
                }
```

(이 블록은 `Task.Run(() => { ... })`의 델리게이트 안, 즉 백그라운드 스레드에서 실행된다 - UI 스레드로 돌아오기 전이다. `pollRs485`는 이 메서드 상단에서 이미 선언된 기존 변수를 그대로 쓴다.)

- [ ] **Step 3: UI 스레드 쪽(`await` 이후)에 알람 판단 추가**

`Poll()`에서 `if (anySuccess) _rs485ConsecutiveFailures = 0; else OnRs485PollFailure();` 줄(340~341행) 바로 다음에 추가:

```csharp
                UpdateMismatchAlarms();
```

같은 파일에 `Poll()` 메서드가 끝나는 지점(`OnArioPollFailure()` 메서드 시작 전) 앞에 새 메서드 추가:

```csharp
    // 사용자 요청(RS-485 이벤트 기반 재설계) : UI 스레드에서(통신 없이, 가볍게) 각 필드의 불일치
    // 지속시간을 확인하고, 30초 넘게 지속됐으면 알람을 한 번만 기록한다. 해소되면 다음 tick에 자동으로
    // 리셋되어(mismatch=false) 다음에 또 오래 불일치하면 다시 알람이 뜰 수 있다.
    private void UpdateMismatchAlarms()
    {
        lock (_reconcileGate)
        {
            CheckMismatchAlarm(ref _svMismatchSince, ref _svAlarmRaised,
                _desiredSv is { } d1 && _actualSv != d1, "온도 설정값(SV)");
            CheckMismatchAlarm(ref _runStopMismatchSince, ref _runStopAlarmRaised,
                _desiredRunStop is { } d2 && _actualRunStopRaw != d2, "RUN/STOP");
            CheckMismatchAlarm(ref _safeConfigMismatchSince, ref _safeConfigAlarmRaised,
                !SafeConfigOk(_actualSafeConfig), "안전설정(Operating Type/Stop MV/Manual Reset)");
            CheckMismatchAlarm(ref _pumpMismatchSince, ref _pumpAlarmRaised,
                _desiredPump is { } d3 && _lastSentPump != d3, "펌프");
        }
    }

    private void CheckMismatchAlarm(ref DateTime? since, ref bool alarmRaised, bool mismatched, string label)
    {
        if (!mismatched) { since = null; alarmRaised = false; return; }
        since ??= DateTime.Now;
        if (ShouldRaiseAlarm(since, DateTime.Now, alarmRaised, MismatchAlarmThreshold))
        {
            MeasurementRepository.InsertAlarm(null, "CONFIG_MISMATCH",
                $"{label}이(가) {MismatchAlarmThreshold.TotalSeconds:0}초 넘게 장치에 반영되지 않고 있습니다(계속 재시도 중).");
            AppState.Instance.StatusText = $"[알람] {label} 반영 지연 - 계속 재시도 중";
            alarmRaised = true;
        }
    }
```

- [ ] **Step 4: `SetTemp`/`TempRun`/`TempStop`/`SetPump`/`PumpStop` 교체**

기존(Task 1 전 기준 483~489행, 561~595행)을 찾아 다음으로 교체한다. 먼저 `SetTemp`:

```csharp
    public void SetTemp(double tempC)
    {
        if (!IsRs485Connected) return;
        int target = Math.Clamp((int)Math.Round(tempC), 30, 80);
        lock (_reconcileGate) { _desiredSv = target; }
        ApplyPidZoneIfNeeded(tempC);
        TryWriteSv(target);
    }

    private void TryWriteSv(int target)
    {
        try { _tm22cb.SetTemp(target); _rs485ConsecutiveFailures = 0; }
        catch { OnRs485PollFailure(); }
    }
```

`ApplyPidZoneIfNeeded` 메서드는 그 아래 그대로 둔다(변경 없음).

`TryReadCurrentSv`(514~519행)는 삭제한다.

`EnsureTempSafeOutputConfig`(524~529행)와 `TryVerifySafeOutputConfig`(532~537행)를 삭제하고 그 자리에:

```csharp
    private void TryWriteSafeConfig()
    {
        try { _tm22cb.EnsureSafeOutputConfig(); _rs485ConsecutiveFailures = 0; }
        catch { OnRs485PollFailure(); }
    }

    public bool IsSafeConfigApplied() { lock (_reconcileGate) return SafeConfigOk(_actualSafeConfig); }
```

`TempRun`/`TempStop`(561~573행)을 다음으로 교체:

```csharp
    public void TempRun() => SetDesiredRunStop(TM2_22CB.VAL_RUN);
    public void TempStop() => SetDesiredRunStop(TM2_22CB.VAL_STOP);

    private void SetDesiredRunStop(int target)
    {
        if (!IsRs485Connected) return;
        lock (_reconcileGate) { _desiredRunStop = target; }
        TryWriteRunStop(target);
    }

    private void TryWriteRunStop(int target)
    {
        try { if (target == TM2_22CB.VAL_RUN) _tm22cb.Run(); else _tm22cb.Stop(); _rs485ConsecutiveFailures = 0; }
        catch { OnRs485PollFailure(); }
    }

    public bool IsRunStopApplied(int targetRunStop) { lock (_reconcileGate) return _actualRunStopRaw == targetRunStop; }
```

`TryReadCurrentRunStop`(576~581행)는 삭제한다.

`SetPump`/`PumpStop`(583~595행)을 다음으로 교체:

```csharp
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
        (double MlPerMin, bool IsWet, bool Run) target;
        lock (_reconcileGate)
        {
            target = _desiredPump is { } p ? (p.MlPerMin, p.IsWet, false) : (0, false, false);
            _desiredPump = target;
        }
        TryWritePump(target);
    }

    private void TryWritePump((double MlPerMin, bool IsWet, bool Run) target)
    {
        try
        {
            if (target.Run) _dm420pr.SetSpeed(target.MlPerMin, target.IsWet); else _dm420pr.Stop();
            lock (_reconcileGate) { _lastSentPump = target; }
            _rs485ConsecutiveFailures = 0;
        }
        catch { OnRs485PollFailure(); }
    }

    public bool IsSvApplied(int targetSv) { lock (_reconcileGate) return _actualSv == targetSv; }
    public bool IsPumpApplied() { lock (_reconcileGate) return _lastSentPump == _desiredPump; }
```

**참고:** `TryWritePump`가 `_lastSentPump`를 갱신하므로, Task 2 Step 6에서 예정했던 "Poll()이 `_lastSentPump`를 갱신"하는 부분은 필요 없다 - 펌프는 읽기 레지스터가 없어 Poll()이 아니라 쓰기 성공 시점에 캐시가 갱신된다(스펙 문서의 의도와 일치).

- [ ] **Step 5: 대기 헬퍼 추가**

`PumpStop` 메서드(위에서 교체한) 바로 다음에 추가:

```csharp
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
```

- [ ] **Step 6: `WaitUntilAppliedAsync`용 실패하는 테스트 작성**

`WaitUntilAppliedAsync`는 통신을 직접 하지 않는 순수 로직(캐시 비교 + 취소)이므로 페이크 델리게이트로 테스트할 수 있다. `PDM10.App.Tests/HardwareReconciliationTests.cs`(Task 2에서 생성)에 추가:

```csharp
    [Fact]
    public async Task WaitUntilAppliedAsync_ReturnsOnceConditionBecomesTrue()
    {
        int calls = 0;
        bool IsApplied() => ++calls >= 3; // 1,2번째는 false, 3번째부터 true
        await HardwareCommunicationService.Instance.WaitUntilAppliedAsync(IsApplied, CancellationToken.None);
        Assert.True(calls >= 3);
    }

    [Fact]
    public async Task WaitUntilAppliedAsync_ThrowsWhenCancelled()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(
            () => HardwareCommunicationService.Instance.WaitUntilAppliedAsync(() => false, cts.Token));
    }
```

(`HardwareCommunicationService.Instance`를 그대로 쓴다 - `WaitUntilAppliedAsync`는 인스턴스의 다른 상태를 건드리지 않는 순수 대기 로직이라 싱글턴을 테스트에서 그대로 호출해도 안전하다.)

- [ ] **Step 7: 테스트 실행해서 실패 확인**

Run: `dotnet test PDM10.App.Tests/PDM10.App.Tests.csproj`
Expected: `WaitUntilAppliedAsync` 메서드가 아직 없어 컴파일 실패(Step 5에서 방금 추가했다면 이 시점엔 이미 성공할 수도 있다 - 그렇다면 이 Step은 건너뛰고 Step 8로 간다. TDD 순서상으로는 Step 5보다 Step 6을 먼저 쓰는 것이 맞지만, `WaitUntilAppliedAsync`는 이 태스크의 다른 변경들과 같은 파일 안에서 같이 다뤄지므로 순서가 뒤바뀌어도 실질적 차이는 없다).

- [ ] **Step 8: 빌드 + 테스트 확인**

Run: `dotnet build PDM10.slnx && dotnet test PDM10.App.Tests/PDM10.App.Tests.csproj`
Expected: `오류 0개`, `Passed!`(30/30 - Task 2까지 28개 + 이번 태스크 새 테스트 2개).

- [ ] **Step 9: 커밋**

```bash
git add PDM10.App/Services/HardwareCommunicationService.cs PDM10.App.Tests/HardwareReconciliationTests.cs
git commit -m "Replace write-then-verify loops with event-driven reconciliation in HardwareCommunicationService"
```

---

## Task 4: App.xaml.cs - 시작 시퀀스를 논블로킹으로 변경

**Files:**
- Modify: `PDM10.App/App.xaml.cs`

**Interfaces:**
- Consumes: `HardwareCommunicationService.SetTemp/TempStop/PumpStop`(Task 3, 동작만 바뀜 - 시그니처 동일)

- [ ] **Step 1: `while(true)` 대기 루프 제거**

`PDM10.App/App.xaml.cs`에서 다음 블록(현재 109~126행 부근)을 찾는다:

```csharp
        await Task.Run(() =>
        {
            var hw = HardwareCommunicationService.Instance;
            hw.SetTemp(30);
            while (hw.IsRs485Connected)
            {
                hw.EnsureTempSafeOutputConfig();
                Thread.Sleep(300);
                if (hw.TryVerifySafeOutputConfig(out bool ok) && ok) break;
            }
            while (hw.IsRs485Connected)
            {
                hw.TempStop();
                Thread.Sleep(300);
                if (hw.TryReadCurrentRunStop(out int rs) && rs == TM2_22CB.VAL_STOP) break;
            }
            hw.PumpStop();
        });
```

다음으로 교체(대기 없이 목표값만 세팅하고 바로 다음 단계로 진행):

```csharp
        // 사용자 요청(오늘 실사용 중 재확인) : 시작 화면은 값이 실제로 반영될 때까지 기다리지 않는다 -
        // SV=30/STOP/펌프 정지는 목표값만 세팅해서 이벤트를 걸어두고 곧장 다음 단계(메인 화면 표시)로
        // 넘어간다. 실제 반영은 이후 HardwareCommunicationService.Poll()이 백그라운드에서 계속
        // 조정한다(30초 넘게 안 맞으면 알람이 뜨지만, 그동안 화면은 막혀있지 않는다).
        var hw = HardwareCommunicationService.Instance;
        hw.SetTemp(30);
        hw.TempStop();
        hw.PumpStop();
```

이 블록은 더 이상 `await Task.Run(...)`으로 감쌀 필요가 없다(내부에서 대기가 없어져 순식간에 끝난다) - `await`와 `Task.Run` 자체를 제거한다. 위 교체된 코드가 원래 `await Task.Run(() => { ... });` 문장이 있던 그 자리를 대체한다.

**참고:** 이 블록 위쪽의 주석(103~108행, "사용자 보고 : 프로그램을 재시작했는데..." 등 기존 배경 설명)은 이제 더 이상 정확하지 않다(재시도 대기 로직이 사라졌으므로) - 위 새 주석으로 교체됐으니 기존 여러 줄 주석은 지우고 새 주석만 남긴다.

- [ ] **Step 2: 빌드 확인**

Run: `dotnet build PDM10.slnx`
Expected: `오류 0개`. (`Thread.Sleep`을 더 이상 안 쓰면 `using System.Threading;`가 이 파일의 다른 곳에서도 안 쓰이는지 확인 - 안 쓰이면 IDE가 경고할 수 있으나 컴파일 오류는 아니다. 실제로 지울 필요는 없다(다른 곳에서 여전히 필요할 수 있음, 굳이 확인 안 해도 빌드 오류로 드러난다).)

- [ ] **Step 3: 앱 실행해서 확인**

Run: `dotnet build PDM10.slnx` 후 `"./PDM10.App/bin/Debug/net10.0-windows/PDM10.App.exe"` 실행(또는 `dotnet run --project PDM10.App/PDM10.App.csproj`)
Expected: 로딩 화면이 "Initializing temperature/pump to safe state..."에서 더 이상 멈추지 않고 바로 다음 단계(100%, 연결 요약)로 넘어간다. RS-485가 실제로 연결되어 있다면 몇 초 안에 메인 화면이 뜬다.

- [ ] **Step 4: 커밋**

```bash
git add PDM10.App/App.xaml.cs
git commit -m "Make startup sequence non-blocking - fire desired-state events instead of waiting for confirmation"
```

---

## Task 5: WorkEngine.cs - 레시피 블록 시작 루프를 WaitUntilAppliedAsync로 교체

**Files:**
- Modify: `PDM10.App/Services/WorkEngine.cs`

**Interfaces:**
- Consumes: `HardwareCommunicationService.IsSafeConfigApplied()`/`IsRunStopApplied(int)`/`WaitUntilAppliedAsync(Func<bool>, CancellationToken)`(Task 3)

- [ ] **Step 1: 두 루프 교체**

`PDM10.App/Services/WorkEngine.cs`에서 다음 블록(현재 331~345행)을 찾는다:

```csharp
                while (true)
                {
                    hw.EnsureTempSafeOutputConfig();
                    await Task.Delay(300, ct);
                    if (hw.TryVerifySafeOutputConfig(out bool ok) && ok) break;
                }
                // 사용자 보고("Main에서 측정 시작했는데 온도가 안 오르고 DT Fan도 OFF로 남음") : TempRun도
                // 위와 같은 단발성 쓰기라 유실될 수 있다 - RUN 상태가 실제로 반영됐는지 다시 읽어 확인하고,
                // 반영될 때까지 재시도한다(DT 화면 OnToggleTempRun과 동일한 패턴).
                while (true)
                {
                    hw.TempRun();
                    await Task.Delay(800, ct);
                    if (hw.TryReadCurrentRunStop(out int runStopVal) && runStopVal == TM2_22CB.VAL_RUN) break;
                }
```

다음으로 교체:

```csharp
                // 사용자 요청(RS-485 이벤트 기반 재설계) : 안전설정/RUN 반영 확인은 더 이상 이 자리에서
                // 직접 통신하며 기다리지 않는다 - HardwareCommunicationService.Poll()이 백그라운드에서
                // 계속 조정하고, 여기서는 캐시값이 목표와 같아질 때까지 가볍게 기다리기만 한다.
                hw.TempRun(); // 목표(RUN)를 세팅 - 이미 위 hw.SetTemp(block.Temperature)로 SV도 세팅됨.
                await hw.WaitUntilAppliedAsync(() => hw.IsSafeConfigApplied(), ct);
                await hw.WaitUntilAppliedAsync(() => hw.IsRunStopApplied(TM2_22CB.VAL_RUN), ct);
```

- [ ] **Step 2: 빌드 확인**

Run: `dotnet build PDM10.slnx`
Expected: `오류 0개`.

- [ ] **Step 3: 커밋**

```bash
git add PDM10.App/Services/WorkEngine.cs
git commit -m "Replace WorkEngine block-start verify loops with WaitUntilAppliedAsync"
```

---

## Task 6: AppState.cs - CommitTempSvAsync / OnToggleTempRun을 WaitUntilAppliedAsync로 교체

**Files:**
- Modify: `PDM10.App/Services/AppState.cs`

**Interfaces:**
- Consumes: `HardwareCommunicationService.IsSvApplied(int)`/`IsSafeConfigApplied()`/`IsRunStopApplied(int)`/`WaitUntilAppliedAsync(Func<bool>, CancellationToken)`(Task 3)

- [ ] **Step 1: `CommitTempSvAsync` 교체**

`PDM10.App/Services/AppState.cs`에서 다음 메서드(현재 985~999행)를 찾는다:

```csharp
    private static void CommitTempSvAsync(int targetTemp)
    {
        int myGeneration = Interlocked.Increment(ref _tempCommitGeneration);
        Task.Run(() =>
        {
            var hw = HardwareCommunicationService.Instance;
            while (myGeneration == _tempCommitGeneration)
            {
                hw.SetTemp(targetTemp);
                Thread.Sleep(800); // 장치 반영/응답 대기.
                if (myGeneration != _tempCommitGeneration) return; // 그 사이 더 최신 요청이 들어옴 - 이 루프는 폐기.
                if (hw.TryReadCurrentSv(out int actualSv) && actualSv == targetTemp) return;
            }
        });
    }
```

다음으로 교체:

```csharp
    private static void CommitTempSvAsync(int targetTemp)
    {
        int myGeneration = Interlocked.Increment(ref _tempCommitGeneration);
        var hw = HardwareCommunicationService.Instance;
        hw.SetTemp(targetTemp); // 목표 세팅 + 1회 시도. 이후 반영은 Poll()이 백그라운드에서 조정.
        _ = Task.Run(async () =>
        {
            try
            {
                while (myGeneration == _tempCommitGeneration && !hw.IsSvApplied(targetTemp))
                    await Task.Delay(300);
            }
            catch { /* CommitTempSvAsync 자체는 취소 토큰이 없다 - Task.Delay가 예외를 던질 일은 없음(CancellationToken.None) */ }
        });
    }
```

- [ ] **Step 2: `OnToggleTempRun` 교체**

`PDM10.App/Services/AppState.cs`의 `OnToggleTempRun()` 메서드(1347행부터 시작)에서 RUN 진입 시 안전설정을 기다리는 while 루프와, 그 아래 RUN/STOP 반영을 기다리는 while 루프를 찾는다(1365~1382행 부근, `while (myGeneration == _tempRunCommitGeneration) { hw.EnsureTempSafeOutputConfig(); ... }`로 시작해서 `if (hw.TryReadCurrentRunStop(out int actual) && actual == targetVal) return;`로 끝나는 두 블록). 이 두 while 블록 전체를 다음으로 교체한다:

```csharp
            if (run)
            {
                // 사용자 보고 : 키패드로 SV를 바꿔도 장치에는 반영 안 되고 이전 값이 남아있는 사례 - ON을
                // 누르는 시점에 현재 SV를 한 번 더 재전송해 이 유실을 자연스럽게 복구한다.
                hw.SetTemp(SetTemp);
            }
            int targetVal = run ? TM2_22CB.VAL_RUN : TM2_22CB.VAL_STOP;
            if (run) hw.TempRun(); else hw.TempStop();
            try
            {
                if (run) await hw.WaitUntilAppliedAsync(() => hw.IsSafeConfigApplied(), CancellationToken.None);
                while (myGeneration == _tempRunCommitGeneration && !hw.IsRunStopApplied(targetVal))
                    await Task.Delay(300);
            }
            catch { /* 취소 토큰 없음(generation으로만 최신 요청 판단) - 예외는 나지 않는다 */ }
```

(원래 이 메서드는 `Task.Run(() => { ... 동기 코드 ... })`로 감싸져 있었다 - 위 코드는 `await`를 쓰므로, 이 블록을 감싸는 델리게이트를 `Task.Run(() => { ... })`에서 `Task.Run(async () => { ... })`로 바꿔야 한다. `OnToggleTempRun()` 메서드 전체를 열어 `Task.Run(() =>`로 시작하는 줄을 `Task.Run(async () =>`로, 그 델리게이트가 끝나는 `});`는 그대로 두되 안쪽에서 `await`가 쓰였으니 컴파일러가 `async`가 필요하다고 알려주면 그대로 따른다.)

- [ ] **Step 3: 빌드 확인**

Run: `dotnet build PDM10.slnx`
Expected: `오류 0개`. (`Task.Run(() => {...})` 델리게이트 안에서 `await`를 쓰면 컴파일 오류가 나므로, Step 2의 안내대로 `async () =>`로 바꿨는지 이 오류 메시지로 다시 확인할 수 있다.)

- [ ] **Step 4: 전체 테스트 스위트 재확인**

Run: `dotnet test PDM10.App.Tests/PDM10.App.Tests.csproj`
Expected: `Passed!`(28/28 - 이 태스크는 하드웨어 I/O라 새 테스트를 추가하지 않는다).

- [ ] **Step 5: 커밋**

```bash
git add PDM10.App/Services/AppState.cs
git commit -m "Replace CommitTempSvAsync/OnToggleTempRun verify loops with WaitUntilAppliedAsync"
```

---

## Task 7: 실기 통합 검증 체크리스트

**Files:** (코드 변경 없음)

실제 TM-22CB/DM420PR 하드웨어가 연결된 장비에서 수행한다.

- [ ] **Step 1: 시작 시퀀스가 더 이상 멈추지 않는지 확인**

앱을 실행한다.
Expected: 로딩 화면이 "Initializing temperature/pump to safe state..."에서 몇 초 이상 머물지 않고 바로 넘어가 메인 화면이 뜬다(오늘 겪은 무한 대기가 재현되지 않아야 한다).

- [ ] **Step 2: 안전설정이 실제로 안 맞는 경우(오늘 상황 재현) 알람 확인**

만약 TM-22CB의 통신쓰기(Comm Write)가 아직 DISABLE 상태라면(또는 의도적으로 그렇게 만들어), 앱은 여전히 정상적으로 뜨지만 30초 후 DT 화면이나 상태 표시줄에 "[알람] 안전설정(...) 반영 지연 - 계속 재시도 중" 문구가 나타나는지 확인한다. 통신쓰기를 ENABLE로 바꾸면 다음 폴링(500ms) 안에 알람 문구가 사라지고 정상 동작하는지 확인한다.

- [ ] **Step 3: DT 화면에서 온도 설정 확인**

DT 화면에서 온도 SV를 바꾸고 Enter. 키패드가 바로 닫히는지(더 이상 반영될 때까지 화면이 안 막히는지), 몇 초 안에 실제 장치 SV가 바뀌는지(통신 파라미터 진단 화면에서 확인 가능) 확인한다.

- [ ] **Step 4: DT 화면에서 Run/Stop 토글 확인**

Run 토글 On/Off를 눌러 실제 히터가 켜지고 꺼지는지, Fan 표시가 함께 바뀌는지 확인한다.

- [ ] **Step 5: 레시피 블록 시작 확인**

레시피로 Work Start를 눌러 블록이 시작될 때 온도가 정상적으로 세팅되고 RUN 상태가 되는지(Main 화면 그래프가 정상적으로 그려지기 시작하는지) 확인한다.

- [ ] **Step 6: 펌프 동작 확인**

DT 화면에서 펌프를 켜고 꺼서 실제로 동작/정지하는지 확인한다(펌프는 읽기 검증이 없으므로, 눈으로 실제 동작을 확인하는 것이 유일한 검증 방법이다).

- [ ] **Step 7: PID 구간 오토튜닝이 여전히 정상 동작하는지 확인**

이번 재설계 범위 밖이었던 `RunZoneAutoTuneAsync`(구간별 PID 자동전환, Poll()의 `ReadRunStop`/`ReadCurrentSv` 등 공유 메서드를 그대로 쓰고 있음)가 이번 변경으로 영향받지 않았는지, 구간 하나를 짧게 오토튜닝 실행해 정상 동작하는지 확인한다.
