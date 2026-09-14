namespace PDM10.App.Services;

// hw.md : ARIO Modbus TCP / TM2-22CB·DM420PR RS-485 통신 계층 연결 상태.
// 실제 연결 시도/폴링은 HardwareCommunicationService가 담당하고, 여기서는 그 결과만 노출한다.
// Work Start 시 이 값이 false면 시뮬레이션 진행 여부를 사용자에게 묻는다.
public static class HardwareService
{
    public static bool IsConnected => HardwareCommunicationService.Instance.IsConnected;
}
