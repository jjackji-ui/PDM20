using PDM10.App.IO;
using Xunit;

namespace PDM10.App.Tests;

public class PidZonesFileTests
{
    [Fact]
    public void Load_MissingFile_CreatesDefaultsAndSavesFile()
    {
        var path = Path.Combine(Path.GetTempPath(), $"pidzones_{Guid.NewGuid():N}.txt");
        try
        {
            Assert.False(File.Exists(path));

            var data = PidZonesFile.Load(path);

            Assert.True(File.Exists(path));
            Assert.Equal(48, data.BoundaryB1);
            Assert.Equal(65, data.BoundaryB2);
            Assert.False(data.Zone1.IsTuned);
            Assert.False(data.Zone2.IsTuned);
            Assert.False(data.Zone3.IsTuned);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SaveThenLoad_RoundTripsAllFields()
    {
        var path = Path.Combine(Path.GetTempPath(), $"pidzones_{Guid.NewGuid():N}.txt");
        try
        {
            var original = new PidZonesData
            {
                BoundaryB1 = 45,
                BoundaryB2 = 62,
                Zone1 = new PidZoneEntryData { IsTuned = true, ProportionalBandRaw = 80, IntegralTimeSec = 120, DerivationTimeSec = 30 },
                Zone2 = new PidZoneEntryData { IsTuned = true, ProportionalBandRaw = 95, IntegralTimeSec = 150, DerivationTimeSec = 35 },
                Zone3 = new PidZoneEntryData { IsTuned = false, ProportionalBandRaw = 100, IntegralTimeSec = 0, DerivationTimeSec = 0 },
            };

            PidZonesFile.Save(original, path);
            var loaded = PidZonesFile.Load(path);

            Assert.Equal(original.BoundaryB1, loaded.BoundaryB1);
            Assert.Equal(original.BoundaryB2, loaded.BoundaryB2);
            Assert.Equal(original.Zone1.IsTuned, loaded.Zone1.IsTuned);
            Assert.Equal(original.Zone1.ProportionalBandRaw, loaded.Zone1.ProportionalBandRaw);
            Assert.Equal(original.Zone1.IntegralTimeSec, loaded.Zone1.IntegralTimeSec);
            Assert.Equal(original.Zone1.DerivationTimeSec, loaded.Zone1.DerivationTimeSec);
            Assert.Equal(original.Zone2.ProportionalBandRaw, loaded.Zone2.ProportionalBandRaw);
            Assert.Equal(original.Zone3.IsTuned, loaded.Zone3.IsTuned);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(48, 65, true)]   // 정상
    [InlineData(29, 65, false)]  // B1이 30 이하
    [InlineData(48, 48, false)]  // B1 == B2
    [InlineData(65, 48, false)]  // B1 > B2
    [InlineData(48, 80, false)]  // B2가 80 이상
    public void ValidateBoundaries_EnforcesOrderAndRange(double b1, double b2, bool expectedValid)
    {
        var ok = PidZonesFile.ValidateBoundaries(b1, b2, out var error);

        Assert.Equal(expectedValid, ok);
        if (!expectedValid) Assert.NotEmpty(error);
    }
}
