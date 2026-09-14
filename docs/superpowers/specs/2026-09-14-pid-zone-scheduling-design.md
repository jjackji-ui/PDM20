# 구간별 PID 자동전환 (Zone-based PID Scheduling) 설계

- 작성일: 2026-09-14
- 배경: TM-22CB 온도컨트롤러는 SV0~SV3(다단 설정값) 프리셋과 무관하게 CH1 전체에 PID(비례대/적분시간/미분시간) 1세트만 갖고 있다. 사용자가 50도로 제어할 때 실제 온도가 48~52도로 흔들리는 것을 확인했고, 원인은 현재 적분시간(I)=0초/미분시간(D)=0초(순수 비례 제어)에 Manual Reset=0%로 강제되어 있어 SV 부근에서 출력이 꺼졌다 식었다 다시 가열되는 헌팅이 구조적으로 발생하기 때문이다. 오토튜닝을 한 번 돌려도 그 온도 근처에서만 최적화된 값이 30~80도 전 구간에 그대로 적용되는 한계가 있어, 레시피 블록의 목표온도(30~80도 범위, 1~10블록)에 맞춰 PID 값을 자동으로 골라 쓰는 기능을 추가한다.

## 목표

- 30~80도 작업범위를 3구간으로 나누고, 구간마다 별도로 오토튜닝한 PID(P/I/D) 값을 저장한다.
- 목표온도가 바뀔 때마다(레시피 블록 시작, DT 화면 수동 설정, 안전정지 시 30도 복귀 등 `SetTemp`가 호출되는 모든 경로) 해당 구간의 PID를 장치에 먼저 쓰고 SV를 쓴다.
- 튜닝되지 않은 구간에는 절대 PID 값을 쓰지 않는다(기존 장치값 유지).

## 데이터 모델 / 저장

`PDM10.App/IO/PidZonesFile.cs` 신규 (hwconfig.txt/info.pcs와 동일한 "값 ; 설명" 라인 포맷).

```
30 ; 구간 하한(고정)
48 ; 구간1-2 경계 (B1)
65 ; 구간2-3 경계 (B2)
80 ; 구간 상한(고정)
0 ; 구간1 튜닝완료(0/1)
10.0 ; 구간1 비례대
0 ; 구간1 적분시간(초)
0 ; 구간1 미분시간(초)
0 ; 구간2 튜닝완료(0/1)
10.0 ; 구간2 비례대
0 ; 구간2 적분시간(초)
0 ; 구간2 미분시간(초)
0 ; 구간3 튜닝완료(0/1)
10.0 ; 구간3 비례대
0 ; 구간3 적분시간(초)
0 ; 구간3 미분시간(초)
```

저장 경로: `D:\System\pidzones.txt` (`FilePaths.PidZonesPath` 추가, `FilePaths.RootDir` 하위 - hwconfig.txt와 동일한 위치).

C# 모델:

```csharp
public class PidZoneData
{
    public double LowerC { get; set; }   // 구간 하한
    public double UpperC { get; set; }   // 구간 상한
    public bool IsTuned { get; set; }
    public double ProportionalBand { get; set; } = 10.0;
    public int IntegralTimeSec { get; set; }
    public int DerivationTimeSec { get; set; }
    public double RepresentativeC => (LowerC + UpperC) / 2.0; // 오토튜닝 시 사용할 대표온도
}

public class PidZonesConfig
{
    public double BoundaryB1 { get; set; } = 48;
    public double BoundaryB2 { get; set; } = 65;
    public PidZoneData[] Zones { get; } = new PidZoneData[3]; // Load 시 BoundaryB1/B2로부터 LowerC/UpperC 계산해 채움
}
```

경계값(B1, B2)은 화면에서 수정 가능하되 `30 < B1 < B2 < 80` 을 저장 시 검증한다(위반 시 저장 거부 + 안내 메시지).

## 오토튜닝 실행 플로우

`HardwareCommunicationService`에 추가:

```csharp
public async Task<bool> RunZoneAutoTuneAsync(int zoneIndex, PidZonesConfig cfg, IProgress<string>? progress, CancellationToken ct)
```

동작:
1. `SetTemp(zone.RepresentativeC)` (구간 PID 전환 로직을 타지 않고 SV만 직접 쓰는 내부 경로 사용 - 튜닝 대상 구간 자체이므로 아직 값이 없거나 이전 값일 수 있음), `TempRun()`.
2. `REG_AUTO_TUNING_EXECUTE`(0x00C8)에 1 기록.
3. 1000ms 간격으로 같은 레지스터를 읽어 폴링. 최초 1이 확인된 이후 다시 0으로 돌아오면 완료로 판단.
4. 타임아웃(60분 - sw.md 공통 타임아웃 관례와 동일)이 지나면 실패 처리, 사용자에게 알리고 AUTO_TUNING_EXECUTE=0을 직접 써서 취소.
5. 도중 `ct` 취소(사용자가 "취소" 버튼) 시에도 AUTO_TUNING_EXECUTE=0을 써서 장치 튜닝을 중단시킨 뒤 반환.
6. 완료 시 `REG_HEATING_PROPORTIONAL_BAND`(0x00C9)/`REG_HEATING_INTEGRAL_TIME`(0x00CB)/`REG_HEATING_DERIVATION_TIME`(0x00CD)를 읽어 해당 구간에 저장하고 `IsTuned=true`로 표시, `PidZonesFile.Save`로 즉시 저장.
7. 성공/실패와 무관하게 종료 시 `TempStop()`은 호출하지 않는다(다른 SetTemp/TempRun 흐름과 마찬가지로 이후 정상 동작 유지 - 사용자가 이어서 확인할 수 있게 RUN 상태 유지).

