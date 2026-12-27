using System;
using ArcanumLib.Core;
using ArcanumLib.Events;
using ArcanumLib.Gui.Map;
using ArcanumLib.Persistence;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

public sealed class ExampleSystem : ModSystem
{
    public sealed class Settings
    {
        public int Limit { get; set; } = 12;
    }

    public sealed record Ready(int Limit) : IEvent;

    public override void StartServerSide(ICoreServerAPI api)
    {
        var config = new ModConfig<Settings>(api, "arcanumexample.json",
            validate: settings => settings.Limit > 0);
        var result = config.Load();
        if (!result.IsSuccess) throw new InvalidOperationException(result.Message);

        var bus = ArcanumServices.GetFor<IEventBusService>(api)
            ?? throw new InvalidOperationException("ArcanumLib server event bus unavailable");
        using var subscription = bus.Subscribe<Ready>(e =>
            api.Logger.Notification("[ArcanumExample] Ready with limit {0}", e.Limit));
        bus.Publish(new Ready(config.Current.Limit));
    }

    private ChunkTerrainSource? terrain;

    public override void StartClientSide(ICoreClientAPI api)
    {
        terrain = new ChunkTerrainSource(api, maxCached: 512, retryMissingMs: 2000);
    }

    public override void Dispose()
    {
        terrain?.Dispose();
        terrain = null;
        base.Dispose();
    }
}
