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
