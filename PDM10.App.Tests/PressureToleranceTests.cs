using PDM10.App.Calc;
using PDM10.App.IO;
using Xunit;

namespace PDM10.App.Tests;

public class PressureToleranceTests
{
    [Theory]
    [InlineData(0.0, 0.1)]
    [InlineData(0.3, 0.3)]
    [InlineData(0.56, 0.5)]
    public void Normalize_ClampsToleranceToSupportedRange(double value, double expected)
    {
        Assert.Equal(expected, PressureTolerance.Normalize(value));
    }

    [Fact]
    public void Normalize_UsesDefaultForNonFiniteValues()
    {
        Assert.Equal(PressureTolerance.DefaultBar, PressureTolerance.Normalize(double.NaN));
        Assert.Equal(PressureTolerance.DefaultBar, PressureTolerance.Normalize(double.PositiveInfinity));
    }

    [Fact]
    public void WindowAround_UsesConfiguredToleranceAndDoesNotReturnNegativePressure()
    {
        Assert.Equal((7.7, 8.3), PressureTolerance.WindowAround(8.0, 0.3));
        Assert.Equal((0.0, 0.4), PressureTolerance.WindowAround(0.1, 0.3));
    }

    [Fact]
    public void InfoFile_PersistsToleranceAndDefaultsWhenReadingLegacyFile()
    {
        string directory = Path.Combine(Path.GetTempPath(), "PDM10-PressureTolerance-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string currentPath = Path.Combine(directory, "info.pcs");
            InfoFile.Save(new InfoData { PressureToleranceBar = 0.4 }, currentPath);
            Assert.Equal(0.4, InfoFile.Load(currentPath).PressureToleranceBar);

            string legacyPath = Path.Combine(directory, "legacy.pcs");
            File.WriteAllLines(legacyPath, Enumerable.Repeat("", 13));
            Assert.Equal(PressureTolerance.DefaultBar, InfoFile.Load(legacyPath).PressureToleranceBar);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
