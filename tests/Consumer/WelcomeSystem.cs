using ArcanumLib.Network;
using ArcanumLib.Persistence;
using ProtoBuf;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

public sealed class WelcomeSystem : ModSystem
{
    [ProtoContract]
    public sealed class Welcome
    {
        [ProtoMember(1)] public int Visits { get; set; }
    }

    public sealed class State
    {
        public int Visits { get; set; }
    }

    private const string Channel = "arcanumexample-welcome";
    private ICoreServerAPI? server;
    private IModDataStore<State>? visits;
    private TypedNetworkChannel? channel;

    public override double ExecuteOrder() => 1;

    public override void StartServerSide(ICoreServerAPI api)
    {
        server = api;
        visits = ModDataStore.GetOrCreate<State>(api, "arcanumexample", "visits", 1);
        channel = ArcanumChannelHub.GetOrCreate(api, Channel).AddMessageType<Welcome>();
        server.Event.PlayerNowPlaying += OnPlaying;
    }

    private void OnPlaying(IServerPlayer player)
    {
        if (visits == null || channel == null) return;
        if (!visits.IsLoaded) visits.Load();
        if (visits.LoadFailed) return;
        visits.Data.Visits++;
        visits.MarkDirty();
        channel.SendToPlayer(new Welcome { Visits = visits.Data.Visits }, player);
    }

    public override void StartClientSide(ICoreClientAPI api)
    {
        ArcanumChannelHub.GetOrCreate(api, Channel)
            .On<Welcome>(message => api.Logger.Notification("[ArcanumExample] World visits {0}", message.Visits));
    }

    public override void Dispose()
    {
        if (server != null) server.Event.PlayerNowPlaying -= OnPlaying;
        server = null;
        visits = null;
        channel = null;
        base.Dispose();
    }
}
