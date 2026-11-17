using System.Net.Sockets;
using NModbus;

namespace PDM10.App.Hardware;

// ARIO-C-MT (Modbus TCP 커플러) + AI02C2/DI04N/DO08N 슬롯 통신.
public class ArioTcpClient : IDisposable
{
    private TcpClient? _tcp;
    private IModbusMaster? _master;

    public bool IsConnected => _tcp?.Connected == true;

    public void Connect(string ipAddress, int port = ARIO.CMT.DefaultPort, int timeoutMs = 3000)
    {
        var tcp = new TcpClient();
        var connectTask = tcp.ConnectAsync(ipAddress, port);
        if (!connectTask.Wait(timeoutMs))
        {
            tcp.Close();
            throw new TimeoutException($"ARIO({ipAddress}:{port}) 연결 타임아웃");
        }
        _tcp = tcp;
        _master = new ModbusFactory().CreateMaster(tcp);
        _master.Transport.Retries = 0; // Rs485Bus.Open 참고 - 재시도로 인한 응답 지연 누적을 막기 위해 0으로 되돌림.
    }

    public void Disconnect()
    {
        _master?.Dispose();
        _master = null;
        _tcp?.Close();
        _tcp = null;
    }

    // AI02C2 : FC04 (Read Input Registers), CH1/CH2 raw count
    public (ushort ch1, ushort ch2) ReadAnalogInputsRaw()
    {
        var regs = Master.ReadInputRegisters(ARIO.CMT.UnitId, ARIO.AI02C2.REG_CH1, 2);
        return (regs[0], regs[1]);
    }

    // hw.md 환산식 : bar = (raw - RawAt4mA)/(RawAt20mA - RawAt4mA) * (20mA압력 - 4mA압력)
    public static double RawToBar(ushort raw)
    {
        double bar = (raw - ARIO.AI02C2.RawAt4mA) / (ARIO.AI02C2.RawAt20mA - ARIO.AI02C2.RawAt4mA)
                     * (ARIO.AI02C2.PressureAt20mA_bar - ARIO.AI02C2.PressureAt4mA_bar);
        // 사용자 요청 : 4mA 부근 센서 노이즈로 raw가 RawAt4mA보다 살짝 낮으면 미세한 음수(예: -0.0)가
        // 나와 화면에 "-0.0"으로 표기된다 - 압력은 음수가 될 수 없으므로 0으로 clamp한다.
        return Math.Max(0, Math.Round(bar, 2));
    }

    // DI04N : FC04, bit8~11 = P1~P4 (Emg/Door/PumpWaterCheck/예비)
    public ushort ReadDigitalInputsRaw() => Master.ReadInputRegisters(ARIO.CMT.UnitId, ARIO.DI04N.REG, 1)[0];

    // DO08N : FC06 (Write Single Register), bit8~15 = P1~P8
    public void WriteDigitalOutputsRaw(ushort value) => Master.WriteSingleRegister(ARIO.CMT.UnitId, ARIO.DO08N.REG, value);

    private IModbusMaster Master => _master ?? throw new InvalidOperationException("ARIO 미연결 상태입니다.");

    public void Dispose() => Disconnect();
}
