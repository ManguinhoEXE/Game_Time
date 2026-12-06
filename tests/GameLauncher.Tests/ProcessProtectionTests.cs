using GameLauncher.Runtime.Services;

namespace GameLauncher.Tests;

/// <summary>
/// La kill-list del Modo Boost no puede tocar nunca procesos del sistema,
/// launchers de tiendas o antivirus (regresión F0.1).
/// </summary>
public class ProcessProtectionTests
{
    [Theory]
    [InlineData("svchost")]
    [InlineData("svchost.exe")]
    [InlineData("System")]
    [InlineData("winlogon")]
    [InlineData("csrss")]
    [InlineData("lsass")]
    [InlineData("services")]
    [InlineData("dwm")]
    [InlineData("Registry")]
    public void IsSystemCritical_ProtegeProcesosDelSistema(string name)
    {
        Assert.True(ProcessProtection.IsSystemCritical(name));
    }

    [Fact]
    public void IsSystemCritical_NoProtegeProcesosNormales()
    {
        Assert.False(ProcessProtection.IsSystemCritical("chrome"));
        Assert.False(ProcessProtection.IsSystemCritical("discord"));
        Assert.False(ProcessProtection.IsSystemCritical("notepad"));
    }

    [Theory]
    [InlineData("steamwebhelper")]   // matarlo rompe la biblioteca de Steam
    [InlineData("steam")]
    [InlineData("epicgameslauncher")]
    [InlineData("epicwebhelper")]
    [InlineData("upc")]              // Ubisoft Connect
    [InlineData("battle.net")]
    [InlineData("msmpeng")]          // Defender
    [InlineData("avastui")]
    public void IsExcludedFromBoost_ProtegeLaunchersYAntivirus(string name)
    {
        Assert.True(ProcessProtection.IsExcludedFromBoost(name));
    }

    [Fact]
    public void IsProcessEssential_NuncaIncluyeProcesosCriticos()
    {
        // Barrera doble: aunque alguien meta "svchost" en la kill-list, no muere
        Assert.True(GameBoostService.IsProcessEssential("svchost"));
    }
}
