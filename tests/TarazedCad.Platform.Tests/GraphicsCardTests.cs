using TarazedCad.Platform.Win32;
using TarazedCad.Testing;

/// <summary>
/// The graphics card setting: the text Windows keeps for a program ("GpuPreference=2;"), read and written without
/// disturbing what else is in it. (The registry and the cards themselves are Windows' and are not touched here; on
/// any other system the setting does nothing and says so.)
/// </summary>
public static class GraphicsCardTests
{
    [Test]
    public static void ThePreferenceTextIsReadAndWrittenAroundWhatElseIsInIt()
    {
        Assert.Equal(GraphicsCardChoice.Any, GraphicsCards.Parse(null));
        Assert.Equal(GraphicsCardChoice.Any, GraphicsCards.Parse(""));
        Assert.Equal(GraphicsCardChoice.Any, GraphicsCards.Parse("GpuPreference=0;"));
        Assert.Equal(GraphicsCardChoice.PowerSaving, GraphicsCards.Parse("GpuPreference=1;"));
        Assert.Equal(GraphicsCardChoice.HighPerformance, GraphicsCards.Parse("GpuPreference=2;"));
        Assert.Equal(GraphicsCardChoice.HighPerformance, GraphicsCards.Parse("AutoHDREnable=1; gpupreference = 2 ;"));
        // (A value this program does not know, one of Windows' later ones: no choice of ours.)
        Assert.Equal(GraphicsCardChoice.Any, GraphicsCards.Parse("GpuPreference=1073741824;SpecificAdapter=4318&7809;"));

        Assert.Equal("GpuPreference=2;", GraphicsCards.With(null, GraphicsCardChoice.HighPerformance));
        Assert.Equal("GpuPreference=1;", GraphicsCards.With("GpuPreference=2;", GraphicsCardChoice.PowerSaving));
        Assert.Equal("AutoHDREnable=1;SwapEffectUpgradeEnable=1;GpuPreference=0;", GraphicsCards.With("AutoHDREnable=1;GpuPreference=2;SwapEffectUpgradeEnable=1;", GraphicsCardChoice.Any));
        foreach (var choice in new[] { GraphicsCardChoice.Any, GraphicsCardChoice.PowerSaving, GraphicsCardChoice.HighPerformance })
            Assert.Equal(choice, GraphicsCards.Parse(GraphicsCards.With("AutoHDREnable=0;", choice)));
    }

    [Test]
    public static void OffWindowsTheSettingAsksForNothing()
    {
        if (GraphicsCards.IsSupported) { Assert.Skip("this is Windows: the setting is live here"); return; }
        Assert.Equal(GraphicsCardChoice.Any, GraphicsCards.Stored("/usr/bin/TarazedCad"));
        Assert.False(GraphicsCards.Store("/usr/bin/TarazedCad", GraphicsCardChoice.HighPerformance));
        Assert.Equal(0, GraphicsCards.Names().Count);
        Assert.Equal((null, null), GraphicsCards.ByPreference());
        Assert.Equal("power-saving=\nhigh-performance=\n", GraphicsCards.Report());
    }
}
