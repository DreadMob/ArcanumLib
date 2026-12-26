using ArcanumLib.PlayerAnimations;
using Vintagestory.API.Common;

namespace ArcanumLib.Tests.Unit;

public class PlayerAnimationTests
{
    [Fact]
    public void RelayedStopsAreKnownUniqueAndOrdered()
    {
        var codes = new Dictionary<string, AnimationMetaData>(StringComparer.OrdinalIgnoreCase)
        {
            ["wave"] = new(), ["cast"] = new()
        };
        Assert.Equal("cast,wave", PlayerAnimationSystem.FilterStops(",cast,walk,CAST,,,wave", codes));
        Assert.Empty(PlayerAnimationSystem.FilterStops("walk,run", codes));
    }
}
