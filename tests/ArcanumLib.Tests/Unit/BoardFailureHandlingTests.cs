using System;
using System.Collections.Generic;
using System.Linq;
using ArcanumLib.Boards;
using NSubstitute;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Xunit;

namespace ArcanumLib.Tests.Unit;

/// <summary>
/// Boards never lose stored state or escrowed items: a board that failed to load is not saved, escrow entries go only
/// after their stacks were handed over, a second deposit adds to the escrow, and a failing goal hook undoes the post.
/// </summary>
public class BoardFailureHandlingTests
{
    private sealed class TestItem : Item
    {
        public TestItem(string code, int id) { Code = new AssetLocation(code); ItemId = id; }
        public override string GetHeldItemName(ItemStack itemStack) => Code.Path;
    }

    private sealed class Goal : BoardGoalBase
    {
        public bool ThrowOnPosted;
        public override string Kind => "deliver";
        public override void OnPosted(ContractBoard board, IServerPlayer author, BoardContract contract)
        {
            if (ThrowOnPosted) throw new InvalidOperationException("goal failed");
        }
        public override bool IsCompletable(ContractBoard board, IServerPlayer player, BoardContract contract) => false;
        public override bool TryComplete(ContractBoard board, IServerPlayer player, BoardContract contract, bool force) => false;
    }

    private static ICoreServerAPI Api(ISaveGame? saveGame = null, IWorldAccessor? world = null)
    {
        var sapi = Substitute.For<ICoreServerAPI>();
        sapi.Logger.Returns(Substitute.For<ILogger>());
        var worldManager = Substitute.For<IWorldManagerAPI>();
        worldManager.SaveGame.Returns(saveGame ?? Substitute.For<ISaveGame>());
        sapi.WorldManager.Returns(worldManager);
        var serverWorld = Substitute.For<IServerWorldAccessor>();
        sapi.World.Returns(serverWorld);
        if (world != null)
        {
            serverWorld.GetItem(Arg.Any<int>()).Returns(ci => world.GetItem(ci.Arg<int>()));
        }
        return sapi;
    }

    private static ContractBoard Board(ICoreServerAPI sapi, Action<IBoardState, BoardContract, byte[]>? offlineRefund = null)
    {
        var board = new ContractBoard(sapi, "test", new BoardOptions
        {
            FindOnlinePlayer = _ => null,
            OfflineRefund = offlineRefund,
            Localize = (key, _) => key
        });
        board.State = new BoardState();
        return board;
    }

    private static IInventory Inventory(params ItemStack[] stacks)
    {
        var slots = stacks.Select(s => (ItemSlot)new DummySlot(s)).ToList();
        var inv = Substitute.For<IInventory>();
        inv.GetEnumerator().Returns(_ => slots.GetEnumerator());
        inv.Count.Returns(slots.Count);
        return inv;
    }

    // ─── Board registry ────────────────────────────────────────────

    [Fact]
    public void BoardWhoseStateFailedToLoad_IsNotSaved_AndStoredBytesAreBackedUp()
    {
        var saveGame = Substitute.For<ISaveGame>();
        var raw = new byte[] { 1, 2, 3 };
        saveGame.GetData<BoardState>("arcanumlib:board:main", Arg.Any<BoardState>())
            .Returns(_ => throw new InvalidOperationException("corrupt"));
        saveGame.GetData("arcanumlib:board:main").Returns(raw);
        var registry = new BoardRegistry(Api(saveGame));
        var board = registry.Create("main");

        registry.OnSaveGameLoaded();
        registry.SaveOwned();
        registry.SaveOwned();

        Assert.True(registry.HasLoadFailed("main"));
        Assert.Empty(board.State.Contracts);
        saveGame.DidNotReceive().StoreData("arcanumlib:board:main", Arg.Any<BoardState>());
        saveGame.Received(1).StoreData("arcanumlib:board:main.loadfailed", raw);
    }

    [Fact]
    public void BoardThatLoaded_IsSaved()
    {
        var saveGame = Substitute.For<ISaveGame>();
        var registry = new BoardRegistry(Api(saveGame));
        registry.Create("main");

        registry.OnSaveGameLoaded();
        registry.SaveOwned();

        Assert.False(registry.HasLoadFailed("main"));
        saveGame.Received(1).StoreData("arcanumlib:board:main", Arg.Any<BoardState>());
    }

