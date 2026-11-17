using PDM10.App.ViewModels;
using PDM10.App.IO;
using Xunit;

namespace PDM10.App.Tests;

public class CellInfoFormatterTests
{
    [Fact]
    public void FormatCellInfo_AddsDiameterAndGasVolumeLabelsToSlashCommaValues()
    {
        string content = string.Join(Environment.NewLine,
            "PDM-50 / 44.04, 39.93",
            "Tube / 0, 2.85",
            "Manual");

        string formatted = RcpViewModel.FormatCellInfo(content);

        Assert.Equal(string.Join(Environment.NewLine,
            "PDM-50 / MBR Diameter: 44.04mm, Gas Volume: 39.93ml",
            "Tube / MBR Diameter: 0mm, Gas Volume: 2.85ml",
            "Manual"), formatted);
    }

    [Fact]
    public void FormatCellInfo_LeavesNonNumericRowsUnchanged()
    {
        const string content = "PDM-50 / 44.04, unknown";

        Assert.Equal(content, RcpViewModel.FormatCellInfo(content));
    }

    [Fact]
    public void ParseCellTypePresets_ExtractsNameDiameterAndGasVolumeAndIgnoresManual()
    {
        string content = string.Join(Environment.NewLine,
            "PDM-50 / 44.04, 39.93",
            "Tube / 0, 2.85",
            "Manual");

        var presets = RcpViewModel.ParseCellTypePresets(content);

        Assert.Collection(presets,
            preset =>
            {
                Assert.Equal("PDM-50", preset.Name);
                Assert.Equal(44.04, preset.DiameterMm);
                Assert.Equal(39.93, preset.GasVolumeMl);
            },
            preset =>
            {
                Assert.Equal("Tube", preset.Name);
                Assert.Equal(0, preset.DiameterMm);
                Assert.Equal(2.85, preset.GasVolumeMl);
            });
    }

    [Fact]
    public void RecipeFile_LoadsSavedCellTypeSelection()
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, string.Join(Environment.NewLine,
                "Recipe Name,Test",
                "Cell Type,PDM-50",
                "MBR Thickness,2",
                "MBR Diameter,44.04",
                "Cell Volume,0.03993",
                "Material Name,Nafion",
                "",
                "EOF"));

            var recipe = RecipeFile.Load(path);

            Assert.Equal("PDM-50", recipe.CellType);
            Assert.Equal(44.04, recipe.DiameterMm);
            Assert.Equal(0.03993, recipe.CellVolumeDm3);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RecipeFile_LoadsLegacyRecipeWithoutCellType()
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, string.Join(Environment.NewLine,
                "Recipe Name,Legacy",
                "MBR Thickness,2",
                "MBR Diameter,44.04",
                "Cell Volume,0.03993",
                "Material Type,Nafion",
                "",
                "EOF"));

            var recipe = RecipeFile.Load(path);

            Assert.Equal("", recipe.CellType);
            Assert.Equal("Nafion", recipe.MaterialType);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
