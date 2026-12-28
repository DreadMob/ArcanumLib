using System.Collections.Concurrent;
using System.Threading.Tasks;
using ArcanumLib.PlayerTransfer;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Server;
using Xunit;

namespace ArcanumLib.AtlasTests;

/// <summary><c>/arcanum transfer</c>: asks for confirmation, then runs every participant and every after-transfer step
/// for the two accounts, and refuses unknown and identical accounts.</summary>
[AtlasWorld(SaveFile = "fixtures/world.vcdbs")]
public class PlayerTransferCommandAtlasTests : AtlasScenarioBase
{
    private ICoreServerAPI Sapi => (ICoreServerAPI)World.Api;

    private async Task<TextCommandResult> Run(string command)
    {
        TextCommandResult? res = null;
        Sapi.ChatCommands.ExecuteUnparsed(command, new TextCommandCallingArgs
        {
            Caller = new Caller { Type = EnumCallerType.Console, CallerRole = "admin", CallerPrivileges = new[] { "*" }, FromChatGroupId = GlobalConstants.ConsoleGroup },
        }, r => res = r);
        await World.Until(() => res != null, timeoutTicks: 100);
        return res!;
    }

    [AtlasScenario]
    public async Task ClaimRepair_PreviewsThenMovesOnlyTheBonusesOnce()
    {
        var old = (await World.JoinPlayer("ClaimOld")).Player;
        var target = (await World.JoinPlayer("ClaimNew")).Player;
        await World.Ticks(5);
        var role = target.Role;
        var wa = old.Entity.WatchedAttributes;
        var dest = target.Entity.WatchedAttributes;
        old.ServerData.ExtraLandClaimAreas = 7;
        wa.SetInt("landclaimmaxareas", 7);
        old.ServerData.ExtraLandClaimAllowance = 400000;
        wa.SetInt("landclaimallowance", 300000);
        target.ServerData.ExtraLandClaimAreas = 2;
        dest.SetInt("landclaimmaxareas", 2);
        dest.SetInt("landclaimallowance", 100000);
        PlayerDataTransfer.RegisterClaimLimitFlagPrefix("test:claim-grant:");
        wa.SetBool("test:claim-grant:visit", true);
        old.ServerData.CustomPlayerData["test:currency"] = "17";
        PlayerDataTransfer.RegisterCustomDataPrefix("test:");
        wa.SetInt("test:progress", 58);
        PlayerDataTransfer.RegisterEntityAttributePrefix("test:progress");
        var ran = new ConcurrentQueue<string>();
        PlayerDataTransfer.Register("claim-test-world", _ => ran.Enqueue("world"));
        PlayerDataTransfer.RegisterAfterTransfer("claim-test-site", (_, _) => ran.Enqueue("site"));
        PlayerDataTransfer.OnAfterAccountMerge((p, _) => { if (p.PlayerUID == target.PlayerUID) ran.Enqueue("merge"); });
        PlayerDataTransfer.OnAfterEntityLift(p => { if (p.PlayerUID == old.PlayerUID) ran.Enqueue("lift"); });

        const string cmd = "/arcanum transfer ClaimOld ClaimNew claims";
        var preview = await Run(cmd);
        Assert.Equal(EnumCommandStatus.Success, preview.Status);
        Assert.Contains("+7 claim areas, +400000 m3", preview.StatusMessage);
        Assert.Contains(cmd + " confirm", preview.StatusMessage);
        Assert.Equal(7, old.ServerData.ExtraLandClaimAreas);
        Assert.Equal(2, target.ServerData.ExtraLandClaimAreas);
        Assert.True(wa.GetBool("test:claim-grant:visit"));
        Assert.Equal(EnumCommandStatus.Error, (await Run("/arcanum transfer ClaimOld ClaimNew confirm claims")).Status);
        var done = await Run(cmd + " confirm");
        Assert.Equal(EnumCommandStatus.Success, done.Status);
        Assert.Contains("Applied", done.StatusMessage);
        Assert.Same(role, target.Role);
        Assert.Equal(9, Sapi.PlayerData.GetPlayerDataByUid(target.PlayerUID).ExtraLandClaimAreas);
        Assert.Equal(500000, target.ServerData.ExtraLandClaimAllowance);
        Assert.Equal(9, dest.GetInt("landclaimmaxareas"));
        Assert.Equal(500000, dest.GetInt("landclaimallowance"));
        Assert.True(dest.GetBool("test:claim-grant:visit"));
        Assert.Equal(0, old.ServerData.ExtraLandClaimAreas);
        Assert.Equal(0, old.ServerData.ExtraLandClaimAllowance);
        Assert.False(wa.HasAttribute("landclaimmaxareas"));
        Assert.False(wa.HasAttribute("landclaimallowance"));
        Assert.False(wa.HasAttribute("test:claim-grant:visit"));
        Assert.Contains("No extra", (await Run(cmd + " confirm")).StatusMessage);
        Assert.Equal(9, target.ServerData.ExtraLandClaimAreas);
        Assert.Equal(500000, target.ServerData.ExtraLandClaimAllowance);
        Assert.Equal("17", old.ServerData.CustomPlayerData["test:currency"]);
        Assert.Equal(58, wa.GetInt("test:progress"));
        Assert.Empty(ran);
    }

