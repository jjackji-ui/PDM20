using PDM10.App.Hardware;
using Xunit;

namespace PDM10.App.Tests;

public class PressureConversionTests
{
    [Theory]
    [InlineData(4000, 0.0)]
    [InlineData(12000, 5.0)]
    [InlineData(20000, 10.0)]
    public void RawToBar_ConvertsFourToTwentyMilliampToZeroToTenBar(ushort raw, double expectedBar)
    {
        Assert.Equal(expectedBar, ArioTcpClient.RawToBar(raw));
    }
}
