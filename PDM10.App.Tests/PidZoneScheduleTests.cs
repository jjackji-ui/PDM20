using PDM10.App.Hardware;
using Xunit;

namespace PDM10.App.Tests;

public class PidZoneScheduleTests
{
    [Theory]
    [InlineData(30, 0)]
    [InlineData(47.9, 0)]
    [InlineData(48, 0)]   // 경계값 자체는 하위 구간
    [InlineData(48.1, 1)]
    [InlineData(64.9, 1)]
    [InlineData(65, 1)]
    [InlineData(65.1, 2)]
    [InlineData(71.9, 2)]
    [InlineData(72, 2)]
    [InlineData(72.1, 3)]
    [InlineData(80, 3)]
    [InlineData(20, 0)]   // 30 미만은 클램프되어 구간0
    [InlineData(90, 3)]   // 80 초과는 클램프되어 구간3
    public void ResolveZoneIndex_UsesDefaultBoundaries(double tempC, int expectedZone)
    {
        PidZoneSchedule.BoundaryB1 = 48;
        PidZoneSchedule.BoundaryB2 = 65;
        PidZoneSchedule.BoundaryB3 = 72;

        Assert.Equal(expectedZone, PidZoneSchedule.ResolveZoneIndex(tempC));
    }

    [Fact]
    public void RepresentativeTempFor_ReturnsMidpointOfEachZone()
    {
        PidZoneSchedule.BoundaryB1 = 48;
        PidZoneSchedule.BoundaryB2 = 65;
        PidZoneSchedule.BoundaryB3 = 72;

        Assert.Equal(39.0, PidZoneSchedule.RepresentativeTempFor(0));
        Assert.Equal(56.5, PidZoneSchedule.RepresentativeTempFor(1));
        Assert.Equal(68.5, PidZoneSchedule.RepresentativeTempFor(2));
        Assert.Equal(76.0, PidZoneSchedule.RepresentativeTempFor(3));
    }

    [Fact]
    public void Zones_HasExactlyFourEntries()
    {
        Assert.Equal(4, PidZoneSchedule.Zones.Length);
    }
}