    [AtlasScenario]
    public async Task ClaimRepair_BothOffline_ProtectsTheDebitAndOnlyDeliversOnce()
    {
        var a = await World.JoinPlayer("LandOld");
        var b = await World.JoinPlayer("LandNew");
        await World.Ticks(5);
        a.Player.ServerData.ExtraLandClaimAreas = 6; // admin grant
        a.Entity.WatchedAttributes.SetInt("landclaimallowance", 345000); // legacy mirror only
        a.Entity.WatchedAttributes.SetInt("test:progress", 100);
        b.Player.ServerData.ExtraLandClaimAreas = 1;
        a.Player.Disconnect("save");
        b.Player.Disconnect("save");
        await World.Until(() => !a.IsConnected && !b.IsConnected, 600);
        await World.Ticks(35);
        const string cmd = "/arcanum transfer LandOld LandNew claims confirm";
        var done = await Run(cmd);
        Assert.True(done.Status == EnumCommandStatus.Success, done.StatusMessage);
        Assert.Contains("Waiting", done.StatusMessage);
        Assert.Equal(EnumCommandStatus.Error, (await Run(cmd)).Status);
        var target = (await World.JoinPlayer("LandNew")).Player;
        await World.Ticks(10);
        Assert.Equal(7, target.ServerData.ExtraLandClaimAreas);
        Assert.Equal(345000, target.ServerData.ExtraLandClaimAllowance);
        Assert.Contains("already transferred", (await Run(cmd)).StatusMessage);
        var old = (await World.JoinPlayer("LandOld")).Player;
        await World.Ticks(10);
        Assert.Equal(0, old.ServerData.ExtraLandClaimAreas);
        Assert.False(old.Entity.WatchedAttributes.HasAttribute("landclaimallowance"));
        Assert.Equal(100, old.Entity.WatchedAttributes.GetInt("test:progress"));
        Assert.Contains("No extra", (await Run(cmd)).StatusMessage);
        Assert.Equal(345000, target.ServerData.ExtraLandClaimAllowance);
    }

    [AtlasScenario]
    public async Task Transfer_Asks_First_Then_Runs_Participants_And_After_Steps()
    {
        var from = await World.JoinPlayer("transferold");
        var to = await World.JoinPlayer("transfernew");
        var moved = new ConcurrentQueue<string>();
        PlayerDataTransfer.Register("test-data", ctx => { moved.Enqueue($"{ctx.FromUid}>{ctx.ToUid}"); ctx.Note("test-data", "moved"); });
        PlayerDataTransfer.RegisterAfterTransfer("test-site", (ctx, reply) => { moved.Enqueue("site"); reply("site done"); });

        var ask = await Run("/arcanum transfer transferold transfernew");
        Assert.Equal(EnumCommandStatus.Success, ask.Status);
        Assert.Contains("/arcanum transfer transferold transfernew confirm", ask.StatusMessage);
        Assert.Contains("test-data", ask.StatusMessage);
        Assert.Contains("test-site", ask.StatusMessage);
        Assert.Empty(moved);

        var done = await Run("/arcanum transfer transferold transfernew confirm");
        Assert.Equal(EnumCommandStatus.Success, done.Status);
        Assert.Contains("test-data: moved", done.StatusMessage);
        Assert.DoesNotContain("<", done.StatusMessage);
        Assert.DoesNotContain(">", done.StatusMessage);
        Assert.Contains($"{from.Player.PlayerUID}>{to.Player.PlayerUID}", moved);
        Assert.Contains("site", moved);

        Assert.Equal(EnumCommandStatus.Error, (await Run("/arcanum transfer transferold nobodyever confirm")).Status);
        Assert.Equal(EnumCommandStatus.Error, (await Run("/arcanum transfer transferold transferold confirm")).Status);
        Assert.Equal(EnumCommandStatus.Success, (await Run("/arcanum diagnose")).Status);   // the other subcommands keep working
    }

    [AtlasScenario]
    public async Task Arcanum_Transfer_And_Boards_Help_Use_Chat_Safe_Syntax()
    {
        var help = await Run("/arcanum transfer");
        Assert.Equal(EnumCommandStatus.Success, help.Status);
        var incomplete = await Run("/arcanum transfer transferold");
        Assert.Equal(EnumCommandStatus.Error, incomplete.Status);
        Assert.Equal(help.StatusMessage, incomplete.StatusMessage);
        foreach (var text in new[] { help.StatusMessage, incomplete.StatusMessage })
        {
            Assert.Contains("/arcanum transfer FROM TO [confirm]", text);
            Assert.Contains("/arcanum transfer status", text);
            Assert.DoesNotContain("<", text);
            Assert.DoesNotContain(">", text);
            Assert.DoesNotContain("|", text);
        }

        var root = Sapi.ChatCommands.Get("arcanum");
        Assert.NotNull(root);
        foreach (var sub in root!.Subcommands)
        {
            var desc = sub.Description ?? "";
            Assert.DoesNotContain("<", desc);
            Assert.DoesNotContain(">", desc);
            Assert.DoesNotContain("|", desc);
        }
    }
}
