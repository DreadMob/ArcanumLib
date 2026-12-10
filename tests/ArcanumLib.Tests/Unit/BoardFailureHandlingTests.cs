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
/// after their stacks were handed over, a second deposit adds to the escrow, a failing goal hook undoes the post, a
/// reward that could not be handed out stays collectible, and escrow no contract delivers is handed out on load.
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

    // ─── Collect / orphaned escrow ─────────────────────────────────

    /// <summary>A consumer state without pending returns (like a mod's own save object).</summary>
    private sealed class ForeignState : IBoardState
    {
        public List<BoardContract> Contracts { get; } = new();
        public Dictionary<string, List<byte[]>> EscrowStacksByContract { get; } = new();
        public Dictionary<string, double> LastPostTotalDays { get; } = new();
        public Dictionary<string, double> Cooldowns { get; } = new();
    }

    private sealed class CountingReward : IBoardRewardSource
    {
        public int Paid;
        public void Pay(ContractBoard board, BoardContract contract, IServerPlayer claimer) => Paid++;
        public void Release(ContractBoard board, BoardContract contract) { }
        public bool Holds(ContractBoard board, BoardContract contract) => Paid == 0;
    }

    private static IServerPlayer Player(string uid, List<ItemStack>? given = null)
    {
        var player = PlayerSubstitute.For<IServerPlayer>();
        player.PlayerUID.Returns(uid);
        var inv = Substitute.For<IPlayerInventoryManager>();
        inv.TryGiveItemstack(Arg.Any<ItemStack>(), Arg.Any<bool>()).Returns(ci =>
        {
            given?.Add(ci.Arg<ItemStack>());
            return true;
        });
        player.InventoryManager.Returns(inv);
        return player;
    }

    private static BoardContract Fulfilled(string id) => new()
    {
        Id = id, Kind = "deliver", Source = BoardSources.Player, State = BoardStates.Fulfilled,
        AuthorUid = "author", ClaimedByUid = "claimer"
    };

    [Fact]
    public void Collect_WhenEscrowCannotBeHandedOutAndStateHasNoPendingReturns_KeepsContractAndRetriesLater()
    {
        bool resolves = false;
        var item = new TestItem("othermod:thing", 77);
        var world = Substitute.For<IWorldAccessor>();
        world.GetItem(77).Returns(_ => resolves ? item : null!);
        var board = Board(Api(world: world));
        var reward = new CountingReward();
        board.RewardSources.Add(reward);
        var state = new ForeignState();
        var contract = Fulfilled("c1");
        state.Contracts.Add(contract);
        var bytes = new ItemStack(item, 2).ToBytes();
        state.EscrowStacksByContract["c1"] = new List<byte[]> { bytes };
        board.State = state;
        var given = new List<ItemStack>();
        var claimer = Player("claimer", given);

        Assert.Null(board.Collect(claimer, "c1"));

        Assert.Same(contract, Assert.Single(state.Contracts));
        Assert.Equal(BoardStates.Fulfilled, contract.State);
        Assert.Single(state.EscrowStacksByContract["c1"]);
        Assert.Equal(1, reward.Paid);

        resolves = true;
        Assert.Null(board.Collect(claimer, "c1"));

        Assert.Empty(state.Contracts);
        Assert.Equal(BoardStates.Completed, contract.State);
        Assert.Empty(state.EscrowStacksByContract);
        Assert.Equal(2, Assert.Single(given).StackSize);
        Assert.Equal(1, reward.Paid);
    }

    [Fact]
    public void AssigningState_MovesEscrowOfAPaidContractToTheClaimersPendingReturns()
    {
        var sapi = Api();
        var board = Board(sapi);
        var state = new BoardState();
        var contract = Fulfilled("c1");
        contract.SetData("arcanumlib:rewardpaid", "1");
        state.Contracts.Add(contract);
        state.EscrowStacksByContract["c1"] = new List<byte[]> { new byte[] { 1 }, new byte[] { 2 } };

        board.State = state;

        Assert.Empty(state.EscrowStacksByContract);
        Assert.Equal(2, state.PendingReturnsByUid["claimer"].Count);
        Assert.Empty(state.Contracts);
        sapi.Logger.Received(1).Notification(Arg.Any<string>(), Arg.Any<object[]>());
    }

    [Fact]
    public void AssigningState_HandsEscrowWithoutContractToTheOfflineRefundSink()
    {
        var sunk = new List<(BoardContract Contract, byte[] Bytes)>();
        var board = Board(Api(), (_, c, b) => sunk.Add((c, b)));
        var state = new ForeignState();
        state.EscrowStacksByContract["gone"] = new List<byte[]> { new byte[] { 1 } };

        board.State = state;

        Assert.Empty(state.EscrowStacksByContract);
        var (contract, bytes) = Assert.Single(sunk);
        Assert.Equal("gone", contract.Id);
        Assert.Null(contract.AuthorUid);
        Assert.Equal(new byte[] { 1 }, bytes);
    }

    [Fact]
    public void AssigningState_WithoutSink_KeepsEscrowWhoseOwnerIsUnknown()
    {
        var board = Board(Api());
        var state = new BoardState();
        state.EscrowStacksByContract["gone"] = new List<byte[]> { new byte[] { 1 } };

        board.State = state;

        Assert.Single(state.EscrowStacksByContract["gone"]);
        Assert.Empty(state.PendingReturnsByUid);
    }

    [Fact]
    public void AssigningState_LeavesEscrowOfLiveContractsAlone()
    {
        var sapi = Api();
        var board = Board(sapi, (_, _, _) => throw new InvalidOperationException("not expected"));
        var state = new BoardState();
        var open = new BoardContract { Id = "open", Source = BoardSources.Player, State = BoardStates.Open, AuthorUid = "author" };
        var unpaid = Fulfilled("unpaid");
        state.Contracts.Add(open);
        state.Contracts.Add(unpaid);
        state.EscrowStacksByContract["open"] = new List<byte[]> { new byte[] { 1 } };
        state.EscrowStacksByContract["unpaid"] = new List<byte[]> { new byte[] { 2 } };

        board.State = state;

        Assert.Equal(2, state.EscrowStacksByContract.Count);
        Assert.Equal(2, state.Contracts.Count);
        sapi.Logger.DidNotReceive().Notification(Arg.Any<string>(), Arg.Any<object[]>());
    }
}
