# 구간별 PID 자동전환 (Zone-based PID Scheduling) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** TM-22CB 온도컨트롤러의 목표온도가 바뀔 때마다(레시피 블록 시작, DT 화면 수동 설정, 안전정지 시 30도 복귀 등) 30~80도를 3구간으로 나눠 각 구간에 맞게 오토튜닝된 PID(비례대/적분시간/미분시간)를 자동으로 골라 장치에 미리 써주는 기능을 구현한다.

**Architecture:** 순수 로직(구간 경계 계산, 파일 저장/파싱)은 새 xUnit 테스트 프로젝트로 유닛테스트하고, RS-485 하드웨어 I/O가 섞인 부분(오토튜닝 실행/폴링, PID 레지스터 쓰기, SetTemp 확장)은 기존 코드 전반의 검증 방식(dotnet build + 실기 동작 확인)을 그대로 따른다 - 이번 기능을 위해 `Rs485Bus`를 인터페이스로 추출해 모킹하는 리팩터링은 범위를 벗어난다. `HardwareCommunicationService.SetTemp` 한 곳만 확장해 모든 호출 경로(WorkEngine 레시피 블록, DT 화면 수동 설정, ApplySafetyStop/PrepareForShutdown)에 자동 적용되게 한다.

**Tech Stack:** C# / .NET 10 (net10.0-windows) / WPF / MVVM / NModbus(RS-485) / xUnit(신규 테스트 프로젝트)

## Global Constraints

- 이 프로젝트는 git 저장소가 아니다(`git init` 안 되어 있음) - 각 태스크의 "커밋" 단계는 생략한다. 대신 각 태스크 끝에 `dotnet build`로 빌드 확인을 한다.
- TM-22CB의 SV 클램프 범위는 `Tm22cbClient.SetTemp`가 이미 쓰는 30~80도를 그대로 구간 범위로 쓴다(agents.md 주석 "min=30, max=80" 기준 - CLAUDE.md의 25/85와 다르지만 기존 코드 동작을 바꾸는 것은 이번 범위 밖이다).
- 튜닝되지 않은 구간에는 절대 PID 값을 장치에 쓰지 않는다(검증 안 된 값 유입 방지) - 모든 관련 코드에서 이 불변식을 지킨다.
- PID 레지스터(비례대/적분시간/미분시간)는 장치 원시(raw) 정수값을 그대로 왕복 기록/재생만 한다 - `Tm22cbClient.ReadPresentTemp`의 기존 TODO 주석과 동일한 이유로 Dot(소수점) 스케일을 임의로 되돌리지 않는다.
- 기존 코드 스타일을 따른다: RS-485 단발성 쓰기는 실패 시 조용히 넘어가지 않고 `OnRs485PollFailure()`로 처리, 중요한 쓰기는 200ms 간격 재전송 1회.
- 스펙 문서: `docs/superpowers/specs/2026-09-14-pid-zone-scheduling-design.md` (모든 태스크가 이 문서의 요구사항을 구현한다).

---

## Task 1: 구간 데이터 파일 I/O + 테스트 프로젝트 스캐폴드

**Files:**
- Create: `PDM10.App.Tests/PDM10.App.Tests.csproj`
- Modify: `PDM10.slnx`
- Create: `PDM10.App/IO/PidZonesFile.cs`
- Modify: `PDM10.App/IO/FilePaths.cs`
- Test: `PDM10.App.Tests/PidZonesFileTests.cs`

**Interfaces:**
- Produces: `PDM10.App.IO.PidZoneEntryData { bool IsTuned; ushort ProportionalBandRaw; ushort IntegralTimeSec; ushort DerivationTimeSec; }`, `PDM10.App.IO.PidZonesData { double BoundaryB1; double BoundaryB2; PidZoneEntryData Zone1; PidZoneEntryData Zone2; PidZoneEntryData Zone3; }`, `PDM10.App.IO.PidZonesFile.Load(string path) : PidZonesData`, `PDM10.App.IO.PidZonesFile.Save(PidZonesData d, string path) : void`, `PDM10.App.IO.PidZonesFile.ValidateBoundaries(double b1, double b2, out string error) : bool`, `PDM10.App.IO.FilePaths.PidZonesPath : string`

- [ ] **Step 1: 테스트 프로젝트 생성**

`PDM10.App.Tests/PDM10.App.Tests.csproj` 파일을 만든다:

```xml
<Project Sdk="Microsoft.NET.Sdk">

  <PropertyGroup>
    <TargetFramework>net10.0-windows</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <IsPackable>false</IsPackable>
  </PropertyGroup>

  <ItemGroup>
    <PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.12.0" />
    <PackageReference Include="xunit" Version="2.9.2" />
    <PackageReference Include="xunit.runner.visualstudio" Version="2.8.2" />
  </ItemGroup>

  <ItemGroup>
    <ProjectReference Include="..\PDM10.App\PDM10.App.csproj" />
  </ItemGroup>

</Project>
```

`PDM10.slnx`를 열어 프로젝트를 추가한다(기존 내용은 그대로 두고 `<Project>` 한 줄만 추가):

```xml
<Solution>
  <Project Path="PDM10.App/PDM10.App.csproj" />
  <Project Path="PDM10.App.Tests/PDM10.App.Tests.csproj" />
</Solution>
```

- [ ] **Step 2: 테스트 프로젝트가 빌드/복원되는지 확인**

Run: `dotnet build PDM10.slnx`
Expected: 새 `PDM10.App.Tests` 프로젝트가 (테스트 파일이 아직 없어도) 성공적으로 복원/빌드됨. `오류 0개`.

- [ ] **Step 3: 실패하는 테스트 작성**

`PDM10.App.Tests/PidZonesFileTests.cs`:

