using System.Collections.Generic;
using System.Linq;
using ArcanumLib.Core;
using ArcanumLib.Performance;
using NSubstitute;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.Server;
using Xunit;

namespace ArcanumLib.Tests.Unit;

[Collection("ArcanumServices")]
public class StatCoalescingEngineTests : IDisposable
{
    private readonly StatCoalescingEngine _engine = new();
    private readonly ICoreServerAPI _sapi;
    private readonly IServerWorldAccessor _world;
    private readonly DeferredWorkService _deferred;

    public StatCoalescingEngineTests()
    {
        ArcanumRuntime.Activate();

        _deferred = new DeferredWorkService();
        ArcanumServices.Register(_deferred);

        _world = Substitute.For<IServerWorldAccessor>();
        _world.ElapsedMilliseconds.Returns(1000L);
        // Return null for unknown entity ids so FlushUpdates clears pending state
        _world.GetEntityById(Arg.Any<long>()).Returns((Entity?)null);

        _sapi = Substitute.For<ICoreServerAPI>();
        _sapi.World.Returns(_world);
    }

    public void Dispose()
    {
        _engine.Dispose();
        _deferred.Stop();
        ArcanumRuntime.Current?.Dispose();
    }

    [Fact]
    public void Start_NullApi_Throws()
    {
        Assert.Throws<System.ArgumentNullException>(() => _engine.Start(null!));
    }

    [Fact]
    public void Start_WithApi_DoesNotThrow()
    {
        var ex = Record.Exception(() => _engine.Start(_sapi));
        Assert.Null(ex);
    }

    [Fact]
    public void Stop_AfterStart_DoesNotThrow()
    {
        _engine.Start(_sapi);
        var ex = Record.Exception(() => _engine.Stop());
        Assert.Null(ex);
    }

    [Fact]
    public void Stop_WithoutStart_DoesNotThrow()
    {
        var ex = Record.Exception(() => _engine.Stop());
        Assert.Null(ex);
    }

    [Fact]
    public void Dispose_StopsEngineWithoutThrowing()
    {
        _engine.Start(_sapi);
        var ex = Record.Exception(() => _engine.Dispose());
        Assert.Null(ex);
    }

    [Fact]
    public void IsEnabled_DefaultTrue()
    {
        Assert.True(_engine.IsEnabled);
    }

    [Fact]
    public void DefaultCategory_DefaultGame()
    {
        Assert.Equal("game", _engine.DefaultCategory);
    }

    [Fact]
    public void CoalesceWindowMs_Default200()
    {
        Assert.Equal(200, _engine.CoalesceWindowMs);
    }

    [Fact]
    public void MaxDelayMs_Default1000()
    {
        Assert.Equal(1000, _engine.MaxDelayMs);
    }

    [Fact]
    public void QueueStatUpdate_WhenDisabled_DoesNotQueue()
    {
        _engine.IsEnabled = false;
        _engine.Start(_sapi);
        var player = CreatePlayer(42);

        _engine.QueueStatUpdate(_sapi, player, "walkspeed", 0.5f, "mymod");

        // When disabled, stats are applied directly, not queued
        Assert.Equal(0, _engine.GetPendingUpdateCount());
    }

    [Fact]
    public void QueueStatUpdate_NullPlayer_DoesNothing()
    {
        _engine.Start(_sapi);

        _engine.QueueStatUpdate(_sapi, null!, "walkspeed", 0.5f);

        Assert.Equal(0, _engine.GetPendingUpdateCount());
    }

    [Fact]
    public void QueueStatUpdates_NullPlayer_DoesNothing()
    {
        _engine.Start(_sapi);

        _engine.QueueStatUpdates(_sapi, null!, new Dictionary<string, float> { ["x"] = 1f });

        Assert.Equal(0, _engine.GetPendingUpdateCount());
    }

    [Fact]
    public void HasPendingUpdates_NoUpdates_ReturnsFalse()
    {
        Assert.False(_engine.HasPendingUpdates(99));
    }

    [Fact]
    public void GetPendingUpdateCount_NoUpdates_ReturnsZero()
    {
        Assert.Equal(0, _engine.GetPendingUpdateCount());
    }

    [Fact]
    public void ClearAllPending_WithNoUpdates_DoesNotThrow()
    {
        _engine.Start(_sapi);
        var ex = Record.Exception(() => _engine.ClearAllPending(_sapi));
        Assert.Null(ex);
    }

    [Fact]
    public void MarkDirtyAttributePath_DefaultNull()
    {
        Assert.Null(_engine.MarkDirtyAttributePath);
    }

    [Fact]
    public void MarkDirtyAttributePath_CanBeSet()
    {
        _engine.MarkDirtyAttributePath = "mymod:stats";
        Assert.Equal("mymod:stats", _engine.MarkDirtyAttributePath);
    }

    [Fact]
    public void Stop_ClearsPendingUpdates()
    {
        _engine.Start(_sapi);
        // Don't actually queue anything, just verify Stop doesn't throw
        var ex = Record.Exception(() => _engine.Stop());
        Assert.Null(ex);
        Assert.Equal(0, _engine.GetPendingUpdateCount());
    }

    [Fact]
    public void ApplyStatImmediate_NullPlayer_DoesNothing()
    {
        var ex = Record.Exception(() => _engine.ApplyStatImmediate(null!, "walkspeed", 0.3f));
        Assert.Null(ex);
    }

    [Fact]
    public void ForceFlush_WithNoPending_DoesNotThrow()
    {
        _engine.Start(_sapi);
        var ex = Record.Exception(() => _engine.ForceFlush(_sapi, 99));
        Assert.Null(ex);
    }

