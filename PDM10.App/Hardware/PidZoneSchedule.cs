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
// 사용자 요청 : 30~80도를 경계 3개(BoundaryB1/B2/B3)로 나눠 구간 4개로 관리한다(기존 경계 2개/구간
// 3개에서 확장).
public static class PidZoneSchedule
{
    public static double BoundaryB1 { get; set; } = 42;
    public static double BoundaryB2 { get; set; } = 55;
    public static double BoundaryB3 { get; set; } = 68;
    public static PidZoneEntry[] Zones { get; } = { new(), new(), new(), new() };

    // 30~80도(Tm22cbClient.SetTemp가 쓰는 클램프 범위)를 BoundaryB1/B2/B3 기준 4구간으로 나눠
    // 인덱스(0~3)를 고른다. 경계값 자체는 하위 구간에 포함된다.
    public static int ResolveZoneIndex(double tempC)
    {
        double c = System.Math.Clamp(tempC, 30, 80);
        if (c <= BoundaryB1) return 0;
        if (c <= BoundaryB2) return 1;
        if (c <= BoundaryB3) return 2;
        return 3;
    }

    // 각 구간의 [하한, 상한) 범위 - RepresentativeTempFor와 PidZoneRow.RefreshFrom이 공유한다
    // (이전에는 각자 따로 switch로 계산해 중복이었다).
    public static (double Low, double High) RangeFor(int zoneIndex) => zoneIndex switch
    {
        0 => (30, BoundaryB1),
        1 => (BoundaryB1, BoundaryB2),
        2 => (BoundaryB2, BoundaryB3),
        _ => (BoundaryB3, 80),
    };

    // 오토튜닝 시 각 구간의 대표온도로 쓰는 구간 중간값.
    public static double RepresentativeTempFor(int zoneIndex)
    {
        var (low, high) = RangeFor(zoneIndex);
        return (low + high) / 2.0;
    }
}
