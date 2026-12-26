using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ArcanumLib.PlayerTransfer;
using ArcanumLib.PlayerTransfer.Passport;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Server;
using Vintagestory.API.Util;
using Vintagestory.Server;
using Xunit;

namespace ArcanumLib.AtlasTests;

/// <summary>
/// <c>/arcanum passport</c> on a live server: the old world writes a passport, the "new world" (the same server with the
/// player's data wiped) reads it back by the policy, a second import changes nothing, a changed file is refused, and the
/// character of a player who is not online can be read from what the savegame stores.
/// </summary>
[AtlasWorld(SaveFile = "fixtures/world.vcdbs")]
public class PassportAtlasTests : AtlasScenarioBase
{
    private ICoreServerAPI Sapi => (ICoreServerAPI)World.Api;

    private static readonly Dictionary<string, int> WorldCounters = new();
    private static readonly Dictionary<string, string> FirstClaims = new();

    private async Task<TextCommandResult> Run(string command)
    {
        TextCommandResult? res = null;
        Sapi.ChatCommands.ExecuteUnparsed(command, new TextCommandCallingArgs
        {
            Caller = new Caller { Type = EnumCallerType.Console, CallerRole = "admin", CallerPrivileges = new[] { "*" }, FromChatGroupId = GlobalConstants.ConsoleGroup },
        }, r => res = r);
        await World.Until(() => res != null, timeoutTicks: 200);
        return res!;
    }

    [AtlasScenario]
    public async Task Passport_Help_And_Incomplete_Commands_Use_Chat_Safe_Syntax()
    {
        var help = await Run("/arcanum passport");
        Assert.Equal(EnumCommandStatus.Success, help.Status);
        var invalid = await Run("/arcanum passport dreadmob");
        Assert.Equal(EnumCommandStatus.Error, invalid.Status);
        Assert.Equal(help.StatusMessage, invalid.StatusMessage);
        Assert.Contains("/arcanum passport status", invalid.StatusMessage);
        Assert.Contains("/arcanum passport policy", invalid.StatusMessage);
        var import = await Run("/arcanum passport import");
        Assert.Equal(EnumCommandStatus.Error, import.Status);
        foreach (var reply in new[] { invalid, import })
        {
            Assert.Contains("import EXPORT_ID", reply.StatusMessage);
            Assert.DoesNotContain("<", reply.StatusMessage);
            Assert.DoesNotContain("|", reply.StatusMessage);
        }
    }

    [AtlasScenario]
    public async Task InvalidPolicyBlocksImportsUntilRepaired()
    {
        var system = Sapi.ModLoader.GetModSystem<PassportModSystem>();
        var original = system.Policy;
        try
        {
            var broken = new PassportPolicy();
            broken.Categories["titles"] = "skp";
            Sapi.StoreModConfig(broken, PassportPolicy.FileName);
            var result = await Run("/arcanum passport policy");
            Assert.Equal(EnumCommandStatus.Error, result.Status);
            Assert.Contains("skp", result.StatusMessage);
            Assert.Same(original, system.Policy);
            Assert.Contains("skp", Assert.Single(system.Import("example", null, true).Errors));
            Assert.Equal("skp", Sapi.LoadModConfig<PassportPolicy>(PassportPolicy.FileName).Categories["titles"]);
            Sapi.StoreModConfig(new PassportPolicy { WriteLiveCopies = false }, PassportPolicy.FileName);
            Assert.False(system.ReloadPolicy().WriteLiveCopies);
            Assert.Null(system.PolicyError);
        }
        finally
        {
            Sapi.StoreModConfig(original, PassportPolicy.FileName);
            system.ReloadPolicy();
        }
    }

    private static void RegisterTestData()
    {
        PlayerDataTransfer.RegisterEntityAttributePrefix("ptest:");
        PlayerPassports.SetCategory("ptest:ach", PassportCategories.Achievements);
        PlayerPassports.SetCategory("ptest:best", PassportCategories.Records);
        PlayerDataTransfer.RegisterCustomDataPrefix("ptestcd:");
        PlayerPassports.SetCategory("ptestcd:log", PassportCategories.ActivityLog);
        PlayerPassports.SetCategory("ptestcd:", PassportCategories.Settings);
        PlayerPassports.Register<Dictionary<string, int>>("ptest-world", PassportCategories.Counters, 1,
            ctx => WorldCounters.TryGetValue(ctx.Uid, out int n) ? new Dictionary<string, int> { ["opens"] = n } : null,
            (ctx, data) =>
            {
                int have = WorldCounters.TryGetValue(ctx.Uid, out int n) ? n : 0;
                WorldCounters[ctx.Uid] = ctx.Mode == PassportMode.Import ? data["opens"] : have + data["opens"];
                ctx.Note("ptest-world", "applied");
            });
        PlayerPassports.RegisterWorld<Dictionary<string, string>>("ptest-firsts", PassportCategories.Achievements, 1,
            _ => new Dictionary<string, string>(FirstClaims),
            (ctx, data) => { foreach (var kv in data) FirstClaims[kv.Key] = kv.Value; ctx.Note("ptest-firsts", $"{data.Count} claim(s)"); });
    }

