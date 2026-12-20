using ArcanumLib.Gui.Map;
using Xunit;

namespace ArcanumLib.Tests.Unit;

public class ChunkTerrainColorTests
{
    [Fact]
    public void ColorModeFollowsWorldOrIndividualPrivilege()
    {
        Assert.True(ChunkTerrainSource.UseBlockColors(true, null));
        Assert.True(ChunkTerrainSource.UseBlockColors(false, ["chat", "colorAccurateWorldmap"]));
        Assert.False(ChunkTerrainSource.UseBlockColors(false, ["chat"]));
        Assert.False(ChunkTerrainSource.UseBlockColors(false, null));
    }

    [Fact]
    public void CachedAndLivePixelsUseCairoChannelOrder()
    {
        Assert.Equal(0x127addU, ChunkTerrainSource.SwapRedBlue(0xffdd7a12U));
    }
}