```csharp
using PDM10.App.IO;
using Xunit;

namespace PDM10.App.Tests;

public class PidZonesFileTests
{
    [Fact]
    public void Load_MissingFile_CreatesDefaultsAndSavesFile()
    {
        var path = Path.Combine(Path.GetTempPath(), $"pidzones_{Guid.NewGuid():N}.txt");
        try
        {
            Assert.False(File.Exists(path));

            var data = PidZonesFile.Load(path);

            Assert.True(File.Exists(path));
            Assert.Equal(48, data.BoundaryB1);
            Assert.Equal(65, data.BoundaryB2);
            Assert.False(data.Zone1.IsTuned);
            Assert.False(data.Zone2.IsTuned);
            Assert.False(data.Zone3.IsTuned);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SaveThenLoad_RoundTripsAllFields()
    {
        var path = Path.Combine(Path.GetTempPath(), $"pidzones_{Guid.NewGuid():N}.txt");
        try
        {
            var original = new PidZonesData
            {
                BoundaryB1 = 45,
                BoundaryB2 = 62,
                Zone1 = new PidZoneEntryData { IsTuned = true, ProportionalBandRaw = 80, IntegralTimeSec = 120, DerivationTimeSec = 30 },
                Zone2 = new PidZoneEntryData { IsTuned = true, ProportionalBandRaw = 95, IntegralTimeSec = 150, DerivationTimeSec = 35 },
                Zone3 = new PidZoneEntryData { IsTuned = false, ProportionalBandRaw = 100, IntegralTimeSec = 0, DerivationTimeSec = 0 },
            };

            PidZonesFile.Save(original, path);
            var loaded = PidZonesFile.Load(path);

            Assert.Equal(original.BoundaryB1, loaded.BoundaryB1);
            Assert.Equal(original.BoundaryB2, loaded.BoundaryB2);
            Assert.Equal(original.Zone1.IsTuned, loaded.Zone1.IsTuned);
            Assert.Equal(original.Zone1.ProportionalBandRaw, loaded.Zone1.ProportionalBandRaw);
            Assert.Equal(original.Zone1.IntegralTimeSec, loaded.Zone1.IntegralTimeSec);
            Assert.Equal(original.Zone1.DerivationTimeSec, loaded.Zone1.DerivationTimeSec);
            Assert.Equal(original.Zone2.ProportionalBandRaw, loaded.Zone2.ProportionalBandRaw);
            Assert.Equal(original.Zone3.IsTuned, loaded.Zone3.IsTuned);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(48, 65, true)]   // 정상
    [InlineData(29, 65, false)]  // B1이 30 이하
    [InlineData(48, 48, false)]  // B1 == B2
    [InlineData(65, 48, false)]  // B1 > B2
    [InlineData(48, 80, false)]  // B2가 80 이상
    public void ValidateBoundaries_EnforcesOrderAndRange(double b1, double b2, bool expectedValid)
    {
        var ok = PidZonesFile.ValidateBoundaries(b1, b2, out var error);

        Assert.Equal(expectedValid, ok);
        if (!expectedValid) Assert.NotEmpty(error);
    }
}
```

- [ ] **Step 4: 테스트 실행해서 실패 확인**

Run: `dotnet test PDM10.App.Tests/PDM10.App.Tests.csproj`
Expected: `PidZonesFile`/`PidZonesData`/`PidZoneEntryData` 타입이 없어 컴파일 실패(CS0234 등).

- [ ] **Step 5: `FilePaths.PidZonesPath` 추가**

`PDM10.App/IO/FilePaths.cs`에서 `HwConfigPath` 선언 바로 아래에 한 줄 추가:

```csharp
    public static string HwConfigPath => Path.Combine(RootDir, "hwconfig.txt");
    public static string PidZonesPath => Path.Combine(RootDir, "pidzones.txt");
```

- [ ] **Step 6: `PidZonesFile.cs` 구현**

`PDM10.App/IO/PidZonesFile.cs` 새로 생성:

```csharp
using System.IO;

namespace PDM10.App.IO;

// \pidzones.txt 포맷 (값 ; 설명), hwconfig.txt/info.pcs와 동일 패턴.
// TM-22CB는 SV0~SV3 프리셋과 무관하게 CH1 전체에 PID(비례대/적분/미분) 1세트만 갖고 있어(사용자 보고:
// 50도 제어 시 48~52도로 헌팅), 30~80도 작업범위를 3구간으로 나눠 구간마다 오토튜닝한 PID를 저장해두고
// HardwareCommunicationService.SetTemp가 목표온도에 맞는 구간을 골라 미리 써주는 데 쓴다.
public class PidZoneEntryData
{
    public bool IsTuned { get; set; }
    // 장치 원시(raw) 레지스터값 - 스케일(Dot)을 임의로 해석하지 않고 그대로 왕복 기록/재생만 한다
    // (Tm22cbClient.ReadPresentTemp의 기존 TODO 주석과 같은 이유).
    public ushort ProportionalBandRaw { get; set; } = 100;
    public ushort IntegralTimeSec { get; set; }
    public ushort DerivationTimeSec { get; set; }
}

public class PidZonesData
{
    public double BoundaryB1 { get; set; } = 48;
    public double BoundaryB2 { get; set; } = 65;
    public PidZoneEntryData Zone1 { get; set; } = new();
    public PidZoneEntryData Zone2 { get; set; } = new();
    public PidZoneEntryData Zone3 { get; set; } = new();
}

public static class PidZonesFile
{
    private static string StripComment(string line) => line.Split(';')[0].Trim();

    public static PidZonesData Load(string path)
    {
        if (!File.Exists(path))
        {
            var fresh = new PidZonesData();
            Save(fresh, path);
            return fresh;
        }

        var lines = File.ReadAllLines(path);
        string Get(int i) => i < lines.Length ? StripComment(lines[i]) : "";
        var d = new PidZonesData();
        if (double.TryParse(Get(0), out var b1)) d.BoundaryB1 = b1;
        if (double.TryParse(Get(1), out var b2)) d.BoundaryB2 = b2;
        ReadZone(d.Zone1, Get(2), Get(3), Get(4), Get(5));
        ReadZone(d.Zone2, Get(6), Get(7), Get(8), Get(9));
        ReadZone(d.Zone3, Get(10), Get(11), Get(12), Get(13));
        return d;
    }

    private static void ReadZone(PidZoneEntryData zone, string tuned, string p, string i, string dTime)
    {
        if (bool.TryParse(tuned, out var t)) zone.IsTuned = t;
        if (ushort.TryParse(p, out var pv)) zone.ProportionalBandRaw = pv;
        if (ushort.TryParse(i, out var iv)) zone.IntegralTimeSec = iv;
        if (ushort.TryParse(dTime, out var dv)) zone.DerivationTimeSec = dv;
    }

    public static void Save(PidZonesData d, string path)
    {
        var lines = new[]
        {
            $"{d.BoundaryB1} ; 구간1-2 경계(도)",
            $"{d.BoundaryB2} ; 구간2-3 경계(도)",
            $"{d.Zone1.IsTuned} ; 구간1 튜닝완료",
            $"{d.Zone1.ProportionalBandRaw} ; 구간1 비례대(장치 원시값)",
            $"{d.Zone1.IntegralTimeSec} ; 구간1 적분시간(초)",
            $"{d.Zone1.DerivationTimeSec} ; 구간1 미분시간(초)",
            $"{d.Zone2.IsTuned} ; 구간2 튜닝완료",
            $"{d.Zone2.ProportionalBandRaw} ; 구간2 비례대(장치 원시값)",
            $"{d.Zone2.IntegralTimeSec} ; 구간2 적분시간(초)",
            $"{d.Zone2.DerivationTimeSec} ; 구간2 미분시간(초)",
            $"{d.Zone3.IsTuned} ; 구간3 튜닝완료",
            $"{d.Zone3.ProportionalBandRaw} ; 구간3 비례대(장치 원시값)",
            $"{d.Zone3.IntegralTimeSec} ; 구간3 적분시간(초)",
            $"{d.Zone3.DerivationTimeSec} ; 구간3 미분시간(초)",
        };
        File.WriteAllLines(path, lines);
    }

    // 경계값 유효성 : 30 < B1 < B2 < 80 (Tm22cbClient.SetTemp가 쓰는 클램프 범위 기준).
    public static bool ValidateBoundaries(double b1, double b2, out string error)
    {
        if (!(b1 > 30 && b1 < b2 && b2 < 80))
        {
            error = "경계값은 30 < 경계1 < 경계2 < 80 을 만족해야 합니다.";
            return false;
        }
        error = "";
        return true;
    }
}
```

