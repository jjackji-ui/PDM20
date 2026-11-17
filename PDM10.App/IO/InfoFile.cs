using System.IO;
using System.Globalization;
using PDM10.App.Calc;

namespace PDM10.App.IO;

// \ref\info.pcs 포맷 (값 ; 설명). sw.md Loading/Ending 절 참고
// 사용자 요청 : hwconfig.txt는 하드웨어 연결 정보만 담당하도록 하고, DT 화면에서 편집/저장이
// 필요한 값들(펌프/온도/Tank·Cell Pressure SV)은 여기로 옮겼다.
public class InfoData
{
    public string SerialNo { get; set; } = "";
    public string OrgName { get; set; } = "";
    public string Contact { get; set; } = "";
    public string Email { get; set; } = "";
    public string Operator { get; set; } = "";
    public string LastRawFileName { get; set; } = ""; // m_sRawFName
    public string LastRecipeName { get; set; } = "";   // m_sRcpName
    public int SetTemp { get; set; } = 30;
    public double SetPump { get; set; } = 5.0;
    public bool PumpIsWet { get; set; } = true;
    public double SetTankPressure { get; set; }
    public double SetCellPressure { get; set; }
    // 사용자 요청 : Main 화면 Flow Rate와 DT 화면 Pump SV(SetPump)는 서로 독립적인 값이다(예전엔
    // 같은 SetPump를 공유했으나, 하나를 바꾸면 다른 화면 값도 같이 바뀌는 문제가 있었다).
    public double MainFlowRate { get; set; } = 10.0;
    public double PressureToleranceBar { get; set; } = PressureTolerance.DefaultBar;
}

public static class InfoFile
{
    private static string StripComment(string line) => line.Split(';')[0].Trim();

    public static InfoData Load(string path)
    {
        if (!File.Exists(path))
        {
            var fresh = new InfoData();
            Save(fresh, path);
            return fresh;
        }

        var lines = File.ReadAllLines(path);
        string Get(int i) => i < lines.Length ? StripComment(lines[i]) : "";
        var d = new InfoData
        {
            SerialNo = Get(0),
            OrgName = Get(1),
            Contact = Get(2),
            Email = Get(3),
            Operator = Get(4),
            LastRawFileName = Get(5),
            LastRecipeName = Get(6),
        };
        if (int.TryParse(Get(7), out var st)) d.SetTemp = st;
        if (double.TryParse(Get(8), out var sp)) d.SetPump = sp;
        if (bool.TryParse(Get(9), out var wet)) d.PumpIsWet = wet;
        if (double.TryParse(Get(10), out var stp)) d.SetTankPressure = stp;
        if (double.TryParse(Get(11), out var scp)) d.SetCellPressure = scp;
        if (double.TryParse(Get(12), out var mfr)) d.MainFlowRate = mfr;
        if (double.TryParse(Get(13), NumberStyles.Float, CultureInfo.InvariantCulture, out var pt))
            d.PressureToleranceBar = PressureTolerance.Normalize(pt);
        return d;
    }

    public static void Save(InfoData d, string path)
    {
        var lines = new[]
        {
            $"{d.SerialNo} ; Serial No",
            $"{d.OrgName} ; org_name (사용기관)",
            $"{d.Contact} ; contact (담당자)",
            $"{d.Email} ; email (이메일)",
            $"{d.Operator} ; operator (측정자)",
            $"{d.LastRawFileName} ; 마지막 작업한 결과 파일 이름",
            $"{d.LastRecipeName} ; Recipe Name 마지막 작업한 recipe 파일명",
            $"{d.SetTemp} ; Set Temperature (℃, SPT)",
            $"{d.SetPump} ; Set Pump (ml/M)",
            $"{d.PumpIsWet} ; Pump Dry/Wet(True=Wet)",
            $"{d.SetTankPressure} ; Set Tank Pressure (bar)",
            $"{d.SetCellPressure} ; Set Cell Pressure (bar)",
            $"{d.MainFlowRate} ; Main 화면 Flow Rate (ml/M, DT Pump SV와 독립)",
            $"{PressureTolerance.Normalize(d.PressureToleranceBar).ToString("0.0", CultureInfo.InvariantCulture)} ; Pressure Tolerance (bar, +/-)",
        };
        File.WriteAllLines(path, lines);
    }
}
