using System.IO;

namespace PDM10.App.IO;

// \pidzones.txt 포맷 (값 ; 설명), hwconfig.txt/info.pcs와 동일 패턴.
// TM-22CB는 SV0~SV3 프리셋과 무관하게 CH1 전체에 PID(비례대/적분/미분) 1세트만 갖고 있어(사용자 보고:
// 50도 제어 시 48~52도로 헌팅), 30~80도 작업범위를 4구간(경계 3개)으로 나눠 구간마다 오토튜닝한 PID를
// 저장해두고 HardwareCommunicationService.SetTemp가 목표온도에 맞는 구간을 골라 미리 써주는 데 쓴다.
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
    public double BoundaryB1 { get; set; } = 42;
    public double BoundaryB2 { get; set; } = 55;
    public double BoundaryB3 { get; set; } = 68;
    public PidZoneEntryData Zone1 { get; set; } = new();
    public PidZoneEntryData Zone2 { get; set; } = new();
    public PidZoneEntryData Zone3 { get; set; } = new();
    public PidZoneEntryData Zone4 { get; set; } = new();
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
        if (double.TryParse(Get(2), out var b3)) d.BoundaryB3 = b3;
        ReadZone(d.Zone1, Get(3), Get(4), Get(5), Get(6));
        ReadZone(d.Zone2, Get(7), Get(8), Get(9), Get(10));
        ReadZone(d.Zone3, Get(11), Get(12), Get(13), Get(14));
        ReadZone(d.Zone4, Get(15), Get(16), Get(17), Get(18));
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
            $"{d.BoundaryB3} ; 구간3-4 경계(도)",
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
            $"{d.Zone4.IsTuned} ; 구간4 튜닝완료",
            $"{d.Zone4.ProportionalBandRaw} ; 구간4 비례대(장치 원시값)",
            $"{d.Zone4.IntegralTimeSec} ; 구간4 적분시간(초)",
            $"{d.Zone4.DerivationTimeSec} ; 구간4 미분시간(초)",
        };
        File.WriteAllLines(path, lines);
    }

    // 경계값 유효성 : 30 < B1 < B2 < B3 < 80 (Tm22cbClient.SetTemp가 쓰는 클램프 범위 기준).
    public static bool ValidateBoundaries(double b1, double b2, double b3, out string error)
    {
        if (!(b1 > 30 && b1 < b2 && b2 < b3 && b3 < 80))
        {
            error = "경계값은 30 < 경계1 < 경계2 < 경계3 < 80 을 만족해야 합니다.";
            return false;
        }
        error = "";
        return true;
    }
}