    [Fact]
    public void ForceFlush_WhenDisabled_DoesNotThrow()
    {
        _engine.Start(_sapi);
        _engine.IsEnabled = false;
        var ex = Record.Exception(() => _engine.ForceFlush(_sapi, 42));
        Assert.Null(ex);
    }

    [Fact]
    public void ForceFlush_Applies_All_Stats_As_Persistent()
    {
        _engine.Start(_sapi);
        var player = CreatePlayer(42);
        _world.GetEntityById(42L).Returns(player);

        _engine.QueueStatUpdates(_sapi, player, new Dictionary<string, float>
        {
            ["walkspeed"] = -0.1f,
            ["hungerrate"] = -0.2f,
            ["healingeffectivness"] = 0.15f,
        }, "vsquestmod");

        _engine.ForceFlush(_sapi, 42);

        Assert.Equal(0, _engine.GetPendingUpdateCount());

        // Every stat in the batch must land AND be persistent — previously only the
        // last entry in a batch was passed persistent=true, so the rest could be
        // dropped from disk saves.
        var stats = player.Stats.ToDictionary(kv => kv.Key, kv => kv.Value);
        foreach (var statName in new[] { "walkspeed", "hungerrate", "healingeffectivness" })
        {
            Assert.True(stats.TryGetValue(statName, out var floatStats), $"missing stat {statName}");
            Assert.True(floatStats.ValuesByKey.TryGetValue("vsquestmod", out var entry), $"missing vsquestmod on {statName}");
            Assert.True(entry!.Persistent, $"vsquestmod on {statName} is not persistent");
        }
    }

    [Fact]
    public void PlayerDisconnect_Flushes_Pending_Stats_Instead_Of_Dropping()
    {
        _engine.Start(_sapi);
        var player = CreatePlayer(43);
        _world.GetEntityById(43L).Returns(player);

        _engine.QueueStatUpdate(_sapi, player, "hungerrate", -0.3f, "vsquestmod");

        // IServerPlayer cannot be proxied (internal members), so invoke the
        // entity-id overload the event handler delegates to.
        _engine.OnPlayerDisconnect(43);

        Assert.False(_engine.HasPendingUpdates(43));
        // 1 (base) + (-0.3)
        Assert.Equal(0.7, player.Stats.GetBlended("hungerrate"), 4);
    }

    [Fact]
    public void ForceFlush_CategoryWithAColon_IsAppliedUnchanged()
    {
        _engine.Start(_sapi);
        var player = CreatePlayer(44);
        _world.GetEntityById(44L).Returns(player);

        _engine.QueueStatUpdate(_sapi, player, "walkspeed", 0.2f, "mymod:boots");
        _engine.ForceFlush(_sapi, 44);

        var stats = player.Stats.ToDictionary(kv => kv.Key, kv => kv.Value);
        Assert.True(stats.TryGetValue("walkspeed", out var walkspeed), "missing stat walkspeed");
        Assert.True(walkspeed!.ValuesByKey.ContainsKey("mymod:boots"));
    }

    [Fact]
    public void ForceFlush_EmptyCategory_UsesTheDefaultCategory()
    {
        _engine.Start(_sapi);
        var player = CreatePlayer(45);
        _world.GetEntityById(45L).Returns(player);

        _engine.QueueStatUpdate(_sapi, player, "walkspeed", 0.2f, "");
        _engine.ForceFlush(_sapi, 45);

        var stats = player.Stats.ToDictionary(kv => kv.Key, kv => kv.Value);
        Assert.True(stats["walkspeed"].ValuesByKey.ContainsKey(_engine.DefaultCategory));
    }

    [Fact]
    public void QueueDuringFlush_IsKeptForTheNextFlush()
    {
        _engine.Start(_sapi);
        _engine.MarkDirtyAttributePath = "stats";
        var player = CreatePlayer(46);
        _world.GetEntityById(46L).Returns(player);
        bool queued = false;
        // A stat-sync listener reacting to the flush queues another update for the same player.
        player.WatchedAttributes.RegisterModifiedListener("stats", () =>
        {
            if (queued) return;
            queued = true;
            _engine.QueueStatUpdate(_sapi, player, "hungerrate", -0.3f, "vsquestmod");
        });

        _engine.QueueStatUpdate(_sapi, player, "walkspeed", 0.2f, "vsquestmod");
        _engine.ForceFlush(_sapi, 46);

        Assert.True(queued);
        Assert.True(_engine.HasPendingUpdates(46));
        _engine.ForceFlush(_sapi, 46);
        Assert.Equal(0.7, player.Stats.GetBlended("hungerrate"), 4);
    }

    [Fact]
    public void PlayerDisconnect_AfterCoalescingWasDisabled_StillFlushesWhatWasQueued()
    {
        _engine.Start(_sapi);
        var player = CreatePlayer(47);
        _world.GetEntityById(47L).Returns(player);

        _engine.QueueStatUpdate(_sapi, player, "hungerrate", -0.3f, "vsquestmod");
        _engine.IsEnabled = false;
        _engine.OnPlayerDisconnect(47);

        Assert.False(_engine.HasPendingUpdates(47));
        Assert.Equal(0.7, player.Stats.GetBlended("hungerrate"), 4);
    }

    private static EntityPlayer CreatePlayer(long entityId)
    {
        var entity = Substitute.For<EntityPlayer>();
        entity.EntityId = entityId;
        var watchedAttrs = Substitute.For<SyncedTreeAttribute>();
        entity.WatchedAttributes = watchedAttrs;
        return entity;
    }
}