- [ ] **Step 7: 테스트 실행해서 통과 확인**

Run: `dotnet test PDM10.App.Tests/PDM10.App.Tests.csproj`
Expected: `Passed!` - 3개 테스트(`Load_MissingFile_CreatesDefaultsAndSavesFile`, `SaveThenLoad_RoundTripsAllFields`, `ValidateBoundaries_EnforcesOrderAndRange`(4 케이스)) 모두 통과.

- [ ] **Step 8: 전체 빌드 확인**

Run: `dotnet build PDM10.slnx`
Expected: `오류 0개`.

---

## Task 2: 런타임 구간 스케줄 정적 클래스 + 테스트

**Files:**
- Create: `PDM10.App/Hardware/PidZoneSchedule.cs`
- Test: `PDM10.App.Tests/PidZoneScheduleTests.cs`

**Interfaces:**
- Consumes: (없음 - 독립 정적 클래스)
- Produces: `PDM10.App.Hardware.PidZoneEntry { bool IsTuned; ushort ProportionalBandRaw; ushort IntegralTimeSec; ushort DerivationTimeSec; }`, `PDM10.App.Hardware.PidZoneSchedule { static double BoundaryB1; static double BoundaryB2; static PidZoneEntry[] Zones (길이 3); static int ResolveZoneIndex(double tempC); static double RepresentativeTempFor(int zoneIndex); }` - Task 3(HardwareCommunicationService), Task 5(App.xaml.cs), Task 6(AppState)이 이 타입을 사용한다.

- [ ] **Step 1: 실패하는 테스트 작성**

`PDM10.App.Tests/PidZoneScheduleTests.cs`:

```csharp
using PDM10.App.Hardware;
using Xunit;

namespace PDM10.App.Tests;

public class PidZoneScheduleTests
{
    [Theory]
    [InlineData(30, 0)]
    [InlineData(47.9, 0)]
    [InlineData(48, 0)]   // 경계값 자체는 하위 구간
    [InlineData(48.1, 1)]
    [InlineData(64.9, 1)]
    [InlineData(65, 1)]
    [InlineData(65.1, 2)]
    [InlineData(80, 2)]
    [InlineData(20, 0)]   // 30 미만은 클램프되어 구간0
    [InlineData(90, 2)]   // 80 초과는 클램프되어 구간2
    public void ResolveZoneIndex_UsesDefaultBoundaries(double tempC, int expectedZone)
    {
        PidZoneSchedule.BoundaryB1 = 48;
        PidZoneSchedule.BoundaryB2 = 65;

        Assert.Equal(expectedZone, PidZoneSchedule.ResolveZoneIndex(tempC));
    }

    [Fact]
    public void RepresentativeTempFor_ReturnsMidpointOfEachZone()
    {
        PidZoneSchedule.BoundaryB1 = 48;
        PidZoneSchedule.BoundaryB2 = 65;

        Assert.Equal(39.0, PidZoneSchedule.RepresentativeTempFor(0));
        Assert.Equal(56.5, PidZoneSchedule.RepresentativeTempFor(1));
        Assert.Equal(72.5, PidZoneSchedule.RepresentativeTempFor(2));
    }

    [Fact]
    public void Zones_HasExactlyThreeEntries()
    {
        Assert.Equal(3, PidZoneSchedule.Zones.Length);
    }
}
```

- [ ] **Step 2: 테스트 실행해서 실패 확인**

Run: `dotnet test PDM10.App.Tests/PDM10.App.Tests.csproj`
Expected: `PidZoneSchedule`/`PidZoneEntry` 타입이 없어 컴파일 실패.

- [ ] **Step 3: `PidZoneSchedule.cs` 구현**

`PDM10.App/Hardware/PidZoneSchedule.cs` 새로 생성:

```csharp
namespace PDM10.App.Hardware;

public class PidZoneEntry
{
    public bool IsTuned { get; set; }
    public ushort ProportionalBandRaw { get; set; } = 100;
    public ushort IntegralTimeSec { get; set; }
    public ushort DerivationTimeSec { get; set; }
}

// 설비마다 달라지는 PID 구간 스케줄(HwConfig와 동일한 패턴 - 정적 필드로 보관). App.xaml.cs가 시작
// 시 IO.PidZonesFile(pidzones.txt)에서 읽어 채우고, DT 화면 "PID 구간 설정" 팝업에서 값을 바꾸면
// 같은 파일에 저장된다. HardwareCommunicationService.SetTemp가 목표온도마다 이 스케줄을 참고해
// 해당 구간의 PID를 장치에 먼저 쓴다.
public static class PidZoneSchedule
{
    public static double BoundaryB1 { get; set; } = 48;
    public static double BoundaryB2 { get; set; } = 65;
    public static PidZoneEntry[] Zones { get; } = { new(), new(), new() };

    // 30~80도(Tm22cbClient.SetTemp가 쓰는 클램프 범위)를 BoundaryB1/B2 기준 3구간으로 나눠
    // 인덱스(0~2)를 고른다. 경계값 자체는 하위 구간에 포함된다.
    public static int ResolveZoneIndex(double tempC)
    {
        double c = System.Math.Clamp(tempC, 30, 80);
        if (c <= BoundaryB1) return 0;
        if (c <= BoundaryB2) return 1;
        return 2;
    }

    // 오토튜닝 시 각 구간의 대표온도로 쓰는 구간 중간값.
    public static double RepresentativeTempFor(int zoneIndex) => zoneIndex switch
    {
        0 => (30 + BoundaryB1) / 2.0,
        1 => (BoundaryB1 + BoundaryB2) / 2.0,
        _ => (BoundaryB2 + 80) / 2.0,
    };
}
```

- [ ] **Step 4: 테스트 실행해서 통과 확인**

Run: `dotnet test PDM10.App.Tests/PDM10.App.Tests.csproj`
Expected: `Passed!` - Task 1의 3개 + 이번 Task의 3개(테스트 케이스 기준으로는 더 많음), 전체 통과.

- [ ] **Step 5: 전체 빌드 확인**

Run: `dotnet build PDM10.slnx`
Expected: `오류 0개`.

---

## Task 3: Tm22cbClient - PID 레지스터/오토튜닝 메서드 추가

**Files:**
- Modify: `PDM10.App/Hardware/Tm22cbClient.cs`

