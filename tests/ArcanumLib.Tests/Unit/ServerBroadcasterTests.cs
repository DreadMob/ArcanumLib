using System.Collections.Generic;
using System.Linq;
using ArcanumLib.Network;
using NSubstitute;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Xunit;

namespace ArcanumLib.Tests.Unit;

public class ServerBroadcasterTests
{
    [Fact]
    public void BroadcastPacket_NullSapi_DoesNothing()
    {
        var channel = Substitute.For<IServerNetworkChannel>();
        ServerBroadcaster.BroadcastPacket(null!, channel, "msg");
        channel.DidNotReceive().SendPacket(Arg.Any<string>(), Arg.Any<IServerPlayer>());
    }

    [Fact]
    public void BroadcastPacket_NullChannel_DoesNothing()
    {
        var sapi = CreateSapi();
        ServerBroadcaster.BroadcastPacket(sapi, null!, "msg");
    }

    [Fact]
    public void BroadcastPacket_NoPlayers_DoesNothing()
    {
        var sapi = CreateSapi();
        var channel = Substitute.For<IServerNetworkChannel>();
        sapi.World.AllOnlinePlayers.Returns(new IPlayer[0]);

        ServerBroadcaster.BroadcastPacket(sapi, channel, "msg");

        channel.DidNotReceive().SendPacket(Arg.Any<string>(), Arg.Any<IServerPlayer>());
    }

    [Fact]
    public void BroadcastPacket_SendsToAllServerPlayers()
    {
        var sapi = CreateSapi();
        var channel = Substitute.For<IServerNetworkChannel>();
        var players = new[] { CreatePlayer("a", 1, 0, 0), CreatePlayer("b", 2, 0, 0) };
        sapi.World.AllOnlinePlayers.Returns(players.Cast<IPlayer>().ToArray());

        ServerBroadcaster.BroadcastPacket(sapi, channel, "msg");

        Assert.Equal(players, Recipients(channel, "msg"));
    }

    [Fact]
    public void BroadcastPacket_Predicate_SendsOnlyMatching()
    {
        var sapi = CreateSapi();
        var channel = Substitute.For<IServerNetworkChannel>();
        var players = new[] { CreatePlayer("a", 1, 0, 0), CreatePlayer("b", 2, 0, 0) };
        sapi.World.AllOnlinePlayers.Returns(players.Cast<IPlayer>().ToArray());

        ServerBroadcaster.BroadcastPacket(sapi, channel, "msg", p => p.PlayerUID == "b");

        Assert.Equal(new[] { players[1] }, Recipients(channel, "msg"));
    }

    [Fact]
    public void BroadcastPacketInRange_SendsOnlyWithinRadius()
    {
        var sapi = CreateSapi();
        var channel = Substitute.For<IServerNetworkChannel>();
        var near = CreatePlayer("near", 3, 0, 4); // distance 5
        var far = CreatePlayer("far", 100, 0, 0);
        sapi.World.AllOnlinePlayers.Returns(new[] { near, far }.Cast<IPlayer>().ToArray());

        ServerBroadcaster.BroadcastPacketInRange(sapi, channel, "msg", 0, 0, 0, 5);

        Assert.Equal(new[] { near }, Recipients(channel, "msg"));
    }

    [Fact]
    public void BroadcastPacketInRange_ZeroRadius_DoesNothing()
    {
        var sapi = CreateSapi();
        var channel = Substitute.For<IServerNetworkChannel>();
        var near = CreatePlayer("near", 1, 0, 0);
        sapi.World.AllOnlinePlayers.Returns(new[] { near }.Cast<IPlayer>().ToArray());

        ServerBroadcaster.BroadcastPacketInRange(sapi, channel, "msg", 0, 0, 0, 0);

        Assert.Empty(Recipients(channel, "msg"));
    }

    [Fact]
    public void BroadcastPacketExcept_SkipsExcluded()
    {
        var sapi = CreateSapi();
        var channel = Substitute.For<IServerNetworkChannel>();
        var a = CreatePlayer("a", 1, 0, 0);
        var b = CreatePlayer("b", 2, 0, 0);
        sapi.World.AllOnlinePlayers.Returns(new[] { a, b }.Cast<IPlayer>().ToArray());

        ServerBroadcaster.BroadcastPacketExcept(sapi, channel, "msg", new[] { "a" });

        Assert.Equal(new[] { b }, Recipients(channel, "msg"));
    }

    [Fact]
    public void BroadcastPacketToGroup_DelegatesToPredicate()
    {
        var sapi = CreateSapi();
        var channel = Substitute.For<IServerNetworkChannel>();
        var a = CreatePlayer("a", 1, 0, 0);
        sapi.World.AllOnlinePlayers.Returns(new[] { a }.Cast<IPlayer>().ToArray());

        ServerBroadcaster.BroadcastPacketToGroup(sapi, channel, "msg", _ => true);

        Assert.Equal(new[] { a }, Recipients(channel, "msg"));
    }

    /// <summary>
    /// Every player that received <paramref name="packet"/>, across all SendPacket calls. Broadcasts send one
    /// call with all recipients, so per-player Received() checks would not match.
    /// </summary>
    private static List<IServerPlayer> Recipients(IServerNetworkChannel channel, object packet)
    {
        return channel.ReceivedCalls()
            .Where(c => c.GetMethodInfo().Name == nameof(IServerNetworkChannel.SendPacket))
            .Where(c => Equals(c.GetArguments()[0], packet))
            .SelectMany(c => c.GetArguments()[1] as IServerPlayer[] ?? Array.Empty<IServerPlayer>())
            .ToList();
    }

    private static ICoreServerAPI CreateSapi()
    {
        var sapi = Substitute.For<ICoreServerAPI>();
        var world = Substitute.For<IServerWorldAccessor>();
        sapi.World.Returns(world);
        return sapi;
    }

    private static IServerPlayer CreatePlayer(string uid, double x, double y, double z)
    {
        var player = PlayerSubstitute.For<IServerPlayer>();
        player.PlayerUID.Returns(uid);

        var entity = new EntityPlayer();
        entity.Pos.X = x;
        entity.Pos.Y = y;
        entity.Pos.Z = z;
        entity.EntityId = 1;

        player.Entity.Returns(entity);
        return player;
    }
}
