using System.IO;

namespace PDM10.App.IO;

// \hwconfig.txt : 설비마다 달라지는 통신 대상 주소(userC_DT 설정 팝업에서 편집).
// hw.md: "IP 주소는 설비마다 다르게 할당되므로 상수로 정의하지 않음". info.pcs와 동일한 "값 ; 설명" 포맷.
// 사용자 요청 : 하드웨어 연결에 필요한 정보만 여기 남기고, Cell Volume은 recipe.rcp로, DT 화면
// SV들(SetTemp/SetPump/PumpIsWet/SetTankPressure/SetCellPressure)은 info.pcs로 옮겼다.
public class HwConfigData
{
    // ARIO-C-MT 매뉴얼 2.4 : 로터리 스위치 0x00(공장 출하 기본값)의 IP는 192.168.2.3.
    public string ArioIpAddress { get; set; } = "192.168.2.3";
    public int ArioPort { get; set; } = 502;
    public string Rs485ComPort { get; set; } = "COM3";
}

public static class HwConfigFile
{
    private static string StripComment(string line) => line.Split(';')[0].Trim();

    public static HwConfigData Load(string path)
    {
        if (!File.Exists(path))
        {
            var fresh = new HwConfigData();
            Save(fresh, path);
            return fresh;
        }

        var lines = File.ReadAllLines(path);
        string Get(int i) => i < lines.Length ? StripComment(lines[i]) : "";
        var d = new HwConfigData();
        if (Get(0) is { Length: > 0 } ip) d.ArioIpAddress = ip;
        if (int.TryParse(Get(1), out var port)) d.ArioPort = port;
        if (Get(2) is { Length: > 0 } com) d.Rs485ComPort = com;
        return d;
    }

    public static void Save(HwConfigData d, string path)
    {
        var lines = new[]
        {
            $"{d.ArioIpAddress} ; ARIO-C-MT IP 주소",
            $"{d.ArioPort} ; ARIO-C-MT Modbus TCP 포트",
            $"{d.Rs485ComPort} ; RS-485(TM2-22CB/DM420PR) COM 포트",
        };
        File.WriteAllLines(path, lines);
    }
}