**Interfaces:**
- Consumes: `TM2_22CB.CH1.REG_HEATING_PROPORTIONAL_BAND`(0x00C9)/`REG_HEATING_INTEGRAL_TIME`(0x00CB)/`REG_HEATING_DERIVATION_TIME`(0x00CD)/`REG_AUTO_TUNING_EXECUTE`(0x00C8) - 이미 `PDM10.App/Hardware/HwConstants.cs`에 정의되어 있음(수정 불필요). `bus.WriteSingleRegister(byte addr, ushort reg, ushort value)`, `bus.ReadHoldingRegisters(byte addr, ushort start, ushort count) : ushort[]` - 기존 `Rs485Bus` 메서드, 이미 이 파일에서 쓰고 있음.
- Produces: `Tm22cbClient.WriteHeatingPid(ushort proportionalBandRaw, ushort integralTimeSec, ushort derivationTimeSec) : void`, `Tm22cbClient.ReadHeatingPid() : (ushort ProportionalBandRaw, ushort IntegralTimeSec, ushort DerivationTimeSec)`, `Tm22cbClient.StartAutoTuning() : void`, `Tm22cbClient.StopAutoTuning() : void`, `Tm22cbClient.ReadAutoTuningExecute() : ushort` - Task 4(HardwareCommunicationService)가 이 메서드들을 호출한다.

이 파일은 RS-485 실장치와 통신하므로 하드웨어 없이 유닛테스트할 수 없다(기존 `Tm22cbClient`의 다른 메서드들도 테스트가 없다 - 이 파일 전체가 그 패턴을 따른다). 빌드 확인 + Task 9의 실기 체크리스트로 검증한다.

- [ ] **Step 1: 메서드 추가**

`PDM10.App/Hardware/Tm22cbClient.cs`에서 `EnsureSafeOutputConfig()` 메서드 바로 다음(기존 `public bool IsSafeOutputConfigOk()` 메서드 앞)에 추가:

```csharp
    // 사용자 요청 : 구간별 PID 자동전환 - HardwareCommunicationService가 목표온도에 맞는 구간의
    // 비례대/적분시간/미분시간을 여기로 써서 CH1의(SV0~SV3과 무관하게 1세트뿐인) PID를 미리 맞춘다.
    // 값은 장치 원시(raw) 레지스터값 그대로 왕복 기록/재생만 한다(ReadPresentTemp의 기존 TODO 주석과
    // 같은 이유 - Dot 스케일을 임의로 해석하지 않음).
    public void WriteHeatingPid(ushort proportionalBandRaw, ushort integralTimeSec, ushort derivationTimeSec)
    {
        bus.WriteSingleRegister(TM2_22CB.UnitAddress, TM2_22CB.CH1.REG_HEATING_PROPORTIONAL_BAND, proportionalBandRaw);
        bus.WriteSingleRegister(TM2_22CB.UnitAddress, TM2_22CB.CH1.REG_HEATING_INTEGRAL_TIME, integralTimeSec);
        bus.WriteSingleRegister(TM2_22CB.UnitAddress, TM2_22CB.CH1.REG_HEATING_DERIVATION_TIME, derivationTimeSec);
    }

    // 오토튜닝 완료 후 장치가 계산한 결과값을 읽어 구간에 저장할 때 쓴다.
    public (ushort ProportionalBandRaw, ushort IntegralTimeSec, ushort DerivationTimeSec) ReadHeatingPid()
    {
        var p = bus.ReadHoldingRegisters(TM2_22CB.UnitAddress, TM2_22CB.CH1.REG_HEATING_PROPORTIONAL_BAND, 1)[0];
        var i = bus.ReadHoldingRegisters(TM2_22CB.UnitAddress, TM2_22CB.CH1.REG_HEATING_INTEGRAL_TIME, 1)[0];
        var d = bus.ReadHoldingRegisters(TM2_22CB.UnitAddress, TM2_22CB.CH1.REG_HEATING_DERIVATION_TIME, 1)[0];
        return (p, i, d);
    }

    public void StartAutoTuning() =>
        bus.WriteSingleRegister(TM2_22CB.UnitAddress, TM2_22CB.CH1.REG_AUTO_TUNING_EXECUTE, 1);

    public void StopAutoTuning() =>
        bus.WriteSingleRegister(TM2_22CB.UnitAddress, TM2_22CB.CH1.REG_AUTO_TUNING_EXECUTE, 0);

    // 1이 반영된 뒤 다시 0으로 돌아오면 장치가 오토튜닝을 끝낸 것으로 본다(HardwareCommunicationService
    // .RunZoneAutoTuneAsync가 폴링).
    public ushort ReadAutoTuningExecute() =>
        bus.ReadHoldingRegisters(TM2_22CB.UnitAddress, TM2_22CB.CH1.REG_AUTO_TUNING_EXECUTE, 1)[0];
```

- [ ] **Step 2: 빌드 확인**

Run: `dotnet build PDM10.slnx`
Expected: `오류 0개`.

---

## Task 4: HardwareCommunicationService - SetTemp 구간 자동전환 + 오토튜닝 실행

**Files:**
- Modify: `PDM10.App/Services/HardwareCommunicationService.cs`

**Interfaces:**
- Consumes: `PidZoneSchedule.ResolveZoneIndex/RepresentativeTempFor/Zones`(Task 2), `Tm22cbClient.WriteHeatingPid/ReadHeatingPid/StartAutoTuning/StopAutoTuning/ReadAutoTuningExecute`(Task 3)
- Produces: 수정된 `HardwareCommunicationService.SetTemp(double tempC)`(기존 시그니처 동일, 동작만 확장), `HardwareCommunicationService.RunZoneAutoTuneAsync(int zoneIndex, IProgress<string>? progress) : Task<(bool Success, string Message)>`, `HardwareCommunicationService.CancelZoneAutoTune() : void` - Task 6(AppState)이 이 3개를 호출한다.

하드웨어 I/O라 유닛테스트 불가 - 빌드 확인 + Task 9 실기 체크리스트로 검증.

- [ ] **Step 1: 필드 추가**

`PDM10.App/Services/HardwareCommunicationService.cs`의 `_rs485ReconnectTickCounter` 필드 선언 바로 아래에 추가:

```csharp
    private int _rs485ReconnectTickCounter;

    // 사용자 요청 : 구간별 PID 자동전환 - 마지막으로 장치에 적용한 구간 인덱스(같은 구간이면 재전송 안 함).
    private int _lastAppliedZoneIndex = -1;
    private CancellationTokenSource? _zoneAutoTuneCts;
```

- [ ] **Step 2: `SetTemp` 확장 + 구간 적용 메서드 추가**

기존 `SetTemp` 메서드를 찾아서:

```csharp
    public void SetTemp(double tempC)
    {
        if (!IsRs485Connected) return;
        try { _tm22cb.SetTemp(tempC); _rs485ConsecutiveFailures = 0; }
        catch { OnRs485PollFailure(); }
    }
```

다음으로 교체:

```csharp
    public void SetTemp(double tempC)
    {
        if (!IsRs485Connected) return;
        ApplyPidZoneIfNeeded(tempC);
        try { _tm22cb.SetTemp(tempC); _rs485ConsecutiveFailures = 0; }
        catch { OnRs485PollFailure(); }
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
            _rs485ConsecutiveFailures = 0;
        }
        catch { OnRs485PollFailure(); } // 실패 시 _lastAppliedZoneIndex를 갱신하지 않아 다음 SetTemp 때 재시도된다.
    }
```

- [ ] **Step 3: 오토튜닝 실행/취소 메서드 추가**

같은 파일의 맨 마지막 `public void PumpStop() { ... }` 메서드 다음(클래스 닫는 `}` 앞)에 추가:

