using System;
using ArcanumLib.Core;
using ArcanumLib.Performance;
using NSubstitute;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Xunit;

namespace ArcanumLib.Tests.Unit;

[Collection("ArcanumServices")]
public class ArcanumPerformanceModSystemTests : IDisposable
{
    public ArcanumPerformanceModSystemTests()
    {
        ArcanumRuntime.Activate();
    }

    public void Dispose()
    {
        ArcanumRuntime.Current?.Dispose();
    }

    [Fact]
    public void StartServerSide_RegistersGameTimeAndStatServicesAndStartsDeferredWork()
    {
        var sapi = CreateSapi();
        RegisterDeferredWorkService();

        var system = new ArcanumPerformanceModSystem();
        system.StartServerSide(sapi);

        Assert.NotNull(ArcanumServices.Get<IGameTimeScheduler>(ArcanumServiceScope.Server));
        Assert.NotNull(ArcanumServices.Get<GameTimeScheduler>(ArcanumServiceScope.Server));

        Assert.NotNull(ArcanumServices.Get<IStatCoalescingEngine>(ArcanumServiceScope.Server));
        Assert.NotNull(ArcanumServices.Get<StatCoalescingEngine>(ArcanumServiceScope.Server));
    }

    [Fact]
    public void StartClientSide_StartsDeferredWorkClient()
    {
        var capi = CreateCapi();
        var deferred = Substitute.For<IDeferredWorkService>();
        ArcanumServices.Register(deferred);

        var system = new ArcanumPerformanceModSystem();
        system.StartClientSide(capi);

        deferred.Received(1).Start(capi);
    }

    [Fact]
    public void Dispose_UnregistersGameTimeAndStatServices()
    {
        var sapi = CreateSapi();
        RegisterDeferredWorkService();

        var system = new ArcanumPerformanceModSystem();
        system.StartServerSide(sapi);
        system.Dispose();

        Assert.Null(ArcanumServices.Get<IGameTimeScheduler>(ArcanumServiceScope.Server));
        Assert.Null(ArcanumServices.Get<GameTimeScheduler>(ArcanumServiceScope.Server));
        Assert.Null(ArcanumServices.Get<IStatCoalescingEngine>(ArcanumServiceScope.Server));
        Assert.Null(ArcanumServices.Get<StatCoalescingEngine>(ArcanumServiceScope.Server));
    }

    [Fact]
    public void Singleplayer_ClientStartsAndStopsOnlyTheClientScopedDeferredWork()
    {
        var serverDeferred = Substitute.For<IDeferredWorkService>();
        var clientDeferred = Substitute.For<IDeferredWorkService>();
        ArcanumServices.Register(serverDeferred, ArcanumServiceScope.Server);
        ArcanumServices.Register(clientDeferred, ArcanumServiceScope.Client);
        var capi = CreateCapi();

        var clientSystem = new ArcanumPerformanceModSystem();
        clientSystem.StartClientSide(capi);
        clientSystem.Dispose();

        clientDeferred.Received(1).Start(capi);
        clientDeferred.Received(1).Stop(EnumAppSide.Client);
        serverDeferred.DidNotReceiveWithAnyArgs().Start(default!);
        serverDeferred.DidNotReceive().Stop();
        serverDeferred.DidNotReceiveWithAnyArgs().Stop(default);
    }

    [Fact]
    public void Singleplayer_ClientDispose_LeavesTheServersServicesRunning()
    {
        var sapi = CreateSapi();
        var deferred = new DeferredWorkService();
        ArcanumServices.Register(deferred, ArcanumServiceScope.Server);
        ArcanumServices.Register<IDeferredWorkService>(deferred, ArcanumServiceScope.Server);
        ArcanumServices.Register(deferred, ArcanumServiceScope.Client);
        ArcanumServices.Register<IDeferredWorkService>(deferred, ArcanumServiceScope.Client);

        var serverSystem = new ArcanumPerformanceModSystem();
        serverSystem.StartServerSide(sapi);
        var clientSystem = new ArcanumPerformanceModSystem();
        clientSystem.StartClientSide(CreateCapi());

        deferred.Server.Schedule("server-work", () => { }, 1000);
        clientSystem.Dispose();

        Assert.True(deferred.Server.IsPending("server-work"));
        Assert.NotNull(ArcanumServices.Get<IStatCoalescingEngine>(ArcanumServiceScope.Server));
        Assert.NotNull(ArcanumServices.Get<IGameTimeScheduler>(ArcanumServiceScope.Server));

        serverSystem.Dispose();
        Assert.False(deferred.Server.IsPending("server-work"));
        Assert.Null(ArcanumServices.Get<IStatCoalescingEngine>(ArcanumServiceScope.Server));
    }

    [Fact]
    public void Singleplayer_BothSidesShareOneDeferredWorkService()
    {
        var registry = ArcanumRuntime.Current!.Services;
        var server = ArcanumLibModSystem.SharedDeferredWorkService(registry, ArcanumServiceScope.Server);
        registry.Register(server, ArcanumServiceScope.Server);

        var client = ArcanumLibModSystem.SharedDeferredWorkService(registry, ArcanumServiceScope.Client);

        Assert.Same(server, client);
    }

    [Fact]
    public void GetFor_ResolvesTheApisSide()
    {
        var server = Substitute.For<IDeferredWorkService>();
        var client = Substitute.For<IDeferredWorkService>();
        ArcanumServices.Register(server, ArcanumServiceScope.Server);
        ArcanumServices.Register(client, ArcanumServiceScope.Client);

        Assert.Same(client, ArcanumServices.GetFor<IDeferredWorkService>(CreateCapi()));
        Assert.Same(server, ArcanumServices.GetFor<IDeferredWorkService>(CreateSapi()));
        Assert.Same(server, ArcanumServices.GetFor<IDeferredWorkService>(null));
    }

    private static void RegisterDeferredWorkService()
    {
        var d = new DeferredWorkService();
        ArcanumServices.Register(d);
        ArcanumServices.Register<IDeferredWorkService>(d);
    }

    private static ICoreServerAPI CreateSapi()
    {
        var sapi = Substitute.For<ICoreServerAPI>();
        sapi.Event.Returns(Substitute.For<IServerEventAPI>());
        sapi.Logger.Returns(Substitute.For<ILogger>());
        sapi.World.Returns(Substitute.For<IServerWorldAccessor>());
        return sapi;
    }

    private static ICoreClientAPI CreateCapi()
    {
        var capi = Substitute.For<ICoreClientAPI>();
        capi.Event.Returns(Substitute.For<IClientEventAPI>());
        capi.Logger.Returns(Substitute.For<ILogger>());
        capi.World.Returns(Substitute.For<IClientWorldAccessor>());
        return capi;
    }
}