    [AtlasScenario]
    public async Task Export_Then_Import_Applies_By_Policy_Once()
    {
        RegisterTestData();
        var bot = await World.JoinPlayer("passportann");
        await World.Ticks(5);
        var p = (IServerPlayer)bot.Player;
        var wa = p.Entity.WatchedAttributes;
        wa.GetOrAddTreeAttribute("ptest:ach").SetInt("kills", 5);
        wa.SetInt("ptest:bestWave", 9);
        wa.SetFloat("other:transient", 3f);
        p.ServerData.CustomPlayerData["ptestcd:log"] = "1700000000|firstclear|boss";
        p.ServerData.CustomPlayerData["ptestcd:silent"] = "1";
        WorldCounters[p.PlayerUID] = 10;
        FirstClaims["seal-a"] = p.PlayerUID;

        var export = await Run("/arcanum passport export");
        Assert.Equal(EnumCommandStatus.Success, export.Status);
        var system = Sapi.ModLoader.GetModSystem<PassportModSystem>();
        string exportId = Directory.GetDirectories(system.RootPath).Select(Path.GetFileName).Where(n => n != "live").OrderBy(n => n).Last()!;
        string dir = Path.Combine(system.RootPath, exportId);
        var manifest = PassportJson.Read<PassportManifest>(File.ReadAllText(Path.Combine(dir, "manifest.json")))!;
        var entry = Assert.Single(manifest.Players, e => e.Uid == p.PlayerUID);
        Assert.Equal("online", entry.EntitySource);
        string passportJson = File.ReadAllText(Path.Combine(dir, entry.File));
        Assert.Contains("entity/achievements", passportJson);
        Assert.Contains("entity/records", passportJson);
        Assert.Contains("ptest-world", passportJson);
        Assert.DoesNotContain("other:transient", passportJson);
        // Export reads, never changes.
        Assert.Equal(5, wa.GetTreeAttribute("ptest:ach").GetInt("kills"));

        // "New world": the character is fresh, the player already opened one case here; server-side data survived.
        wa.RemoveAttribute("ptest:ach");
        wa.RemoveAttribute("ptest:bestWave");
        WorldCounters[p.PlayerUID] = 1;
        FirstClaims["seal-a"] = "someone-who-joined-first";

        var dry = await Run($"/arcanum passport import {exportId}");
        Assert.Equal(EnumCommandStatus.Success, dry.Status);
        Assert.Contains("achievements: merge", dry.StatusMessage);
        Assert.Contains("records: skip", dry.StatusMessage);
        Assert.Contains("confirm", dry.StatusMessage);
        Assert.Null(wa.GetTreeAttribute("ptest:ach"));
        Assert.Equal(1, WorldCounters[p.PlayerUID]);

        var done = await Run($"/arcanum passport import {exportId} confirm");
        Assert.Equal(EnumCommandStatus.Success, done.Status);
        Assert.DoesNotContain("ERROR", done.StatusMessage);
        Assert.Equal(5, wa.GetTreeAttribute("ptest:ach").GetInt("kills"));
        Assert.False(wa.HasAttribute("ptest:bestWave"));                       // records: skip
        Assert.Equal(11, WorldCounters[p.PlayerUID]);                           // merged with the new world's 1
        Assert.False(p.ServerData.CustomPlayerData.ContainsKey("ptestcd:log")); // activity log: erased
        Assert.Equal("1", p.ServerData.CustomPlayerData["ptestcd:silent"]);    // settings kept
        Assert.Equal(p.PlayerUID, FirstClaims["seal-a"]);                       // the old world's first keeps the claim
        Assert.Contains("server-wide ptest-firsts", done.StatusMessage);

        // Idempotent: a second import changes nothing (merge would otherwise double the numbers).
        p.ServerData.CustomPlayerData["ptestcd:log"] = "1800000000|newworld|event";
        var again = await Run($"/arcanum passport import {exportId} confirm");
        Assert.Equal(EnumCommandStatus.Success, again.Status);
        Assert.Contains("already applied", again.StatusMessage);
        FirstClaims["seal-a"] = "changed-later";
        await Run($"/arcanum passport import {exportId} confirm");
        Assert.Equal("changed-later", FirstClaims["seal-a"]);                   // server-wide part also applied only once
        Assert.Equal(5, wa.GetTreeAttribute("ptest:ach").GetInt("kills"));
        Assert.Equal(11, WorldCounters[p.PlayerUID]);
        Assert.Equal("1800000000|newworld|event", p.ServerData.CustomPlayerData["ptestcd:log"]);   // the new world's log stays

        var status = await Run("/arcanum passport status");
        Assert.Contains($"Export '{exportId}': 1 player(s) imported", status.StatusMessage);

        // A changed file is refused.
        File.WriteAllText(Path.Combine(dir, entry.File), passportJson.Replace("passportann", "someoneelse"));
        var tampered = system.Import(exportId, p.PlayerUID, apply: false);
        Assert.Contains(tampered.Errors, e => e.Contains("checksum"));
    }