```csharp
    // 사용자 요청 : 구간 대표온도로 오토튜닝을 실행해 결과 PID를 읽어와 해당 구간에 저장한다.
    // AUTO_TUNING_EXECUTE가 1로 반영된 뒤 다시 0으로 돌아오면 장치가 튜닝을 끝낸 것으로 본다(매뉴얼에
    // 자동 종료가 명시되어 있지 않아, 최초 1 확인 후 0으로 복귀를 종료 조건으로 삼고 60분 타임아웃을
    // 둔다 - sw.md 공통 타임아웃 관례와 동일).
    public async Task<(bool Success, string Message)> RunZoneAutoTuneAsync(int zoneIndex, IProgress<string>? progress)
    {
        if (!IsRs485Connected) return (false, "RS-485가 연결되어 있지 않습니다.");

        double repTemp = PidZoneSchedule.RepresentativeTempFor(zoneIndex);
        _zoneAutoTuneCts = new CancellationTokenSource();
        var ct = _zoneAutoTuneCts.Token;

        try
        {
            _tm22cb.SetTemp(repTemp);
            Thread.Sleep(200);
            _tm22cb.SetTemp(repTemp);
            _tm22cb.Run();
            Thread.Sleep(200);
            _tm22cb.Run();

            _tm22cb.StartAutoTuning();
            progress?.Report($"오토튜닝 시작 (대표온도 {repTemp:0.#}도)");

            bool sawStarted = false;
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed < TimeSpan.FromMinutes(60))
            {
                ct.ThrowIfCancellationRequested();
                await Task.Delay(1000, ct);

                ushort v;
                try { v = _tm22cb.ReadAutoTuningExecute(); }
                catch { continue; } // 순간 통신 오류는 다음 폴링에서 재시도

                if (v == 1) sawStarted = true;
                if (sawStarted && v == 0)
                {
                    var (p, i, d) = _tm22cb.ReadHeatingPid();
                    var zone = PidZoneSchedule.Zones[zoneIndex];
                    zone.IsTuned = true;
                    zone.ProportionalBandRaw = p;
                    zone.IntegralTimeSec = i;
                    zone.DerivationTimeSec = d;
                    // 방금 튜닝된 값이 이미 장치에 반영된 상태이므로 다음 SetTemp에서 중복 전송하지 않는다.
                    _lastAppliedZoneIndex = zoneIndex;
                    progress?.Report("오토튜닝 완료");
                    return (true, "오토튜닝이 완료되어 이 구간에 저장했습니다.");
                }
                progress?.Report($"오토튜닝 진행 중... ({sw.Elapsed:mm\\:ss} 경과)");
            }

            _tm22cb.StopAutoTuning();
            return (false, "오토튜닝이 60분 내에 끝나지 않아 중단했습니다.");
        }
        catch (OperationCanceledException)
        {
            try { _tm22cb.StopAutoTuning(); } catch { /* 취소 처리 중 순간 통신 오류는 무시 - 사용자가 다시 시도 가능 */ }
            return (false, "사용자가 취소했습니다.");
        }
        finally
        {
            _zoneAutoTuneCts = null;
        }
    }

    public void CancelZoneAutoTune() => _zoneAutoTuneCts?.Cancel();
```

- [ ] **Step 4: 빌드 확인**

Run: `dotnet build PDM10.slnx`
Expected: `오류 0개`.

---

## Task 5: App.xaml.cs - 시작/종료 시 구간 스케줄 로드/저장

**Files:**
- Modify: `PDM10.App/App.xaml.cs`
- Modify: `PDM10.App/Services/AppState.cs` (`SaveSettingsOnShutdown`에 저장 추가)

**Interfaces:**
- Consumes: `PidZonesFile.Load/Save`(Task 1), `PidZoneSchedule`(Task 2)

빌드 확인 + Task 9 실기 체크리스트로 검증(앱 재시작 후 튜닝값이 유지되는지 확인).

- [ ] **Step 1: 시작 시 로드**

`PDM10.App/App.xaml.cs`에서 `hwConfig` 로드 블록(기존 51~54행) 바로 다음에 추가:

```csharp
        var hwConfig = HwConfigFile.Load(FilePaths.HwConfigPath); // 없으면 내부에서 기본값으로 생성
        HwConfig.ArioIpAddress = hwConfig.ArioIpAddress;
        HwConfig.ArioPort = hwConfig.ArioPort;
        HwConfig.Rs485ComPort = hwConfig.Rs485ComPort;

        // 사용자 요청 : 구간별 PID 자동전환 - HardwareCommunicationService.SetTemp가 참고하는
        // PidZoneSchedule을 hw.SetTemp(30)이 처음 호출되기(아래 95행 부근) 전에 채워야 한다.
        var pidZones = PidZonesFile.Load(FilePaths.PidZonesPath); // 없으면 내부에서 기본값으로 생성
        PidZoneSchedule.BoundaryB1 = pidZones.BoundaryB1;
        PidZoneSchedule.BoundaryB2 = pidZones.BoundaryB2;
        CopyPidZone(pidZones.Zone1, PidZoneSchedule.Zones[0]);
        CopyPidZone(pidZones.Zone2, PidZoneSchedule.Zones[1]);
        CopyPidZone(pidZones.Zone3, PidZoneSchedule.Zones[2]);
```

같은 파일의 `EnsureTemplateCopied` private static 메서드 바로 위(또는 아래, 같은 클래스 내부 아무 곳)에 헬퍼 메서드를 추가한다:

```csharp
    private static void CopyPidZone(PidZoneEntryData src, PidZoneEntry dst)
    {
        dst.IsTuned = src.IsTuned;
        dst.ProportionalBandRaw = src.ProportionalBandRaw;
        dst.IntegralTimeSec = src.IntegralTimeSec;
        dst.DerivationTimeSec = src.DerivationTimeSec;
    }
```

- [ ] **Step 2: 종료 시 저장**

`PDM10.App/Services/AppState.cs`의 `SaveSettingsOnShutdown` 메서드(1031행 부근)를 찾는다:

```csharp
    public static void SaveSettingsOnShutdown()
    {
        HwConfigFile.Save(BuildHwConfigSnapshot(), FilePaths.HwConfigPath);
```

바로 다음 줄에 추가:

```csharp
    public static void SaveSettingsOnShutdown()
    {
        HwConfigFile.Save(BuildHwConfigSnapshot(), FilePaths.HwConfigPath);
        PidZonesFile.Save(BuildPidZonesSnapshot(), FilePaths.PidZonesPath);
```

같은 파일에 `BuildHwConfigSnapshot()` private static 메서드 바로 아래(937행 부근)에 스냅샷 헬퍼를 추가한다(이 메서드는 Task 6에서도 재사용됨):

