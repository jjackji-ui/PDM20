using PDM10.App.Hardware;
using Xunit;

namespace PDM10.App.Tests;

public class PumpRpmConverterTests
{
    [Theory]
    [InlineData(0, 20)]
    [InlineData(25, 400)]
    [InlineData(50, 800)]
    [InlineData(100, 800)]
    public void MlPerMinToRpm_UsesCalibratedRangeAndClampsAt800Rpm(double requested, int expected)
    {
        Assert.Equal(expected, PumpRpmConverter.MlPerMinToRpm(requested));
    }
}
