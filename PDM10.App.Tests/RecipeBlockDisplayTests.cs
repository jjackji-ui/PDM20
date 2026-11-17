using PDM10.App.ViewModels;
using Xunit;

namespace PDM10.App.Tests;

public class RecipeBlockDisplayTests
{
    [Fact]
    public void TabWidth_MatchesCellTypeComboBoxWidthOnlyForActiveBlock()
    {
        var block = new RecipeBlockDisplay();

        Assert.True(double.IsNaN(block.TabWidth));

        block.IsActive = true;
        Assert.Equal(152, block.TabWidth);

        block.IsActive = false;
        Assert.True(double.IsNaN(block.TabWidth));
    }
}