```csharp
    private static PidZonesData BuildPidZonesSnapshot() => new()
    {
        BoundaryB1 = PidZoneSchedule.BoundaryB1,
        BoundaryB2 = PidZoneSchedule.BoundaryB2,
        Zone1 = ToPidZoneEntryData(PidZoneSchedule.Zones[0]),
        Zone2 = ToPidZoneEntryData(PidZoneSchedule.Zones[1]),
        Zone3 = ToPidZoneEntryData(PidZoneSchedule.Zones[2]),
    };

    private static PidZoneEntryData ToPidZoneEntryData(PidZoneEntry z) => new()
    {
        IsTuned = z.IsTuned,
        ProportionalBandRaw = z.ProportionalBandRaw,
        IntegralTimeSec = z.IntegralTimeSec,
        DerivationTimeSec = z.DerivationTimeSec,
    };
```

- [ ] **Step 3: 빌드 확인**

Run: `dotnet build PDM10.slnx`
Expected: `오류 0개`. (`PDM10.App/App.xaml.cs`는 이미 `using PDM10.App.Hardware;`와 `using PDM10.App.IO;`를 갖고 있어 `PidZoneEntry`/`PidZoneEntryData`/`PidZonesFile`/`PidZoneSchedule` 참조에 추가 using이 필요 없다.)

---

## Task 6: AppState - PID 구간 화면 상태/커맨드

**Files:**
- Create: `PDM10.App/ViewModels/PidZoneRow.cs`
- Modify: `PDM10.App/Services/AppState.cs`

**Interfaces:**
- Consumes: `PidZoneSchedule`(Task 2), `HardwareCommunicationService.RunZoneAutoTuneAsync/CancelZoneAutoTune`(Task 4), `PidZonesFile.ValidateBoundaries`(Task 1)
- Produces: `PDM10.App.ViewModels.PidZoneRow { int ZoneIndex; string RangeLabel; bool IsTuned; string PidDisplay; string StatusText; bool IsTuningInProgress; Visibility TuneButtonVisibility; Visibility CancelButtonVisibility; void RefreshFrom(PidZoneEntry entry, double boundaryB1, double boundaryB2); }`, `AppState.PidZonesVisible : bool`, `AppState.IsPidTuningInProgress : bool`, `AppState.PidZoneB1Display : double`, `AppState.PidZoneB2Display : double`, `AppState.PidZoneRows : ObservableCollection<PidZoneRow>`(항상 3개), `AppState.OpenPidZonesCommand/ClosePidZonesCommand/TuneZoneCommand/CancelZoneTuneCommand : ICommand` - Task 7(DtView.xaml)이 이 프로퍼티/커맨드에 바인딩한다. `AppState.IsPidTuningInProgress`는 Task 8(MainViewModel)도 참조한다.

빌드 확인 + Task 9 실기 체크리스트로 검증.

- [ ] **Step 1: `PidZoneRow` 뷰모델 생성**

