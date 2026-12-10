using System;
using System.Collections.Generic;
using ArcanumLib.Core;
using ArcanumLib.Persistence;
using ArcanumLib.Progression;
using NSubstitute;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Xunit;

namespace ArcanumLib.Tests.Unit;

[Collection("ArcanumServices")]
public class PityTrackerInitializeTests : IDisposable
{
    public PityTrackerInitializeTests()
    {
        ArcanumRuntime.Activate();
        ArcanumServices.Register(new ModDataStoreRegistry(), ArcanumServiceScope.Server);
    }

    public void Dispose() => ArcanumRuntime.Current?.Dispose();

    [Fact]
    public void Initialize_AgainOnTheSameSaveGame_KeepsUnsavedCounters()
    {
        var sapi = Substitute.For<ICoreServerAPI>();
        var saveGame = Substitute.For<ISaveGame>();
        saveGame.GetData(Arg.Any<string>()).Returns((byte[]?)null);
        sapi.WorldManager.SaveGame.Returns(saveGame);

        var tracker = new PityTracker(sapi);
        tracker.RegisterDefinition(new PityDefinition
        {
            definitionId = "case",
            rules = new List<PityTierRule> { new() { qualityTierIndex = 3, opensUntilGuarantee = 5 } }
        });
        tracker.RecordOpen("player", "case", 0);

        // A consumer ensuring the tracker exists calls Initialize again (PitySystem does on every start).
        tracker.Initialize();

        Assert.Equal(1, tracker.GetCounters("player", "case")?.totalOpens);
    }
}
