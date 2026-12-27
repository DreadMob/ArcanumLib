using ArcanumLib.Gui.Icons;
using ArcanumLib.Gui.Map;
using ArcanumLib.Hologram;
using ArcanumLib.Logging;
using Vintagestory.API.Client;
using Vintagestory.API.Common;

// Compile these optional policies against the public package. No global settings change on load.
public static class ExampleBudgets
{
    public static void ConfigureMap(GuiElementChunkGrid grid)
    {
        grid.MaxTerrainLookupsPerFrame = 32;
        grid.MaxTerrainRendersPerFrame = 4;
        grid.TerrainRequestIntervalMs = 750;
        grid.TerrainRebakeMs = 1500;
    }

    public static AreaHologramRenderer RegisterLabels(ICoreClientAPI capi)
        => new(capi, static be => be as IHologramTextSource, new HologramTextureOptions(),
            renderKey: "arcanumexample:labels")
        {
            OcclusionCheckIntervalMs = 500,
            CacheRefreshIntervalMs = 3000,
            CacheRefreshMoveThresholdBlocks = 16,
            MaxTextureRegensPerFrame = 2
        };

    public static void ConfigureSharedIcons(ICoreClientAPI capi)
        => ImageIconCache.Init(capi, missingRetryMs: 15000, maxMissing: 256);

    public static CategorizedLogger CreateLogger(ICoreAPI api)
        => new(api, new LogConfig
        {
            Mode = LogMode.Debug,
            FlushIntervalMs = 2000,
            DebugThrottleMs = 750,
            MaxDebugKeys = 512
        }, "arcanumexample");
}
