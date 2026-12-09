using System.Text;
using ArcanumLib.Persistence;
using Newtonsoft.Json;
using NSubstitute;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Xunit;

namespace ArcanumLib.Tests.Unit;

/// <summary>
/// A store whose stored data cannot be loaded keeps those bytes: saves are blocked and a copy goes to the backup key.
/// </summary>
public class ModDataStoreLoadFailureTests
{
    private sealed class Data
    {
        public string Name { get; set; } = "default";
    }

    private static (ICoreServerAPI sapi, ISaveGame saveGame, ILogger logger) Setup(string key, byte[]? stored)
    {
        var saveGame = Substitute.For<ISaveGame>();
        saveGame.GetData(key).Returns(stored);
        var sapi = Substitute.For<ICoreServerAPI>();
        var worldManager = Substitute.For<IWorldManagerAPI>();
        worldManager.SaveGame.Returns(saveGame);
        sapi.WorldManager.Returns(worldManager);
        var logger = Substitute.For<ILogger>();
        sapi.Logger.Returns(logger);
        return (sapi, saveGame, logger);
    }

    private static byte[] Envelope(int version, object payload) => Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(
        new ModDataStoreEnvelope { Version = version, Payload = JsonConvert.SerializeObject(payload) }));

    [Fact]
    public void CorruptData_BlocksSaveOfDirtyData_AndBacksUpStoredBytes()
    {
        const string key = "arcanumlib:md:mod:corrupt";
        var stored = Encoding.UTF8.GetBytes("not valid json");
        var (sapi, saveGame, logger) = Setup(key, stored);
        var store = new ModDataStoreInstance<Data>(sapi, "mod", "corrupt", 1, () => new Data());

        store.Load();
        Assert.True(store.LoadFailed);
        Assert.Equal("default", store.Data.Name);

        store.Data.Name = "changed";
        store.MarkDirty();
        store.Save();
        store.Save();

        saveGame.DidNotReceive().StoreData(key, Arg.Any<byte[]>());
        saveGame.Received(1).StoreData(key + ".loadfailed", stored);
        logger.Received(1).Error(Arg.Is<string>(s => s.Contains("Not saving")), Arg.Any<object[]>());
    }

    [Fact]
    public void NewerVersion_BlocksSaveOfDirtyData()
    {
        const string key = "arcanumlib:md:mod:newer";
        var stored = Envelope(5, new Data { Name = "future" });
        var (sapi, saveGame, _) = Setup(key, stored);
        var store = new ModDataStoreInstance<Data>(sapi, "mod", "newer", 1, () => new Data());

        store.Load();
        store.MarkDirty();
        store.Save();

        Assert.True(store.LoadFailed);
        saveGame.DidNotReceive().StoreData(key, Arg.Any<byte[]>());
        saveGame.Received(1).StoreData(key + ".loadfailed", stored);
    }

    [Fact]
    public void MissingMigration_BlocksSaveOfDirtyData()
    {
        const string key = "arcanumlib:md:mod:nomigration";
        var (sapi, saveGame, _) = Setup(key, Envelope(1, new Data { Name = "old" }));
        var store = new ModDataStoreInstance<Data>(sapi, "mod", "nomigration", 2, () => new Data());

        store.Load();
        store.MarkDirty();
        store.Save();

        Assert.True(store.LoadFailed);
        saveGame.DidNotReceive().StoreData(key, Arg.Any<byte[]>());
    }

    [Fact]
    public void MissingKey_IsNotAFailure_AndSaves()
    {
        const string key = "arcanumlib:md:mod:fresh";
        var (sapi, saveGame, _) = Setup(key, null);
        var store = new ModDataStoreInstance<Data>(sapi, "mod", "fresh", 1, () => new Data());

        store.Load();
        store.MarkDirty();
        store.Save();

        Assert.False(store.LoadFailed);
        saveGame.Received(1).StoreData(key, Arg.Any<byte[]>());
        saveGame.DidNotReceive().StoreData(key + ".loadfailed", Arg.Any<byte[]>());
    }

    [Fact]
    public void LoadFailed_IsExposedOnThePublicInterface()
    {
        const string key = "arcanumlib:md:mod:iface";
        var (sapi, _, _) = Setup(key, Encoding.UTF8.GetBytes("{broken"));
        IModDataStore store = new ModDataStoreInstance<Data>(sapi, "mod", "iface", 1, () => new Data());

        store.Load();

        Assert.True(store.LoadFailed);
    }

    [Fact]
    public void RegistryLoadAll_KeepsUnsavedChanges_OfStoreLoadedFromSameSaveGame()
    {
        const string key = "arcanumlib:md:mod:twice";
        var (sapi, _, _) = Setup(key, Envelope(1, new Data { Name = "stored" }));
        var registry = new ModDataStoreRegistry();
        var store = registry.GetOrCreate<Data>(sapi, "mod", "twice");

        // SaveGameCreated and SaveGameLoaded both run LoadAll on a new world.
        registry.LoadAll(sapi);
        store.Data.Name = "changed in between";
        store.MarkDirty();
        registry.LoadAll(sapi);

        Assert.Equal("changed in between", store.Data.Name);
        Assert.True(store.IsDirty);
    }

    [Fact]
    public void RegistryLoadAll_Reloads_WhenStoreWasLoadedBeforeTheSaveGameExisted()
    {
        const string key = "arcanumlib:md:mod:early";
        var (sapi, saveGame, _) = Setup(key, Envelope(1, new Data { Name = "stored" }));
        sapi.WorldManager.SaveGame.Returns((ISaveGame)null!);
        var registry = new ModDataStoreRegistry();
        var store = registry.GetOrCreate<Data>(sapi, "mod", "early");
        Assert.Equal("default", store.Data.Name);

        sapi.WorldManager.SaveGame.Returns(saveGame);
        registry.LoadAll(sapi);

        Assert.Equal("stored", store.Data.Name);
    }
}