`PDM10.App/ViewModels/PidZoneRow.cs` 새로 생성(기존 `RecipeBlockDisplay.cs`와 동일하게 `Visibility`를 C# 프로퍼티로 직접 계산하는 패턴을 따른다 - 별도 컨버터를 만들지 않는다):

```csharp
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
        RangeLabel = $"{low:0.#}~{high:0.#}\u00B0C";
        IsTuned = entry.IsTuned;
        PidDisplay = entry.IsTuned
            ? $"P={entry.ProportionalBandRaw} I={entry.IntegralTimeSec}s D={entry.DerivationTimeSec}s"
            : "미실행";
        StatusText = entry.IsTuned ? "튜닝완료" : "미실행";
    }
}
```

- [ ] **Step 2: AppState 프로퍼티/커맨드 선언 추가**

`PDM10.App/Services/AppState.cs`에서 `Tm22cbParamsVisible` 프로퍼티(794행 부근) 바로 아래에 추가:

```csharp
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

    public ObservableCollection<PidZoneRow> PidZoneRows { get; } = new()
    {
        new PidZoneRow(0), new PidZoneRow(1), new PidZoneRow(2),
    };
```

`ICommand OpenTm22cbParamsCommand { get; }` / `CloseTm22cbParamsCommand` 선언(837~838행 부근) 바로 아래에 추가:

```csharp
    public ICommand OpenTm22cbParamsCommand { get; }
    public ICommand CloseTm22cbParamsCommand { get; }
    public ICommand OpenPidZonesCommand { get; }
    public ICommand ClosePidZonesCommand { get; }
    public ICommand TuneZoneCommand { get; }
    public ICommand CancelZoneTuneCommand { get; }
```

- [ ] **Step 3: 생성자에서 커맨드 초기화**

같은 파일 생성자에서 `OpenTm22cbParamsCommand`/`CloseTm22cbParamsCommand` 초기화 줄(79~80행) 바로 다음에 추가:

```csharp
        OpenTm22cbParamsCommand = new RelayCommand(_ => { if (IsAdvancedUnlocked) OnOpenTm22cbParams(); else OpenAdvancedUnlockKeypad(); });
        CloseTm22cbParamsCommand = new RelayCommand(_ => Tm22cbParamsVisible = false);
        OpenPidZonesCommand = new RelayCommand(_ => { if (IsAdvancedUnlocked) OnOpenPidZones(); else OpenAdvancedUnlockKeypad(); });
        ClosePidZonesCommand = new RelayCommand(_ => PidZonesVisible = false);
        TuneZoneCommand = new RelayCommand(p => _ = OnTuneZoneAsync(((PidZoneRow)p!).ZoneIndex), _ => !IsMainWorking && !IsPidTuningInProgress);
        CancelZoneTuneCommand = new RelayCommand(_ => HardwareCommunicationService.Instance.CancelZoneAutoTune());
```

- [ ] **Step 4: 팝업 열기/튜닝 실행/구간 새로고침 메서드 추가**

같은 파일의 `OnOpenTm22cbParams()` 메서드(959~969행) 바로 다음에 추가:

```csharp
    // 사용자 요청 : DT 화면 "PID 구간 설정" 팝업 - PidZoneSchedule은 이미 메모리에 있으므로(App.xaml.cs
    // 시작 시 로드) 장치 통신 없이 바로 3행을 새로고침해 보여준다.
    private static void OnOpenPidZones()
    {
        RefreshPidZoneRows();
        Instance.PidZonesVisible = true;
    }

    private static void RefreshPidZoneRows()
    {
        for (int i = 0; i < 3; i++)
            Instance.PidZoneRows[i].RefreshFrom(PidZoneSchedule.Zones[i], PidZoneSchedule.BoundaryB1, PidZoneSchedule.BoundaryB2);
        Instance.OnPropertyChanged(nameof(PidZoneB1Display));
        Instance.OnPropertyChanged(nameof(PidZoneB2Display));
    }

    private static async Task OnTuneZoneAsync(int zoneIndex)
    {
        Instance.IsPidTuningInProgress = true;
        Instance.PidZoneRows[zoneIndex].IsTuningInProgress = true;
        var progress = new Progress<string>(msg => Instance.PidZoneRows[zoneIndex].StatusText = msg);

        var (success, message) = await HardwareCommunicationService.Instance.RunZoneAutoTuneAsync(zoneIndex, progress);

        Instance.PidZoneRows[zoneIndex].IsTuningInProgress = false;
        Instance.IsPidTuningInProgress = false;
        RefreshPidZoneRows();
        if (success) PidZonesFile.Save(BuildPidZonesSnapshot(), FilePaths.PidZonesPath);
        Views.CustomMessageBox.Show(message, success ? "오토튜닝 완료" : "오토튜닝 중단",
            MessageBoxButton.OK, success ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }
```

(`BuildPidZonesSnapshot()`은 Task 5에서 이미 추가했다 - 여기서 재사용만 한다.)

- [ ] **Step 5: 경계값 키패드 케이스 추가**

같은 파일 `OnKeypadEnter()`의 `switch (KeypadTarget)` 안, `case "ArioPort" when ...` 블록(881~884행) 바로 다음에 추가:

```csharp
            case "PidZoneB1" when double.TryParse(KeypadInput, out var b1):
                if (PidZonesFile.ValidateBoundaries(b1, PidZoneSchedule.BoundaryB2, out var b1Err))
                {
                    PidZoneSchedule.BoundaryB1 = b1;
                    PidZonesFile.Save(BuildPidZonesSnapshot(), FilePaths.PidZonesPath);
                    RefreshPidZoneRows();
                }
                else
                {
                    Views.CustomMessageBox.Show(b1Err, "PID 구간 설정", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                break;
            case "PidZoneB2" when double.TryParse(KeypadInput, out var b2):
                if (PidZonesFile.ValidateBoundaries(PidZoneSchedule.BoundaryB1, b2, out var b2Err))
                {
                    PidZoneSchedule.BoundaryB2 = b2;
                    PidZonesFile.Save(BuildPidZonesSnapshot(), FilePaths.PidZonesPath);
                    RefreshPidZoneRows();
                }
                else
                {
                    Views.CustomMessageBox.Show(b2Err, "PID 구간 설정", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                break;
```

- [ ] **Step 6: 빌드 확인**

Run: `dotnet build PDM10.slnx`
Expected: `오류 0개`.

---

## Task 7: DtView.xaml - PID 구간 설정 버튼 + 팝업

**Files:**
- Modify: `PDM10.App/Views/DtView.xaml`

**Interfaces:**
- Consumes: `AppState.OpenPidZonesCommand/ClosePidZonesCommand/TuneZoneCommand/CancelZoneTuneCommand/PidZonesVisible/PidZoneB1Display/PidZoneB2Display/PidZoneRows/IsAdvancedUnlocked/OpenKeypadCommand`(Task 6), `PidZoneRow.RangeLabel/PidDisplay/StatusText/TuneButtonVisibility/CancelButtonVisibility`(Task 6)

UI 변경이라 빌드 확인 + Task 9 실기(또는 최소한 앱 실행) 체크리스트로 검증한다.

- [ ] **Step 1: 진단 버튼 추가**

`PDM10.App/Views/DtView.xaml`에서 `btn_dtTm22cbParams` 버튼(116~122행) 바로 다음에 추가:

```xml
        <Button AutomationProperties.AutomationId="BtnDtTm22cbParams"
                Canvas.Left="132" Canvas.Top="24" Width="48" Height="44"
                Background="Transparent" BorderThickness="0"
                Opacity="{Binding IsAdvancedUnlocked, Converter={StaticResource OnOffOpacity}}"
                FontFamily="Segoe MDL2 Assets" FontSize="28" Foreground="#8899AA"
                Content="&#xE9D9;" ToolTip="통신 파라미터"
                Command="{Binding OpenTm22cbParamsCommand}"/>

        <!-- btn_dtPidZones : 구간별 PID 자동전환 설정. TM-22CB는 SV0~SV3과 무관하게 CH1 전체에
             PID 1세트만 있어(사용자 보고 : 50도 제어 시 48~52도로 헌팅), 30~80도를 3구간으로 나눠
             구간별로 오토튜닝한 PID를 저장해두고 SetTemp가 목표온도에 맞춰 자동전환한다. -->
        <Button AutomationProperties.AutomationId="BtnDtPidZones"
                Canvas.Left="186" Canvas.Top="24" Width="48" Height="44"
                Background="Transparent" BorderThickness="0"
                Opacity="{Binding IsAdvancedUnlocked, Converter={StaticResource OnOffOpacity}}"
                FontFamily="Segoe MDL2 Assets" FontSize="28" Foreground="#8899AA"
                Content="&#xE81E;" ToolTip="PID 구간 설정"
                Command="{Binding OpenPidZonesCommand}"/>
```

- [ ] **Step 2: 팝업 추가**

같은 파일에서 통신 파라미터 팝업 `<Grid ... Visibility="{Binding Tm22cbParamsVisible, ...}">...</Grid>`(622~636행) 바로 다음에 추가:

```xml
        <!-- PID 구간 설정 팝업 : btn_dtPidZones 클릭시 표시. -->
        <Grid Canvas.Left="0" Canvas.Top="0" Width="927" Height="600" Background="#88000000"
              Visibility="{Binding PidZonesVisible, Converter={StaticResource BoolToVis}}">
            <Border Width="820" Height="480" Background="White" CornerRadius="6" HorizontalAlignment="Center" VerticalAlignment="Center">
                <DockPanel Margin="20">
                    <TextBlock DockPanel.Dock="Top" Text="PID 구간 설정 (30~80도, 3구간)" FontSize="16" FontWeight="Bold" Foreground="#333333" Margin="0,0,0,14"/>
                    <Button DockPanel.Dock="Bottom" Content="닫기" Height="34" Margin="0,14,0,0"
                            Background="#2255CC" Foreground="White" BorderThickness="0"
                            Command="{Binding ClosePidZonesCommand}"/>
                    <StackPanel DockPanel.Dock="Top" Orientation="Horizontal" Margin="0,0,0,14">
                        <TextBlock Text="경계1(구간1-2)" VerticalAlignment="Center" Width="110" Foreground="#333333"/>
                        <Button Width="90" Height="28" Content="{Binding PidZoneB1Display}"
                                Background="White" BorderBrush="#999999" Command="{Binding OpenKeypadCommand}" CommandParameter="PidZoneB1"/>
                        <TextBlock Text="경계2(구간2-3)" VerticalAlignment="Center" Width="110" Margin="30,0,0,0" Foreground="#333333"/>
                        <Button Width="90" Height="28" Content="{Binding PidZoneB2Display}"
                                Background="White" BorderBrush="#999999" Command="{Binding OpenKeypadCommand}" CommandParameter="PidZoneB2"/>
                    </StackPanel>
                    <ItemsControl ItemsSource="{Binding PidZoneRows}">
                        <ItemsControl.ItemTemplate>
                            <DataTemplate>
                                <Border BorderBrush="#DDDDDD" BorderThickness="0,0,0,1" Padding="0,10">
                                    <Grid>
                                        <Grid.ColumnDefinitions>
                                            <ColumnDefinition Width="120"/>
                                            <ColumnDefinition Width="260"/>
                                            <ColumnDefinition Width="150"/>
                                            <ColumnDefinition Width="*"/>
                                        </Grid.ColumnDefinitions>
                                        <TextBlock Grid.Column="0" Text="{Binding RangeLabel}" VerticalAlignment="Center" FontSize="14" Foreground="#333333"/>
                                        <TextBlock Grid.Column="1" Text="{Binding PidDisplay}" VerticalAlignment="Center" FontSize="13" Foreground="#555555"/>
                                        <TextBlock Grid.Column="2" Text="{Binding StatusText}" VerticalAlignment="Center" FontSize="13" Foreground="#555555"/>
                                        <Button Grid.Column="3" Content="이 구간 튜닝 실행" Width="150" Height="30" HorizontalAlignment="Right"
                                                Background="#2FAE60" Foreground="White" BorderThickness="0"
                                                Visibility="{Binding TuneButtonVisibility}"
                                                Command="{Binding DataContext.TuneZoneCommand, RelativeSource={RelativeSource AncestorType=ItemsControl}}"
                                                CommandParameter="{Binding}"/>
                                        <Button Grid.Column="3" Content="취소" Width="90" Height="30" HorizontalAlignment="Right"
                                                Background="#CC3333" Foreground="White" BorderThickness="0"
                                                Visibility="{Binding CancelButtonVisibility}"
                                                Command="{Binding DataContext.CancelZoneTuneCommand, RelativeSource={RelativeSource AncestorType=ItemsControl}}"/>
                                    </Grid>
                                </Border>
                            </DataTemplate>
                        </ItemsControl.ItemTemplate>
                    </ItemsControl>
                </DockPanel>
            </Border>
        </Grid>
```

- [ ] **Step 3: 빌드 확인**

Run: `dotnet build PDM10.slnx`
Expected: `오류 0개`(XAML 컴파일 오류 없음).

- [ ] **Step 4: 앱 실행해서 화면 확인**

Run: `dotnet run --project PDM10.App/PDM10.App.csproj`
Expected: DT 화면에서 고급 잠금 해제(비밀번호 0510) 후 새 버튼이 통신 파라미터 버튼 오른쪽에 보이고, 클릭하면 "PID 구간 설정" 팝업이 뜬다. 구간 3행(30~48/48~65/65~80, 모두 "미실행")과 경계값 버튼(48/65)이 보여야 한다. 경계값 버튼을 눌러 숫자 키패드로 값을 바꿔보고(예: 45) Enter 후 구간 범위 표시가 바뀌는지 확인한다.

---

## Task 8: MainViewModel - Start 버튼과 오토튜닝 상호 잠금

**Files:**
- Modify: `PDM10.App/ViewModels/MainViewModel.cs`

**Interfaces:**
- Consumes: `AppState.IsPidTuningInProgress`(Task 6)

- [ ] **Step 1: 가드 추가**

`PDM10.App/ViewModels/MainViewModel.cs`의 `OnStartAsync()` 메서드에서 `IsDtSaving` 체크 블록(161~165행)을 찾는다:

```csharp
        if (AppState.Instance.IsDtSaving)
        {
            Views.CustomMessageBox.Show("DT 화면에서 저장이 진행 중입니다. 완료 후 다시 시도하세요.", "btn_start", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
```

바로 다음에 추가:

```csharp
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
```

- [ ] **Step 2: 빌드 확인**

Run: `dotnet build PDM10.slnx`
Expected: `오류 0개`.

- [ ] **Step 3: 전체 테스트 스위트 재확인**

Run: `dotnet test PDM10.App.Tests/PDM10.App.Tests.csproj`
Expected: `Passed!` - Task 1, 2에서 작성한 모든 테스트가 여전히 통과.

---

## Task 9: 실기 통합 검증 체크리스트

**Files:** (코드 변경 없음 - 앞선 8개 태스크의 최종 확인)

이 태스크는 실제 TM-22CB 하드웨어가 연결된 장비에서 수행한다. 각 항목을 체크하며 결과를 기록한다.

- [ ] **Step 1: 구간1 오토튜닝 실행**

DT 화면 고급 잠금 해제 → "PID 구간 설정" 팝업 → 구간1("30~48도") 행의 "이 구간 튜닝 실행" 클릭.
Expected: 버튼이 "취소"로 바뀌고 상태 텍스트가 "오토튜닝 시작 (대표온도 39도)" → "오토튜닝 진행 중... MM:SS 경과"로 주기적으로 바뀐다. 튜닝이 끝나면(수십 분 소요 가능) "오토튜닝 완료" 팝업이 뜨고, 구간1 행이 "튜닝완료" + `P=.. I=.. D=..` 값으로 바뀐다.

- [ ] **Step 2: 같은 방식으로 구간2, 구간3도 오토튜닝**

Expected: 3구간 모두 "튜닝완료" 상태.

- [ ] **Step 3: 레시피 블록으로 실제 제어 정밀도 확인**

Rcp 화면에서 50도 블록을 포함한 레시피로 Work Start. Main 화면 cht_Main에서 50도 도달 후 정상상태 온도 변동폭을 관찰.
Expected: 이전 보고(48~52도, ±2도)보다 오차가 줄어든다(목표: ±1도 이내). 안 줄어들면 해당 구간을 재오토튜닝하거나 경계값을 조정해본다(예: 50도가 구간 경계에 가까우면 경계값을 옮겨 50도가 구간 중앙에 오도록).

- [ ] **Step 4: 구간 전환 확인**

레시피에 30도 블록과 60도 블록을 포함시켜 Work Start. WorkEngine이 블록을 전환할 때 DT 화면 "PID 구간 설정" 팝업을 열어 구간이 바뀌는지 확인(직접 레지스터를 볼 수 없다면, 최소한 30도/60도 각각에서 정상상태 오차가 개선되어 있는지로 간접 확인).

- [ ] **Step 5: 미튜닝 구간 안전성 확인**

경계값을 바꿔 새로운(아직 튜닝 안 된) 구간이 생기게 한 뒤, 그 구간의 온도로 SetTemp를 유발(DT 화면 수동 온도 설정). "PID 구간 설정" 팝업에서 그 구간이 여전히 "미실행"으로 남아있고, TM2 파라미터 진단 팝업(`btn_dtTm22cbParams`)에서 비례대/적분/미분 값이 직전 값 그대로 유지되는지(즉, 아무것도 덮어쓰지 않았는지) 확인.

- [ ] **Step 6: Start/튜닝 상호 잠금 확인**

한 구간 오토튜닝을 실행한 상태에서 Main 화면 Start 버튼을 누른다.
Expected: "PID 구간 튜닝이 진행 중입니다. 완료 후 다시 시도하세요." 팝업이 뜨고 작업이 시작되지 않는다. 반대로 Work Start로 작업 중일 때 "이 구간 튜닝 실행" 버튼을 누르면(CanExecute가 `!IsMainWorking`이므로) 버튼이 비활성 상태여야 한다.

- [ ] **Step 7: 재시작 후 값 유지 확인**

앱을 종료했다가 다시 시작한다.
Expected: `D:\System\pidzones.txt` 파일이 생성되어 있고, "PID 구간 설정" 팝업을 열면 튜닝 완료된 구간들의 P/I/D 값과 경계값이 재시작 전과 동일하게 남아있다.
