namespace PDM10.App.Hardware;

// 설비마다 달라지는 통신 대상 주소. hw.md: "IP 주소는 설비마다 다르게 할당되므로 상수로 정의하지 않음".
// App.xaml.cs가 시작 시 IO.HwConfigFile(hwconfig.txt)에서 초기값을 읽어 채우고,
// userC_DT 설정 팝업(AppState)에서 값을 바꾸면 같은 파일에 저장된다.
// 사용자 요청 : hwconfig.txt/HwConfig는 하드웨어 연결에 필요한 정보만 담당한다 - Cell Volume은
// Rcp 화면 소속(recipe.rcp)으로, DT 화면 SV들(SetTemp 등)은 info.pcs로 옮겼다.
public static class HwConfig
{
    // ARIO-C-MT 매뉴얼(MTO-ARIOCMTU1) 2.4 IP 주소 설정 : 로터리 스위치 0x00(공장 출하 기본값) = 192.168.2.3.
    // 로터리 스위치를 0x01~0xFF로 바꾸면 192.168.2.1~192.168.2.255 중 하나가 되므로, 실제 유닛의 스위치
    // 위치에 맞는 IP를 userC_DT 설정 팝업에서 지정해야 한다. 여기 기본값은 "스위치 미조정(공장 출하)" 상태다.
    public static string ArioIpAddress { get; set; } = "192.168.2.3";
    public static int ArioPort { get; set; } = ARIO.CMT.DefaultPort;
    public static string Rs485ComPort { get; set; } = "COM3";
}