## 런타임 구간 적용 로직

`HardwareCommunicationService`에 `_lastAppliedZoneIndex`(초기값 -1) 필드 추가. 기존 `SetTemp(double tempC)`를 다음과 같이 바꾼다:

```csharp
public void SetTemp(double tempC)
{
    if (!IsRs485Connected) return;
    ApplyPidZoneIfNeeded(tempC);
    try { _tm22cb.SetTemp(tempC); _rs485ConsecutiveFailures = 0; }
    catch { OnRs485PollFailure(); }
}

private void ApplyPidZoneIfNeeded(double tempC)
{
    var cfg = _pidZones; // App 시작 시 PidZonesFile.Load로 로드해 보관
    int idx = cfg.ResolveZoneIndex(tempC); // 0/1/2, Math.Clamp(tempC,30,80) 기준
    if (idx == _lastAppliedZoneIndex) return;
    var zone = cfg.Zones[idx];
    if (!zone.IsTuned) return; // 튜닝 안 된 구간이면 장치값 그대로 유지 - 아무것도 안 씀

    try
    {
        WritePidRegistersWithResend(zone); // 기존 SetTemp/EnsureSafeOutputConfig처럼 짧은 간격 재전송으로 유실 확률 낮춤
        _lastAppliedZoneIndex = idx;
        _rs485ConsecutiveFailures = 0;
    }
    catch { OnRs485PollFailure(); } // 실패해도 _lastAppliedZoneIndex를 갱신하지 않아 다음 SetTemp 때 재시도됨
}
```

이 한 곳만 고치면 레시피 블록 실행(WorkEngine), DT 화면 수동 온도 설정, `ApplySafetyStop`/`PrepareForShutdown`의 `SetTemp(30)` 등 `SetTemp`를 호출하는 모든 경로에 자동 적용된다(개별 호출부 수정 불필요).

## UI (DT 화면, 고급 잠금해제 영역)

기존 `btn_dtTm22cbParams`/`Tm22cbParamsVisible` 팝업과 동일한 패턴으로 추가:

- `btn_dtPidZones` 버튼(고급 잠금 상태에서만 활성) + `PidZonesVisible` 오버레이 팝업.
- 팝업 내용: 구간 3행 표
  - 경계 입력란(B1, B2) + 저장 버튼(유효성 검증 포함)
  - 각 행: 온도범위(자동계산 표시) / 튜닝완료 여부(✓ 또는 "미실행") / P·I·D 값 표시 / "이 구간 튜닝 실행" 버튼
  - 튜닝 중인 구간은 진행 상태 텍스트("튜닝 중... N분 경과") + "취소" 버튼으로 교체 표시

## 안전장치 / 인터락

- `AppState.IsPidTuningInProgress` 추가. 오토튜닝 실행 중 true.
- `MainViewModel.OnStartAsync` 최상단, 기존 `IsDtSaving` 체크와 같은 자리에 `IsPidTuningInProgress` 체크 추가 → true면 "PID 구간 튜닝이 진행 중입니다. 완료 후 다시 시도하세요." 메시지 후 중단.
- 반대 방향: `AppState.IsMainWorking`(Work Start 진행 중)이 true면 구간 튜닝 버튼 자체를 비활성화(CanExecute).
- 이렇게 튜닝과 레시피 작업이 서로 겹치지 않게 막는다.

## 에러 처리

- RS-485 순간 오류: 기존 코드 전반의 패턴(짧은 간격 재전송 1회 + `OnRs485PollFailure`)을 그대로 따른다. 새 로직을 위한 별도 예외 처리 체계를 만들지 않는다.
- 오토튜닝 타임아웃/취소: 위 "오토튜닝 실행 플로우" 4~5번 참고. 실패해도 해당 구간은 `IsTuned=false`로 유지되어 다음 SetTemp 때 PID를 덮어쓰지 않는다(안전 기본값 유지).
- 구간 경계 유효성(`30 < B1 < B2 < 80`): 저장 시점에 막고, 위반 시 경계값 수정 UI만 닫지 않고 메시지만 표시.

## 범위 밖(Out of scope)

- 구간 개수를 3개보다 늘리거나 사용자가 자유롭게 추가/삭제하는 기능은 이번 설계에 포함하지 않는다(향후 요청 시 별도 설계).
- 오토튜닝 대표온도를 구간 중간값이 아닌 별도 입력값으로 바꾸는 기능도 이번 범위에 포함하지 않는다.
- Cooling측 PID(Heating_Cooling 미사용 - Operating Type이 항상 Heating으로 강제됨)는 대상이 아니다.
