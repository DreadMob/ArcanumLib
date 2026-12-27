using System;
using ArcanumLib.Core;
using Vintagestory.API.Common;
using Xunit;

namespace ArcanumLib.Tests.Unit;

public class ArcanumServiceRegistryTests
{
    [Fact]
    public void Dispose_SameInstanceRegisteredUnderTwoInterfaces_DisposesOnce()
    {
        var registry = new ArcanumServiceRegistry();
        var service = new MultiInterfaceService();
        registry.Register<IServiceA>(service);
        registry.Register<IServiceB>(service);

        registry.Dispose();

        Assert.Equal(1, service.DisposeCount);
    }

    [Fact]
    public void Unregister_BothRegistrationsOfOneInstance_DisposesOnce()
    {
        var registry = new ArcanumServiceRegistry();
        var service = new MultiInterfaceService();
        registry.Register<IServiceA>(service);
        registry.Register<IServiceB>(service);

        registry.Unregister<IServiceA>();
        Assert.Equal(0, service.DisposeCount);   // still registered as IServiceB

        registry.Unregister<IServiceB>();
        Assert.Equal(1, service.DisposeCount);
    }

    [Fact]
    public void Unregister_ServiceThatUnregistersItselfOnDispose_DisposesOnce()
    {
        var registry = new ArcanumServiceRegistry();
        var service = new SelfUnregisteringService(registry);
        registry.Register(service);
        registry.Register<IServiceA>(service);

        // The pattern of a mod system that registers itself and unregisters both keys in Dispose.
        registry.Unregister<SelfUnregisteringService>();
        registry.Unregister<IServiceA>();

        Assert.Equal(1, service.DisposeCount);
        Assert.Null(registry.Get<IServiceA>());
    }

    [Fact]
    public void Register_ReplacingOneRegistrationOfAnInstanceStillRegisteredElsewhere_DoesNotDisposeIt()
    {
        var registry = new ArcanumServiceRegistry();
        var service = new MultiInterfaceService();
        registry.Register<IServiceA>(service);
        registry.Register<IServiceB>(service);

        registry.Register<IServiceA>(new MultiInterfaceService());

        Assert.Equal(0, service.DisposeCount);
        Assert.Same(service, registry.Get<IServiceB>());
    }

    [Fact]
    public void UnregisterInstance_OnlyRemovesTheGivenInstance()
    {
        var registry = new ArcanumServiceRegistry();
        var registered = new MultiInterfaceService();
        var other = new MultiInterfaceService();
        registry.Register<IServiceA>(registered);

        Assert.False(registry.UnregisterInstance<IServiceA>(other));
        Assert.Same(registered, registry.Get<IServiceA>());

        Assert.True(registry.UnregisterInstance<IServiceA>(registered));
        Assert.Null(registry.Get<IServiceA>());
        Assert.Equal(0, registered.DisposeCount);
    }

    [Fact]
    public void GetForSide_SingleplayerBothScopes_ReturnsTheCallersSide()
    {
        var registry = new ArcanumServiceRegistry();
        var client = new MultiInterfaceService();
        var server = new MultiInterfaceService();
        registry.Register<IServiceA>(server, ArcanumServiceScope.Server);
        registry.Register<IServiceA>(client, ArcanumServiceScope.Client);

        Assert.Same(client, registry.GetForSide<IServiceA>(EnumAppSide.Client));
        Assert.Same(server, registry.GetForSide<IServiceA>(EnumAppSide.Server));
        // The unscoped lookup keeps its order (Global, Server, Client, World).
        Assert.Same(server, registry.Get<IServiceA>());
    }

    [Fact]
    public void GetForSide_NeverReturnsTheOtherSidesInstance()
    {
        var registry = new ArcanumServiceRegistry();
        var server = new MultiInterfaceService();
        registry.Register<IServiceA>(server, ArcanumServiceScope.Server);

        Assert.Null(registry.GetForSide<IServiceA>(EnumAppSide.Client));
        Assert.Same(server, registry.Get<IServiceA>());
    }

    [Fact]
    public void GetForSide_FallsBackToGlobalThenWorld()
    {
        var registry = new ArcanumServiceRegistry();
        var world = new MultiInterfaceService();
        registry.Register<IServiceA>(world, ArcanumServiceScope.World);
        Assert.Same(world, registry.GetForSide<IServiceA>(EnumAppSide.Client));

        var global = new MultiInterfaceService();
        registry.Register<IServiceA>(global, ArcanumServiceScope.Global);
        Assert.Same(global, registry.GetForSide<IServiceA>(EnumAppSide.Client));

        var own = new MultiInterfaceService();
        registry.Register<IServiceA>(own, ArcanumServiceScope.Client);
        Assert.Same(own, registry.GetForSide<IServiceA>(EnumAppSide.Client));
    }

    [Fact]
    public void ScopedShutdown_PreservesSharedServiceUntilLastSideLeaves()
    {
        using var registry = new ArcanumServiceRegistry();
        var shared = new MultiInterfaceService();
        registry.Register<IServiceA>(shared, ArcanumServiceScope.Client);
        registry.Register<IServiceB>(shared, ArcanumServiceScope.Server);
        registry.Shutdown(ArcanumServiceScope.Server);
        Assert.Equal(0, shared.DisposeCount);
        Assert.Same(shared, registry.GetForSide<IServiceA>(EnumAppSide.Client));
        registry.Shutdown(ArcanumServiceScope.Client);
        Assert.Equal(1, shared.DisposeCount);
    }

    [Fact]
    public void DisposedRegistry_RejectsNewServicesBeforeCallingFactory()
    {
        var registry = new ArcanumServiceRegistry();
        registry.Dispose();
        Assert.Throws<ObjectDisposedException>(() => registry.Register(new object()));
        Assert.Throws<ObjectDisposedException>(() => registry.EnsureInitialized<object>(() => throw new Exception()));
    }

    private interface IServiceA { }

    private interface IServiceB { }

    private sealed class SelfUnregisteringService : IServiceA, IDisposable
    {
        private readonly ArcanumServiceRegistry _registry;
        public SelfUnregisteringService(ArcanumServiceRegistry registry) => _registry = registry;
        public int DisposeCount { get; private set; }

        public void Dispose()
        {
            DisposeCount++;
            _registry.Unregister<SelfUnregisteringService>();
            _registry.Unregister<IServiceA>();
        }
    }

    private sealed class MultiInterfaceService : IServiceA, IServiceB, IDisposable
    {
        public int DisposeCount { get; private set; }

        public void Dispose()
        {
            DisposeCount++;
        }
    }
}
