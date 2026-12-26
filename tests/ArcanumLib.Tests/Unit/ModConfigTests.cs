using System;
using ArcanumLib.Persistence;
using NSubstitute;
using Vintagestory.API.Common;
using Xunit;

namespace ArcanumLib.Tests.Unit;

public class ModConfigTests
{
    private class TestConfig
    {
        public int Value { get; set; }
        public string? Name { get; set; } = "default";
    }

    [Fact]
    public void Constructor_NullApi_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => new ModConfig<TestConfig>(null!, "test.json"));
    }

    [Fact]
    public void Constructor_EmptyFilename_Throws()
    {
        var api = Substitute.For<ICoreAPI>();
        Assert.Throws<ArgumentException>(() => new ModConfig<TestConfig>(api, ""));
    }

    [Fact]
    public void Load_MissingFile_UsesDefaults()
    {
        var api = Substitute.For<ICoreAPI>();
        var config = new ModConfig<TestConfig>(api, "test.json");

        var result = config.Load();

        Assert.Equal(ConfigResultKind.DefaultsUsed, result.Kind);
        Assert.Equal("default", config.Current.Name);
    }

    [Fact]
    public void Load_ExistingFile_AppliesAndReturnsSuccess()
    {
        var api = Substitute.For<ICoreAPI>();
        var config = new ModConfig<TestConfig>(api, "test.json");
        var loaded = new TestConfig { Value = 42, Name = "loaded" };
        api.LoadModConfig<TestConfig>("test.json").Returns(loaded);

        var result = config.Load();

        Assert.Equal(ConfigResultKind.Success, result.Kind);
        Assert.Equal(42, config.Current.Value);
        Assert.Equal("loaded", config.Current.Name);
    }

    [Fact]
    public void Load_FailingValidation_UsesDefaults()
    {
        var api = Substitute.For<ICoreAPI>();
        var loaded = new TestConfig { Value = -1 };
        api.LoadModConfig<TestConfig>("test.json").Returns(loaded);

        var config = new ModConfig<TestConfig>(api, "test.json", c => c.Value >= 0);
        var result = config.Load();

        Assert.Equal(ConfigResultKind.ValidationFailed, result.Kind);
        Assert.Equal(0, config.Current.Value);
    }

    [Fact]
    public void Save_SerializesAndStores()
    {
        var api = Substitute.For<ICoreAPI>();
        var config = new ModConfig<TestConfig>(api, "test.json");
        config.Current = new TestConfig { Value = 7, Name = "save" };

        var result = config.Save();

        Assert.Equal(ConfigResultKind.Success, result.Kind);
        // data first, file name second (the old call had them swapped and wrote nothing)
        api.Received().StoreModConfig(
            Arg.Is<Vintagestory.API.Datastructures.JsonObject>(j => j["Value"].AsInt(0) == 7 && j["Name"].AsString(null) == "save"),
            "test.json");
    }

    [Fact]
    public void ToJson_RoundTrips()
    {
        var api = Substitute.For<ICoreAPI>();
        var config = new ModConfig<TestConfig>(api, "test.json");
        config.Current = new TestConfig { Value = 9, Name = "json" };

        var json = config.ToJson();

        Assert.Contains("\"Value\": 9", json);
        Assert.True(config.TryApplyJson(json));
        Assert.Equal(9, config.Current.Value);
    }

    [Fact]
    public void TryApplyJson_InvalidJson_ReturnsFalse()
    {
        var api = Substitute.For<ICoreAPI>();
        var config = new ModConfig<TestConfig>(api, "test.json");

        Assert.False(config.TryApplyJson("not json"));
    }

    [Fact]
    public void TryApplyJson_FailingValidation_ReturnsFalse()
    {
        var api = Substitute.For<ICoreAPI>();
        var config = new ModConfig<TestConfig>(api, "test.json", c => c.Value >= 0);

        Assert.False(config.TryApplyJson("{\"Value\":-5,\"Name\":\"bad\"}"));
    }

    [Fact]
    public void Reload_FailingValidation_KeepsPreviousConfig()
    {
        var api = Substitute.For<ICoreAPI>();
        api.LoadModConfig<TestConfig>("test.json").Returns(new TestConfig { Value = 42, Name = "live" });
        var config = new ModConfig<TestConfig>(api, "test.json", c => c.Value >= 0);
        config.Load();

        api.LoadModConfig<TestConfig>("test.json").Returns(new TestConfig { Value = -1 });
        var result = config.Reload();

        Assert.Equal(ConfigResultKind.ValidationFailed, result.Kind);
        Assert.False(result.IsSuccess);
        Assert.Equal(42, config.Current.Value);
        Assert.Equal("live", config.Current.Name);
    }

    [Fact]
    public void Reload_ParseError_KeepsPreviousConfig()
    {
        var api = Substitute.For<ICoreAPI>();
        api.LoadModConfig<TestConfig>("test.json").Returns(new TestConfig { Value = 7 });
        var config = new ModConfig<TestConfig>(api, "test.json");
        config.Load();

        api.LoadModConfig<TestConfig>("test.json").Returns(_ => throw new Newtonsoft.Json.JsonReaderException("bad"));
        var result = config.Reload();

        Assert.Equal(ConfigResultKind.ParseFailed, result.Kind);
        Assert.Equal(7, config.Current.Value);
    }

    [Fact]
    public void Save_AfterFailedLoad_BacksUpTheBrokenFileFirst()
    {
        var api = Substitute.For<ICoreAPI>();
        api.LoadModConfig<TestConfig>("test.json").Returns(new TestConfig { Value = -1 });
        var raw = new Vintagestory.API.Datastructures.JsonObject(Newtonsoft.Json.Linq.JObject.Parse("{\"Value\":-1}"));
        api.LoadModConfig("test.json").Returns(raw);
        var config = new ModConfig<TestConfig>(api, "test.json", c => c.Value >= 0);

        config.Load();
        Assert.Equal(0, config.Current.Value);
        var result = config.Save();

        Assert.Equal(ConfigResultKind.Success, result.Kind);
        Received.InOrder(() =>
        {
            api.StoreModConfig(raw, "test.broken.json");
            api.StoreModConfig(Arg.Any<Vintagestory.API.Datastructures.JsonObject>(), "test.json");
        });

        config.Save();
        api.Received(1).StoreModConfig(Arg.Any<Vintagestory.API.Datastructures.JsonObject>(), "test.broken.json");
    }

    [Fact]
    public void Save_AfterSuccessfulLoad_DoesNotWriteBackup()
    {
        var api = Substitute.For<ICoreAPI>();
        api.LoadModConfig<TestConfig>("test.json").Returns(new TestConfig { Value = 3 });
        var config = new ModConfig<TestConfig>(api, "test.json");

        config.Load();
        config.Save();

        api.DidNotReceive().StoreModConfig(Arg.Any<Vintagestory.API.Datastructures.JsonObject>(), "test.broken.json");
    }

    [Fact]
    public void CallbackFailure_RollsBackWithoutTreatingValidFileAsBroken()
    {
        var api = Substitute.For<ICoreAPI>();
        var config = new ModConfig<TestConfig>(api, "test.json", onLoaded: c =>
        {
            if (c.Value == 5) throw new InvalidOperationException();
        });
        Assert.True(config.TryApplyJson("""{"Value":4}"""));
        var live = config.Current;
        Assert.False(config.TryApplyJson("""{"Value":5}"""));
        Assert.Same(live, config.Current);
        api.LoadModConfig<TestConfig>("test.json").Returns(new TestConfig { Value = 5 });
        Assert.Equal(ConfigResultKind.CallbackFailed, config.Reload().Kind);
        Assert.Same(live, config.Current);
        config.Save();
        api.DidNotReceive().LoadModConfig("test.json");
    }

    [Fact]
    public void FailedDiskLoad_PreservesValueAppliedInMemory()
    {
        var api = Substitute.For<ICoreAPI>();
        var config = new ModConfig<TestConfig>(api, "test.json", c => c.Value > 0);
        Assert.True(config.TryApplyJson("""{"Value":7}"""));
        api.LoadModConfig<TestConfig>("test.json").Returns(new TestConfig());
        Assert.False(config.Load().IsSuccess);
        Assert.Equal(7, config.Current.Value);
    }

    [Theory]
    [InlineData("test.json", "test.broken.json")]
    [InlineData("mymod/server.json", "mymod/server.broken.json")]
    [InlineData("noext", "noext.broken.json")]
    public void BrokenFilename_InsertsBrokenBeforeExtension(string name, string expected)
    {
        Assert.Equal(expected, ModConfig<TestConfig>.BrokenFilenameFor(name));
    }
}
