#nullable enable
using System;
using System.Collections.Generic;
using ArcanumLib.Core;
using ArcanumLib.Spatial;
using NSubstitute;
using NSubstitute.Extensions;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Xunit;

namespace ArcanumLib.Tests.Unit;

[Collection("ArcanumServices")]
public class PlayerZoneTrackerTests : IDisposable
{
    private readonly PlayerZoneTracker _tracker = new();
    private readonly IServerPlayer _player;
    private readonly EntityPlayer _entity = new();

    public PlayerZoneTrackerTests()
    {
        ArcanumRuntime.Activate();
        _player = PlayerSubstitute.For<IServerPlayer>();
        _player.PlayerUID.Returns("uid");
        _player.Entity.Returns(_entity);

        var sapi = Substitute.For<ICoreServerAPI>();
        var world = Substitute.For<IServerWorldAccessor>();
        // Not world.PlayerByUid(..).Returns(..): that call would auto-create an IPlayer substitute, which cannot load.
        world.ReturnsForAll<IPlayer>(_player);
        world.AllOnlinePlayers.Returns(new IPlayer[] { _player });
        sapi.World.Returns(world);
        _tracker.StartServerSide(sapi);
    }

    public void Dispose()
    {
        _tracker.Dispose();
        ArcanumRuntime.Current?.Dispose();
    }

    [Fact]
    public void ZoneInAnotherDimension_DetectsAPlayerAtTheSameLocalPosition()
    {
        PlayerZoneTracker.Register("dim1", new SphereZoneShape { Center = new Vec3d(0, 100, 0), Radius = 4, Dimension = 1 });
        _entity.Pos.Dimension = 1;
        _entity.Pos.X = 0;
        _entity.Pos.Y = 100;
        _entity.Pos.Z = 0;

        PlayerZoneTracker.ForceUpdate();

        Assert.True(PlayerZoneTracker.IsPlayerInZone("uid", "dim1"));
    }

    [Fact]
    public void ZoneInAnotherDimension_GivenInInternalCoordinates_StillDetectsThePlayer()
    {
        // PlayerProximityTracker builds centers with BlockPos.ToVec3d (Y plus the dimension offset).
        double internalY = 100 + BlockPos.DimensionBoundary;
        PlayerZoneTracker.Register("dim1", new SphereZoneShape { Center = new Vec3d(0, internalY, 0), Radius = 4, Dimension = 1 });
        _entity.Pos.Dimension = 1;
        _entity.Pos.X = 0;
        _entity.Pos.Y = 100;
        _entity.Pos.Z = 0;

        PlayerZoneTracker.ForceUpdate();

        Assert.True(PlayerZoneTracker.IsPlayerInZone("uid", "dim1"));
    }

    [Fact]
    public void ZoneInAnotherDimension_IgnoresAPlayerInTheMainDimension()
    {
        PlayerZoneTracker.Register("dim1", new SphereZoneShape { Center = new Vec3d(0, 100, 0), Radius = 4, Dimension = 1 });
        _entity.Pos.Dimension = 0;
        _entity.Pos.X = 0;
        _entity.Pos.Y = 100;
        _entity.Pos.Z = 0;

        PlayerZoneTracker.ForceUpdate();

        Assert.False(PlayerZoneTracker.IsPlayerInZone("uid", "dim1"));
    }

    [Fact]
    public void MainDimensionZone_EnterAndExit()
    {
        var events = new List<string>();
        PlayerZoneTracker.Register("a", new SphereZoneShape { Center = new Vec3d(0, 0, 0), Radius = 4 },
            onEnter: _ => events.Add("enter"), onExit: _ => events.Add("exit"));

        PlayerZoneTracker.ForceUpdate();
        _entity.Pos.X = 100;
        PlayerZoneTracker.ForceUpdate();

        Assert.Equal(new[] { "enter", "exit" }, events);
    }
}
