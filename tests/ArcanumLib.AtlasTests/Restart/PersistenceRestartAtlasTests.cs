using ArcanumLib.Boards;
using ArcanumLib.Persistence;
using Vintagestory.API.Server;
using Vintagestory.API.Util;
using Xunit;

namespace ArcanumLib.AtlasTests.Restart;

/// <summary>
/// Issue #17: what ArcanumLib keeps for mods survives a real server restart (graceful shutdown, new host on the saved
/// world) even when nothing saved it explicitly and no autosave ran — the last world save of a shutdown happens after
/// the mod systems are disposed, so their GameWorldSave handlers removed in Dispose never run for it.
/// </summary>
[AtlasWorld(SaveFile = "fixtures/world.vcdbs")]
[TestCaseOrderer(ByNameOrderer.Name, "ArcanumLib.AtlasTests")]
public class PersistenceRestartAtlasTests : AtlasScenarioBase
{
    private ICoreServerAPI Sapi => (ICoreServerAPI)World.Api;
    private static bool _arranged;
    private const string BoardKey = "restart-test";

    private class Counter
    {
        public int Value { get; set; }
        public string? Note { get; set; }
    }

    [AtlasScenario]
    public async Task A_Arrange_Changes_Without_Saving()
    {
        await World.Ticks(5);
        // a mod data store changed and marked dirty, never saved by its owner
        var store = ModDataStore.GetOrCreate<Counter>(Sapi, "arcanumlib", "restart-probe", 1);
        store.Load();
        store.Data.Value = 7;
        store.Data.Note = "kept";
        store.MarkDirty();

        // a board owned by the registry, a contract added since the last save
        var board = Sapi.ModLoader.GetModSystem<BoardRegistry>().Create(BoardKey);
        board.State.Contracts.Add(new BoardContract { Id = "restart-1", BoardKey = BoardKey, Kind = "test", State = BoardStates.Claimed, ClaimedByUid = "someone" });
        _arranged = true;
    }

    [AtlasScenario(RestartWorld = true)]
    public async Task B_After_Restart_Store_And_Board_Are_There()
    {
        Assert.True(_arranged, "run the whole class: the arrange scenario did not run first");
        await World.Ticks(5);

        var store = ModDataStore.GetOrCreate<Counter>(Sapi, "arcanumlib", "restart-probe", 1);
        store.Load();
        Assert.Equal(7, store.Data.Value);
        Assert.Equal("kept", store.Data.Note);

        // nobody creates the board on this host: read what the save holds under its key
        var raw = Sapi.WorldManager.SaveGame.GetData("arcanumlib:board:" + BoardKey);
        Assert.NotNull(raw);
        var state = SerializerUtil.Deserialize<BoardState>(raw);
        var c = Assert.Single(state.Contracts);
        Assert.Equal(("restart-1", BoardStates.Claimed, "someone"), (c.Id, c.State, c.ClaimedByUid));
    }
}
