using ArcanumLib.Gui.Icons;
using NSubstitute;
using Vintagestory.API.Client;
using Vintagestory.API.Common;

namespace ArcanumLib.Tests.Unit;

[Collection("ArcanumServices")]
public class ImageIconCacheTests : IDisposable
{
    private readonly ICoreClientAPI api = Substitute.For<ICoreClientAPI>();
    private const string Path = "example:icons/missing.png";

    public void Dispose() => ImageIconCache.Dispose();

    [Fact]
    public void EvictAndClockRewindAllowImmediateRetry()
    {
        long now = 100;
        api.ElapsedMilliseconds.Returns(_ => now);
        api.Assets.Get(Arg.Any<AssetLocation>()).Returns((IAsset)null!);
        ImageIconCache.Init(api, 50);
        ImageIconCache.Preload(Path);
        ImageIconCache.Init(api);
        now = 149;
        ImageIconCache.Preload(Path.ToUpperInvariant());
        api.Assets.Received(1).Get(Arg.Any<AssetLocation>());
        now = 150;
        ImageIconCache.Preload(Path);
        now = 1;
        ImageIconCache.Preload(Path);
        ImageIconCache.Evict(Path.ToUpperInvariant());
        ImageIconCache.Preload(Path);
        ImageIconCache.Dispose();
        ImageIconCache.Preload(Path);
        api.Assets.Received(4).Get(Arg.Any<AssetLocation>());
    }

    [Fact]
    public void MissesAreBoundedAndSuppressionCanBeDisabled()
    {
        api.Assets.Get(Arg.Any<AssetLocation>()).Returns((IAsset)null!);
        ImageIconCache.Init(api, 500, maxMissing: 1);
        ImageIconCache.Preload(Path);
        ImageIconCache.Preload("example:icons/other.png");
        ImageIconCache.Preload(Path);
        ImageIconCache.Init(api, 0);
        ImageIconCache.Preload(Path);
        ImageIconCache.Preload(Path);
        api.Assets.Received(5).Get(Arg.Any<AssetLocation>());
        Assert.Throws<ArgumentOutOfRangeException>(() => ImageIconCache.Init(api, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => ImageIconCache.Init(api, 1, 0));
    }
}
