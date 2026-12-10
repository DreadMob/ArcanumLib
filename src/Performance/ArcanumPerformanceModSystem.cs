using ArcanumLib.Core;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace ArcanumLib.Performance;

/// <summary>
/// Consolidated lifecycle ModSystem for all performance/scheduling systems.
/// Starts and disposes <see cref="DeferredWorkService" />, <see cref="GameTimeScheduler" /> and
/// <see cref="StatCoalescingEngine" /> on the appropriate side.
/// </summary>
public class ArcanumPerformanceModSystem : ModSystem
{
    private IStatCoalescingEngine? _statCoalescing;
    private IGameTimeScheduler? _gameTimeScheduler;
    private IDeferredWorkService? _deferred;
    private EnumAppSide _side;

    /// <summary>
    /// Returns the execution order relative to other systems.
    /// </summary>
    /// <returns>The execution order value.</returns>
    public override double ExecuteOrder() => 0.1;

    /// <summary>
    /// Determines whether this system should load on the given side.
    /// </summary>
    /// <param name="forSide">The application side.</param>
    /// <returns><c>true</c> for all sides.</returns>
    public override bool ShouldLoad(EnumAppSide forSide) => true;

    /// <summary>
    /// Starts the client scheduler of the deferred work service visible to the client.
    /// <see cref="IDeferredWorkService"/> is owned and registered by <see cref="ArcanumLibModSystem"/>.
    /// </summary>
    /// <param name="capi">The client API.</param>
    public override void StartClientSide(ICoreClientAPI capi)
    {
        _side = EnumAppSide.Client;
        _deferred = ArcanumServices.GetForSide<IDeferredWorkService>(EnumAppSide.Client);
        _deferred?.Start(capi);
    }

    /// <summary>
    /// Starts the deferred work scheduler, game-time scheduler and stat coalescing engine on the server.
    /// <see cref="IDeferredWorkService"/> is owned and registered by <see cref="ArcanumLibModSystem"/>.
    /// </summary>
    /// <param name="sapi">The server API.</param>
    public override void StartServerSide(ICoreServerAPI sapi)
    {
        _side = EnumAppSide.Server;
        _deferred = ArcanumServices.GetForSide<IDeferredWorkService>(EnumAppSide.Server);
        _deferred?.Start(sapi);

        var gameTime = new GameTimeScheduler();
        _gameTimeScheduler = gameTime;
        gameTime.Start(sapi);
        ArcanumServices.Register(gameTime, ArcanumServiceScope.Server);
        ArcanumServices.Register<IGameTimeScheduler>(gameTime, ArcanumServiceScope.Server);

        var statCoalescing = new StatCoalescingEngine();
        _statCoalescing = statCoalescing;
        statCoalescing.Start(sapi);
        ArcanumServices.Register(statCoalescing, ArcanumServiceScope.Server);
        ArcanumServices.Register<IStatCoalescingEngine>(statCoalescing, ArcanumServiceScope.Server);
    }

    /// <summary>
    /// Stops the performance and scheduling systems of this side.
    /// <see cref="IDeferredWorkService"/> is owned by <see cref="ArcanumLibModSystem"/>; only this side's scheduler
    /// is stopped here, so in singleplayer the other side keeps its deferred work.
    /// </summary>
    public override void Dispose()
    {
        // Only the instances this side created (the client side of a singleplayer game created none),
        // each disposed exactly once.
        if (_statCoalescing != null)
        {
            Release<StatCoalescingEngine, IStatCoalescingEngine>(_statCoalescing);
            _statCoalescing = null;
        }

        if (_gameTimeScheduler != null)
        {
            Release<GameTimeScheduler, IGameTimeScheduler>(_gameTimeScheduler);
            _gameTimeScheduler = null;
        }

        _deferred?.Stop(_side);
        _deferred = null;
        base.Dispose();
    }

    private static void Release<TConcrete, TService>(TService owned)
        where TConcrete : class
        where TService : class, IDisposable
    {
        var registry = ArcanumRuntime.Current?.Services;
        if (owned is TConcrete concrete) registry?.UnregisterInstance(concrete, ArcanumServiceScope.Server);
        registry?.UnregisterInstance(owned, ArcanumServiceScope.Server);
        owned.Dispose();
    }
}