    [AtlasScenario]
    public async Task Character_Part_Waits_For_Join_When_Player_Is_Offline()
    {
        RegisterTestData();
        var bot = await World.JoinPlayer("passportbob");
        await World.Ticks(5);
        var p = (IServerPlayer)bot.Player;
        p.Entity.WatchedAttributes.GetOrAddTreeAttribute("ptest:ach").SetInt("kills", 4);
        WorldCounters[p.PlayerUID] = 2;
        var system = Sapi.ModLoader.GetModSystem<PassportModSystem>();
        system.Export(p.PlayerUID, "bob_export");

        p.Entity.WatchedAttributes.RemoveAttribute("ptest:ach");
        WorldCounters.Remove(p.PlayerUID);
        // Pretend the player is offline: drop him from the online list only for the import call.
        var server = (ServerMain)Sapi.World;
        var client = server.Clients.Values.First(c => c.Player?.PlayerUID == p.PlayerUID);
        int clientId = server.Clients.First(kv => kv.Value == client).Key;
        server.Clients.Remove(clientId);
        PassportReport report;
        try { report = system.Import("bob_export", p.PlayerUID, apply: true); }
        finally { server.Clients[clientId] = client; }

        Assert.Empty(report.Errors);
        Assert.Equal(2, WorldCounters[p.PlayerUID]);                   // world part right away
        Assert.Null(p.Entity.WatchedAttributes.GetTreeAttribute("ptest:ach"));
        Assert.Contains("bob_export", system.Ledger.Pending[p.PlayerUID]);

        // He joins: the character part is applied once.
        typeof(PassportModSystem).GetMethod("OnPlayerNowPlaying", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(system, new object[] { p });
        Assert.Equal(4, p.Entity.WatchedAttributes.GetTreeAttribute("ptest:ach").GetInt("kills"));
        Assert.False(system.Ledger.Pending.ContainsKey(p.PlayerUID));
    }

    [AtlasScenario]
    public async Task Offline_Character_Is_Readable_From_The_Savegame_Record()
    {
        var bot = await World.JoinPlayer("passportcarl");
        await World.Ticks(5);
        var p = (IServerPlayer)bot.Player;
        p.Entity.WatchedAttributes.GetOrAddTreeAttribute("ptest:ach").SetInt("kills", 7);
        p.WorldData.SetModdata("ptest-blob", new byte[] { 1, 2, 3 });

        // The exact bytes the server writes into the savegame's playerdata table at a world save.
        var server = (ServerMain)Sapi.World;
        var worldData = server.PlayerDataManager.WorldDataByUID[p.PlayerUID];
        worldData.BeforeSerialization();
        byte[] record = SerializerUtil.Serialize(worldData);

        var parsed = OfflinePlayerReader.Parse(Sapi, record, out string? error);
        Assert.Null(error);
        Assert.NotNull(parsed);
        Assert.Equal("savegame", parsed!.Source);
        Assert.Equal(7, parsed.WatchedAttributes.GetTreeAttribute("ptest:ach").GetInt("kills"));
        Assert.Equal(new byte[] { 1, 2, 3 }, parsed.Moddata["ptest-blob"]);

        // And through the server's own copy of a player who is known but not online.
        var read = OfflinePlayerReader.Read(Sapi, p.PlayerUID, out error);
        Assert.Null(error);
        Assert.Equal(7, read!.WatchedAttributes.GetTreeAttribute("ptest:ach").GetInt("kills"));

        Assert.Null(OfflinePlayerReader.Read(Sapi, "never-joined-uid", out error));
        Assert.Null(error);
    }
}
