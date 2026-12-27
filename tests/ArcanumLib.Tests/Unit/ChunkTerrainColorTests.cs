using ArcanumLib.Gui.Map;
using NSubstitute;
using Vintagestory.API.Client;
using Xunit;

namespace ArcanumLib.Tests.Unit;

public class ChunkTerrainColorTests
{
    [Fact]
    public void LookupBudgetAndNegativeCacheAreBounded()
    {
        var api = Substitute.For<ICoreClientAPI>();
        var blocks = api.World.BlockAccessor;
        blocks.MapSizeY.Returns(32);
        using var terrain = new ChunkTerrainSource(api, maxCached: 1, retryMissingMs: 100);
        terrain.Request(1, 1);
        terrain.Request(2, 1);
        terrain.Process(0, 1);
        blocks.Received(1).GetChunk(1, 0, 1);
        blocks.DidNotReceive().GetChunk(2, 0, 1);
        terrain.Request(1, 1); // still suppressed
        terrain.Process(0);
        blocks.Received(1).GetChunk(1, 0, 1);
        blocks.Received(1).GetChunk(2, 0, 1);
        terrain.Request(1, 1); // evicted by second miss
        terrain.Process(0);
        blocks.Received(2).GetChunk(1, 0, 1);
        api.ElapsedMilliseconds.Returns(100L);
        terrain.Request(1, 1);
        terrain.Process(0);
        blocks.Received(3).GetChunk(1, 0, 1);
    }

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
