using System.IO.Ports;
using NModbus.IO;

namespace PDM10.App.Hardware;

// SerialPort -> NModbus.IO.IStreamResource 어댑터 (NModbus 패키지에 기본 제공되지 않아 직접 구현)
public class SerialPortAdapter(SerialPort port) : IStreamResource
{
    public int InfiniteTimeout => SerialPort.InfiniteTimeout;

    public int ReadTimeout
    {
        get => port.ReadTimeout;
        set => port.ReadTimeout = value;
    }

    public int WriteTimeout
    {
        get => port.WriteTimeout;
        set => port.WriteTimeout = value;
    }

    public void DiscardInBuffer() => port.DiscardInBuffer();

    public int Read(byte[] buffer, int offset, int count) => port.Read(buffer, offset, count);

    public void Write(byte[] buffer, int offset, int count) => port.Write(buffer, offset, count);

    public void Dispose() => port.Dispose();
}
