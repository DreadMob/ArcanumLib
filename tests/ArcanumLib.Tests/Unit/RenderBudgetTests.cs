using ArcanumLib.Common;
using ArcanumLib.Gui.Map;
using ArcanumLib.Hologram;
using NSubstitute;
using Vintagestory.API.Client;

namespace ArcanumLib.Tests.Unit;

public class RenderBudgetTests
{
    [Fact]
    public void FirstVisibilityCheckIsImmediateAndRewindRestartsTheInterval()
    {
        WorldTimer timer = default;
        Assert.True(timer.TryStart(0, 1000));
        Assert.False(timer.TryStart(999, 1000));
        Assert.True(timer.TryStart(1000, 1000));
        Assert.True(timer.TryStart(1, 1000));
        Assert.False(timer.TryStart(1, 1000));
        Assert.True(timer.TryStart(2, 0));
        Assert.False(timer.TryStart(1001, 1000));
        Assert.True(timer.TryStart(1002, 1000));
    }

    [Fact]
    public void HologramSettingsArePerRenderer()
    {
        var client = Substitute.For<ICoreClientAPI>();
        var options = new HologramTextureOptions();
        using var single = new SingleHologramRenderer(client, Substitute.For<IHologramTextSource>(), options);
        using var area = new AreaHologramRenderer(client, _ => null, options);
        Assert.Equal(1, area.MaxTextureRegensPerFrame);
        Assert.Equal(2000, area.CacheRefreshIntervalMs);
        Assert.Equal(12, area.CacheRefreshMoveThresholdBlocks);
        Assert.Equal(1000, area.OcclusionCheckIntervalMs);
        area.OcclusionCheckIntervalMs = 250;
        Assert.Equal(1000, single.OcclusionCheckIntervalMs);
        Assert.Throws<ArgumentOutOfRangeException>(() => single.OcclusionCheckIntervalMs = -1);
        Assert.Throws<ArgumentOutOfRangeException>(() => area.MaxTextureRegensPerFrame = 0);
        Assert.Throws<ArgumentOutOfRangeException>(() => area.CacheRefreshMoveThresholdBlocks = 0);
        Assert.Throws<ArgumentOutOfRangeException>(() => area.CacheRefreshIntervalMs = 0);
    }

    [Fact]
    public void GridKeepsLegacyBudgetsAndRejectsAnUnserviceableQueue()
    {
        using var grid = new GuiElementChunkGrid(Substitute.For<ICoreClientAPI>(), ElementBounds.Fixed(0, 0, 100, 100));
        Assert.Equal(8, grid.MaxTerrainRendersPerFrame);
        Assert.Equal(int.MaxValue, grid.MaxTerrainLookupsPerFrame);
        Assert.Equal(500, grid.TerrainRequestIntervalMs);
        Assert.Equal(1000, grid.TerrainRebakeMs);
        grid.MaxTerrainLookupsPerFrame = 16;
        Assert.Throws<ArgumentOutOfRangeException>(() => grid.MaxTerrainLookupsPerFrame = 0);
        Assert.Equal(16, grid.MaxTerrainLookupsPerFrame);
        Assert.Throws<ArgumentOutOfRangeException>(() => grid.MaxTerrainRendersPerFrame = -1);
        Assert.Throws<ArgumentOutOfRangeException>(() => grid.TerrainRebakeMs = -1);
        Assert.Throws<ArgumentOutOfRangeException>(() => grid.TerrainRequestIntervalMs = 0);
    }
}