    // ─── Escrow ────────────────────────────────────────────────────

    [Fact]
    public void Deposit_ForContractThatAlreadyHoldsEscrow_AddsInsteadOfOverwriting()
    {
        var board = Board(Api());
        var contract = new BoardContract { Id = "c1" };

        Assert.True(board.Escrow.Deposit(contract, Inventory(new ItemStack(new TestItem("game:stick", 5), 3))));
        Assert.True(board.Escrow.Deposit(contract, Inventory(
            new ItemStack(new TestItem("game:stick", 5), 2), new ItemStack(new TestItem("game:flint", 6), 1))));

        Assert.Equal(3, board.State.EscrowStacksByContract["c1"].Count);
        Assert.Equal(5, contract.Rewards.Single(r => r.ItemCode == "game:stick").ItemAmount);
        Assert.Equal(1, contract.Rewards.Single(r => r.ItemCode == "game:flint").ItemAmount);
    }

    [Fact]
    public void Refund_KeepsStacksNotHandedOver_WhenDeliveryFails()
    {
        int calls = 0;
        var returned = new List<byte[]>();
        var board = Board(Api(), (_, _, bytes) =>
        {
            if (++calls == 2) throw new InvalidOperationException("sink failed");
            returned.Add(bytes);
        });
        var contract = new BoardContract { Id = "c1", AuthorUid = "author" };
        board.State.EscrowStacksByContract["c1"] = new List<byte[]> { new byte[] { 1 }, new byte[] { 2 }, new byte[] { 3 } };

        Assert.Throws<InvalidOperationException>(() => board.Escrow.Refund(contract));

        Assert.Single(returned);
        Assert.Equal(new[] { new byte[] { 2 }, new byte[] { 3 } }, board.State.EscrowStacksByContract["c1"]);
    }

    [Fact]
    public void Refund_RemovesEntry_AfterEveryStackWasHandedOver()
    {
        var returned = new List<byte[]>();
        var board = Board(Api(), (_, _, bytes) => returned.Add(bytes));
        var contract = new BoardContract { Id = "c1", AuthorUid = "author" };
        board.State.EscrowStacksByContract["c1"] = new List<byte[]> { new byte[] { 1 }, new byte[] { 2 } };

        board.Escrow.Refund(contract);

        Assert.Equal(2, returned.Count);
        Assert.False(board.State.EscrowStacksByContract.ContainsKey("c1"));
    }

    [Fact]
    public void DeserializeStack_ReturnsNull_ForStackWhoseItemDoesNotResolve()
    {
        var world = Substitute.For<IWorldAccessor>();
        world.GetItem(Arg.Any<int>()).Returns((Item)null!);
        var board = Board(Api(world: world));
        var bytes = new ItemStack(new TestItem("othermod:thing", 77), 1).ToBytes();

        Assert.Null(board.DeserializeStack(bytes));
    }

    // ─── Post ──────────────────────────────────────────────────────

    [Fact]
    public void Post_WhenGoalOnPostedThrows_TakesContractOffAndReturnsEscrow()
    {
        var refunded = new List<byte[]>();
        var board = Board(Api(), (_, _, bytes) => refunded.Add(bytes));
        board.RegisterGoal(new Goal { ThrowOnPosted = true });
        board.State.LastPostTotalDays["author"] = 1.5;
        var draft = new BoardContract { Kind = "deliver", Demand = 1 };

        string? error = board.PostCore(null, "author", "Author", draft,
            Inventory(new ItemStack(new TestItem("game:stick", 5), 4)), 0, BoardPostCheck.GoalOnly, null);

        Assert.Equal("arcanumlib:board-error-failed", error);
        Assert.Empty(board.State.Contracts);
        Assert.Equal(1.5, board.State.LastPostTotalDays["author"]);
        Assert.Empty(board.State.EscrowStacksByContract);
        Assert.Single(refunded);
    }

    [Fact]
    public void Post_WhenGoalAccepts_PutsContractOnBoard()
    {
        var board = Board(Api());
        board.Options.PostRules.RequireEscrow = false;
        board.RegisterGoal(new Goal());
        var draft = new BoardContract { Kind = "deliver", Demand = 1 };

        string? error = board.PostCore(null, "author", "Author", draft, null, 0, BoardPostCheck.GoalOnly, null);

        Assert.Null(error);
        Assert.Single(board.State.Contracts);
    }
}
