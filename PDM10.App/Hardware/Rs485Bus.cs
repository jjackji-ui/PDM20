using System.IO.Ports;
using NModbus;

namespace PDM10.App.Hardware;

// TM2-22CB(address 2)와 DM420PR(address 1)가 공유하는 RS-485 버스.
// agents.md: "두 통신이 충돌되지 않도록 순차적으로 명령을 수행" - 모든 명령을 lock으로 직렬화한다.
public class Rs485Bus : IDisposable
{
    private readonly object _gate = new();
    private SerialPort? _port;
    private IModbusSerialMaster? _master;

    public bool IsOpen => _port?.IsOpen == true;

    public void Open(string comPort)
    {
        // TM2-22CB/DM420PR 공용 설정(hw.md): 9600-8-N-1
        var port = new SerialPort(comPort, TM2_22CB.BaudRate, Parity.None, TM2_22CB.DataBits, StopBits.One)
        {
            ReadTimeout = 1000,
            WriteTimeout = 1000,
        };
        port.Open();
        _port = port;
        _master = new ModbusFactory().CreateRtuMaster(new SerialPortAdapter(port));
        // 사용자 보고 : 로딩 시 RS-485(온도컨트롤러) 연결에 5초가량 걸림 - NModbus는 요청이 실패(타임아웃
        // 등)하면 기본적으로 내부적으로 최대 3회 더 재시도한다(요청마다 SerialPort.ReadTimeout(1초)씩 더
        // 기다림 - 예: DM420PR/TM2-22CB 중 하나가 응답이 늦으면 그 확인 한 번에 최대 4초가 소요될 수 있음).
        // hw.md의 "통신 재시도(3회)" 정책은 이미 애플리케이션 레벨(CommPolicy.RetryCount,
        // _rs485ConsecutiveFailures)에서 구현되어 있으므로, NModbus 자체 재시도 횟수를 줄인다.
        // 사용자 보고로 Retries=0 -> 1로 한 번 올렸었으나(RS-485 연결이 통째로 끊긴 것으로 보여서),
        // 이후 실제로는 RS-485가 정상 연결되어 있었음이 확인됐고(PV 정상 폴링), 오히려 Retries=1로
        // 인해 응답이 느린/실패하는 레지스터마다 대기 시간이 2배가 되어 로딩·통신 파라미터 화면이
        // 눈에 띄게 느려졌다는 사용자 보고가 있었다. 다시 0으로 되돌린다 - hw.md의 재시도 정책은
        // 애플리케이션 레벨(CommPolicy.RetryCount)에서 이미 구현되어 있어 여기서 또 재시도할 필요가 없다.
        _master.Transport.Retries = 0;
    }

    public void Close()
    {
        _master?.Dispose();
        _master = null;
        _port?.Close();
        _port = null;
    }

    // 사용자 보고 : 한동안(온도 상승/튜닝 진행까지) 정상 통신하다가, 그 이후로는 매 요청이 똑같은
    // 단계에서 계속 실패했다 - RS-485 순간 오류(타임아웃 등) 한 번으로 응답이 늦게 도착하면, 그 남은
    // 바이트가 시리얼 포트 입력 버퍼에 그대로 남아 있다가 "다음" 요청의 응답과 섞여 프레임이 어긋나고,
    // 그 뒤로는 모든 요청이 계속 어긋난 채로 실패하는 전형적인 Modbus RTU 문제다(한 번 어긋나면 재시도로도
    // 회복이 안 됨 - 포트를 닫았다 열기 전까지는). 매 요청 전에 입력 버퍼를 비워, 직전 요청에서 남은
    // 찌꺼기가 다음 요청의 응답 해석에 섞여 들어가지 않게 한다.
    public ushort[] ReadHoldingRegisters(byte slaveId, ushort startAddress, ushort count)
    {
        lock (_gate) { _port?.DiscardInBuffer(); return Master.ReadHoldingRegisters(slaveId, startAddress, count); }
    }

    // Function 02 (Read Discrete Inputs) - Holding/Input Register 주소 공간과 별개. TM2-22CB의 CH1 LED(OUT)
    // 등 실제 출력 ON/OFF 상태를 읽는 데 쓴다(ref/MWA-TMC1-V2.2-KO_W.pdf 3.2절).
    public bool[] ReadInputStatus(byte slaveId, ushort startAddress, ushort count)
    {
        lock (_gate) { _port?.DiscardInBuffer(); return Master.ReadInputs(slaveId, startAddress, count); }
    }

    public ushort[] ReadInputRegisters(byte slaveId, ushort startAddress, ushort count)
    {
        lock (_gate) { _port?.DiscardInBuffer(); return Master.ReadInputRegisters(slaveId, startAddress, count); }
    }

    public void WriteSingleRegister(byte slaveId, ushort address, ushort value)
    {
        lock (_gate) { _port?.DiscardInBuffer(); Master.WriteSingleRegister(slaveId, address, value); }
    }

    private IModbusSerialMaster Master => _master ?? throw new InvalidOperationException("RS-485 포트 미연결 상태입니다.");

    public void Dispose() => Close();
}
