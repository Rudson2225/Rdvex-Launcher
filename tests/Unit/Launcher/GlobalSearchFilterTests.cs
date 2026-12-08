using Rdvex.Launcher.Desktop.ViewModels;

namespace Rdvex.UnitTests.Launcher;

public class GlobalSearchFilterTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Matches_QueryVazia_RetornaTrue(string? query)
    {
        Assert.True(GlobalSearchFilter.Matches("All the Mods 9", "1.20.1", "fabric", query));
    }

    [Fact]
    public void Matches_NomeCaseInsensitive_RetornaTrue()
    {
        Assert.True(GlobalSearchFilter.Matches("All the Mods 9", "1.20.1", "fabric", "all the MODS"));
    }

    [Fact]
    public void Matches_Versao_RetornaTrue()
    {
        Assert.True(GlobalSearchFilter.Matches("Pack", "1.20.1", "fabric", "1.20"));
    }

    [Fact]
    public void Matches_LoaderCaseInsensitive_RetornaTrue()
    {
        Assert.True(GlobalSearchFilter.Matches("Pack", "1.20.1", "Fabric", "fabr"));
    }

    [Fact]
    public void Matches_SemCorrespondencia_RetornaFalse()
    {
        Assert.False(GlobalSearchFilter.Matches("Pack", "1.20.1", "fabric", "neoforge"));
    }

    [Fact]
    public void Matches_CamposNulos_RetornaFalse()
    {
        Assert.False(GlobalSearchFilter.Matches(null, null, null, "pack"));
    }
}
