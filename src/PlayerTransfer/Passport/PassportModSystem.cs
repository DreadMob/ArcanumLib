using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using ArcanumLib.Core;
using ArcanumLib.Persistence;
using Newtonsoft.Json.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.Server;

namespace ArcanumLib.PlayerTransfer.Passport
{
    /// <summary>What the new world has already applied from which export (so a second import changes nothing).</summary>
    public class PassportLedgerData
    {
        /// <summary>"exportId|uid|sectionId".</summary>
        public HashSet<string> Applied { get; set; } = new(StringComparer.Ordinal);

        /// <summary>uid -> exports whose character part waits for the player to join.</summary>
        public Dictionary<string, List<string>> Pending { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>"exportId|uid|sectionId" -> error of the last attempt.</summary>
        public Dictionary<string, string> Failures { get; set; } = new(StringComparer.Ordinal);

        /// <summary>"exportId|uid" -> player name, of every player whose passport was imported.</summary>
        public Dictionary<string, string> Imported { get; set; } = new(StringComparer.Ordinal);
    }

    /// <summary>Result of one export, import or dry run, for the admin.</summary>
    public sealed class PassportReport
    {
        public List<string> Lines { get; } = new();
        public List<string> Errors { get; } = new();
        public int Players { get; set; }
        public void Add(string line) => Lines.Add(line);
        public override string ToString() => string.Join("\n", Lines.Concat(Errors.Select(e => "ERROR " + e)));
    }

    /// <summary>
    /// World-to-world progress transfer. The old world writes one passport file per player
    /// (<c>ModData/alegacy-transfer/&lt;exportId&gt;/</c>, outside the world, so it survives the world change);
    /// the new world reads them and applies what <see cref="PassportPolicy" /> allows: world-level data at once,
    /// the character part (entity attributes, WorldData) when the player is next online. A ledger in the new world
    /// makes every import idempotent. Besides the explicit export, a copy of each player's passport is refreshed at
    /// logout and world save (<c>live/&lt;world&gt;/</c>) as a fallback for characters the savegame cannot give back.
    /// </summary>
    public class PassportModSystem : ModSystem
    {
        public const string DataFolder = "alegacy-transfer";
        private const long MaxPassportBytes = 32L * 1024 * 1024;

        private ICoreServerAPI? sapi;
        private IModDataStore<PassportLedgerData>? ledger;
        private PassportPolicy policy = new();

        public override bool ShouldLoad(EnumAppSide forSide) => forSide == EnumAppSide.Server;

        // After PlayerTransferModSystem (0.15), whose registry it reads.
        public override double ExecuteOrder() => 0.16;

        public override void StartServerSide(ICoreServerAPI api)
        {
            sapi = api;
            ledger = ModDataStore.GetOrCreate<PassportLedgerData>(api, "arcanumlib", "passportledger", 1);
            ReloadPolicy();
            api.Event.PlayerNowPlaying += OnPlayerNowPlaying;
            api.Event.PlayerDisconnect += OnPlayerDisconnect;
            api.Event.GameWorldSave += OnWorldSave;
            ArcanumServices.Register(this, ArcanumServiceScope.Server);
            PassportCommands.Register(api, this);
        }

        public override void Dispose()
        {
            if (sapi != null)
            {
                sapi.Event.PlayerNowPlaying -= OnPlayerNowPlaying;
                sapi.Event.PlayerDisconnect -= OnPlayerDisconnect;
                sapi.Event.GameWorldSave -= OnWorldSave;
                PlayerPassports.Clear();
            }
            ArcanumServices.Unregister<PassportModSystem>(ArcanumServiceScope.Server);
            sapi = null;
        }

        public PassportPolicy Policy => policy;
        /// <summary>Reason imports are suspended until a successful policy reload, or null.</summary>
        public string? PolicyError { get; private set; }
        public PassportLedgerData Ledger => ledger!.Data;
        public string RootPath => sapi!.GetOrCreateDataPath(DataFolder);
        public string WorldId => sapi!.World.SavegameIdentifier ?? "world";

        /// <summary>Re-reads <c>ModConfig/alegacy-transfer-policy.json</c>, writing the defaults when it is missing.</summary>
        public PassportPolicy ReloadPolicy()
        {
            try
            {
                var loaded = sapi!.LoadModConfig<PassportPolicy>(PassportPolicy.FileName);
                if (loaded == null)
                {
                    if (File.Exists(Path.Combine(Vintagestory.API.Config.GamePaths.ModConfig, PassportPolicy.FileName)))
                        throw new InvalidDataException("expected a policy object");
                    loaded = new PassportPolicy();
                    try { sapi.StoreModConfig(loaded, PassportPolicy.FileName); }
                    catch (Exception ex) { sapi.Logger.Warning("[Passport] Could not write default policy: {0}", ex.Message); }
                }
                loaded.Categories = new(loaded.Categories ?? PassportPolicy.DefaultCategories(), StringComparer.OrdinalIgnoreCase);
                loaded.Players = new(loaded.Players ?? new(), StringComparer.OrdinalIgnoreCase);
                var problems = loaded.Problems().ToList();
                if (problems.Count != 0) throw new InvalidDataException(string.Join(", ", problems));
                policy = loaded;
                PolicyError = null;
            }
            catch (Exception ex)
            {
                PolicyError = $"Fix {PassportPolicy.FileName} and reload the policy before importing: {ex.Message}";
                sapi!.Logger.Error("[Passport] {0}", PolicyError);
            }
            return policy;
        }

        // ================================================================== building a passport

        /// <summary>Everything this world knows about the player, as a passport (nothing is changed).</summary>
        public PlayerPassportFile Build(string uid, string name, string exportId, List<string>? problems = null)
        {
            var passport = new PlayerPassportFile
            {
                ExportId = exportId,
                SourceWorld = WorldId,
                PlayerUid = uid,
                PlayerName = name,
                ExportedAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            };

            // The character: live entity, else the savegame, else the last logout copy.
            ITreeAttribute? attributes = null;
            Dictionary<string, byte[]>? moddata = null;
            if (Online(uid) is { Entity: not null } online)
            {
                attributes = online.Entity.WatchedAttributes;
                moddata = PlayerDataTransfer.WorldModdata
                    .Select(k => (k, v: online.WorldData.GetModdata(k)))
                    .Where(x => x.v != null)
                    .ToDictionary(x => x.k, x => x.v!);
                passport.EntitySource = "online";
            }
            else
            {
                var offline = OfflinePlayerReader.Read(sapi!, uid, out string? error);
                if (offline != null)
                {
                    attributes = offline.WatchedAttributes;
                    moddata = offline.Moddata;
                    passport.EntitySource = "savegame";
                }
                else if (error != null)
                {
                    problems?.Add($"{name}: character not readable from the savegame ({error})");
                }
            }

            if (attributes != null)
            {
                passport.Sections.AddRange(EntitySections(attributes));
                passport.Sections.AddRange(WorldDataSections(moddata ?? new Dictionary<string, byte[]>()));
            }
            else if (ReadLive(uid) is { } live)
            {
                passport.Sections.AddRange(live.Sections.Where(s => PlayerPassports.NeedsOnlinePlayer(s.Id)));
                passport.EntitySource = "live";
            }

            passport.Sections.AddRange(ServerDataSections(uid));

            var ctx = new PassportExportContext(sapi!, uid, name);
            foreach (var section in PlayerPassports.Sections)
            {
                try
                {
                    var data = section.Export(ctx);
                    if (data == null || (data is JContainer c && !c.HasValues)) continue;
                    passport.Sections.Add(new PassportSection { Id = section.Id, Category = section.Category, Version = section.Version, Data = data });
                }
                catch (Exception ex)
                {
                    problems?.Add($"{name}: section '{section.Id}' failed ({ex.Message})");
                    sapi!.Logger.Error("[Passport] export of '{0}' for {1} failed: {2}", section.Id, uid, ex);
                }
            }
            return passport;
        }

        /// <summary>The registered progress attributes of a character, one section per category.</summary>
        public static IEnumerable<PassportSection> EntitySections(ITreeAttribute wa)
        {
            var categoryByKey = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var selector in PlayerDataTransfer.Selectors)
            {
                string? cat = PlayerDataTransfer.SelectorCategory(selector);
                IEnumerable<string> keys;
                try { keys = selector(wa) ?? Enumerable.Empty<string>(); } catch { continue; }
                foreach (var k in keys)
                    if (!string.IsNullOrEmpty(k)) categoryByKey[k] = cat ?? PlayerPassports.CategoryOf(k);
            }
            foreach (var kv in wa.ToList())
                if (PlayerDataTransfer.IsTransferredKey(kv.Key) && !categoryByKey.ContainsKey(kv.Key))
                    categoryByKey[kv.Key] = PlayerPassports.CategoryOf(kv.Key);

            foreach (var group in categoryByKey.Where(kv => wa.HasAttribute(kv.Key)).GroupBy(kv => kv.Value).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                var tree = new TreeAttribute();
                foreach (var kv in group.OrderBy(kv => kv.Key, StringComparer.Ordinal)) tree[kv.Key] = wa[kv.Key].Clone();
                yield return new PassportSection
                {
                    Id = PlayerPassports.EntitySectionPrefix + group.Key,
                    Category = group.Key,
                    Data = new JObject
                    {
                        ["keys"] = new JArray(group.Select(kv => kv.Key).OrderBy(k => k, StringComparer.Ordinal)),
                        ["tree"] = Convert.ToBase64String(tree.ToBytes()),
                    },
                };
            }
        }

        private static IEnumerable<PassportSection> WorldDataSections(Dictionary<string, byte[]> moddata)
        {
            var registered = new HashSet<string>(PlayerDataTransfer.WorldModdata, StringComparer.OrdinalIgnoreCase);
            foreach (var group in moddata.Where(kv => registered.Contains(kv.Key) && kv.Value != null)
                         .GroupBy(kv => PlayerPassports.CategoryOf(kv.Key)).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                var obj = new JObject();
                foreach (var kv in group.OrderBy(kv => kv.Key, StringComparer.Ordinal)) obj[kv.Key] = Convert.ToBase64String(kv.Value);
                yield return new PassportSection { Id = PlayerPassports.WorldDataSectionPrefix + group.Key, Category = group.Key, Data = obj };
            }
        }

        private IEnumerable<PassportSection> ServerDataSections(string uid)
        {
            var custom = sapi!.PlayerData.GetPlayerDataByUid(uid)?.CustomPlayerData;
            if (custom == null) yield break;
            foreach (var group in custom.Where(kv => PlayerDataTransfer.IsTransferredCustomDataKey(kv.Key))
                         .GroupBy(kv => PlayerPassports.CategoryOf(kv.Key)).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                var obj = new JObject();
                foreach (var kv in group.OrderBy(kv => kv.Key, StringComparer.Ordinal)) obj[kv.Key] = kv.Value;
                yield return new PassportSection { Id = PlayerPassports.ServerDataSectionPrefix + group.Key, Category = group.Key, Data = obj };
            }
        }

        // ================================================================== export

        /// <summary>Writes the passports of everyone who ever joined (or one player) into a new export folder.</summary>
        public PassportReport Export(string? onlyUid = null, string? exportId = null)
        {
            var report = new PassportReport();
            exportId ??= DateTime.UtcNow.ToString("yyyy-MM-dd-HHmmss", CultureInfo.InvariantCulture);
            if (!IsSafeId(exportId)) throw new ArgumentException("export id may only contain letters, digits, '-' and '_'");
            string dir = Path.Combine(RootPath, exportId);
            Directory.CreateDirectory(dir);

            var manifest = new PassportManifest
            {
                ExportId = exportId,
                SourceWorld = WorldId,
                ExportedAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            };

            var players = sapi!.PlayerData.PlayerDataByUid.Values
                .Where(p => p != null && !string.IsNullOrEmpty(p.PlayerUID))
                .Where(p => onlyUid == null || string.Equals(p.PlayerUID, onlyUid, StringComparison.OrdinalIgnoreCase))
                .OrderBy(p => p.LastKnownPlayername, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var problems = new List<string>();
            if (onlyUid == null)
            {
                var wctx = new PassportExportContext(sapi, "", "");
                foreach (var section in PlayerPassports.WorldSections)
                {
                    try
                    {
                        var data = section.Export(wctx);
                        if (data == null || (data is JContainer c && !c.HasValues)) continue;
                        manifest.World.Add(new PassportSection { Id = section.Id, Category = section.Category, Version = section.Version, Data = data });
                    }
                    catch (Exception ex)
                    {
                        problems.Add($"world section '{section.Id}' failed ({ex.Message})");
                        sapi.Logger.Error("[Passport] export of world section '{0}' failed: {1}", section.Id, ex);
                    }
                }
            }

            foreach (var p in players)
            {
                string name = p.LastKnownPlayername ?? p.PlayerUID;
                try
                {
                    var passport = Build(p.PlayerUID, name, exportId, problems);
                    string file = FileNameFor(p.PlayerUID);
                    byte[] bytes = Encoding.UTF8.GetBytes(PassportJson.Write(passport));
                    WriteAtomic(Path.Combine(dir, file), bytes);
                    manifest.Players.Add(new PassportManifestEntry
                    {
                        Uid = p.PlayerUID, Name = name, File = file, Sha256 = Sha256(bytes),
                        Sections = passport.Sections.Count, EntitySource = passport.EntitySource,
                    });
                }
                catch (Exception ex)
                {
                    manifest.Failed.Add(new PassportManifestEntry { Uid = p.PlayerUID, Name = name, Reason = ex.Message });
                    sapi.Logger.Error("[Passport] export of {0} ({1}) failed: {2}", name, p.PlayerUID, ex);
                }
            }

            WriteAtomic(Path.Combine(dir, "manifest.json"), Encoding.UTF8.GetBytes(PassportJson.Write(manifest)));
            report.Players = manifest.Players.Count;
            report.Add($"Export '{exportId}': {manifest.Players.Count} passports written to {dir}" +
                       (manifest.World.Count > 0 ? $", server-wide: {string.Join(", ", manifest.World.Select(w => w.Id))}" : ""));
            foreach (var g in manifest.Players.GroupBy(e => e.EntitySource).OrderBy(g => g.Key))
                report.Add($"  character from {g.Key}: {g.Count()}");
            foreach (var f in manifest.Failed) report.Errors.Add($"{f.Name}: {f.Reason}");
            foreach (var problem in problems) report.Add("  note: " + problem);
            sapi.Logger.Notification("[Passport] export {0}: {1} players, {2} failed", exportId, manifest.Players.Count, manifest.Failed.Count);
            return report;
        }

        // ================================================================== live copies

        private void OnPlayerDisconnect(IServerPlayer player)
        {
            if (!policy.WriteLiveCopies || PolicyError != null || player?.Entity == null) return;
            WriteLive(player);
        }

        private void OnWorldSave()
        {
            if (!policy.WriteLiveCopies || PolicyError != null) return;
            foreach (var player in sapi!.World.AllOnlinePlayers.OfType<IServerPlayer>())
                if (player.Entity != null) WriteLive(player);
        }

        private void WriteLive(IServerPlayer player)
        {
            try
            {
                var passport = Build(player.PlayerUID, player.PlayerName, "live");
                string dir = Path.Combine(RootPath, "live", SafeFolder(WorldId));
                Directory.CreateDirectory(dir);
                WriteAtomic(Path.Combine(dir, FileNameFor(player.PlayerUID)), Encoding.UTF8.GetBytes(PassportJson.Write(passport)));
            }
            catch (Exception ex)
            {
                sapi!.Logger.Warning("[Passport] live copy of {0} not written: {1}", player.PlayerName, ex.Message);
            }
        }

        /// <summary>This world's last logout/save copy of a player's passport.</summary>
        public PlayerPassportFile? ReadLive(string uid)
        {
            string path = Path.Combine(RootPath, "live", SafeFolder(WorldId), FileNameFor(uid));
            if (!File.Exists(path)) return null;
            try
            {
                var passport = PassportJson.Read<PlayerPassportFile>(File.ReadAllText(path));
                return passport != null && string.Equals(passport.PlayerUid, uid, StringComparison.Ordinal) ? passport : null;
            }
            catch { return null; }
        }

        // ================================================================== import

        /// <summary>
        /// Dry run (<paramref name="apply" /> false: nothing changes, the report says what would happen) or import of an export.
        /// <paramref name="onlyUid" /> limits it to one player.
        /// </summary>
        public PassportReport Import(string exportId, string? onlyUid, bool apply)
        {
            var report = new PassportReport();
            if (PolicyError != null) { report.Errors.Add(PolicyError); return report; }
            if (ledger?.LoadFailed == true) { report.Errors.Add("Passport ledger failed to load. Restore it before importing."); return report; }
            foreach (var problem in policy.Problems()) report.Errors.Add("policy: " + problem);
            if (report.Errors.Count != 0) return report;
            if (!IsSafeId(exportId)) { report.Errors.Add("bad export id"); return report; }
            string dir = Path.Combine(RootPath, exportId);
            string manifestPath = Path.Combine(dir, "manifest.json");
            if (!File.Exists(manifestPath)) { report.Errors.Add($"no export '{exportId}' (expected {manifestPath})"); return report; }

            var manifest = PassportJson.Read<PassportManifest>(File.ReadAllText(manifestPath));
            if (manifest == null || manifest.Format > PlayerPassportFile.CurrentFormat)
            {
                report.Errors.Add($"export '{exportId}' has an unsupported format");
                return report;
            }
            if (string.Equals(manifest.SourceWorld, WorldId, StringComparison.Ordinal))
                report.Add($"note: export '{exportId}' was written by THIS world; importing it merges the data with itself.");
            var tally = new SortedDictionary<string, int>(StringComparer.Ordinal);
            var worldHandlers = PlayerPassports.WorldSections.ToDictionary(w => w.Id, StringComparer.OrdinalIgnoreCase);
            foreach (var section in manifest.World ?? new List<PassportSection>())
            {
                var mode = policy.ModeFor(section.Category, "*", "*");
                bool done = Applied(exportId, "*", section.Id);
                report.Add($"server-wide {section.Id} ({section.Category}): {mode.ToString().ToLowerInvariant()}{(done ? " (already applied)" : "")}");
                if (!apply || done || mode == PassportMode.Skip || section.Data == null) continue;
                if (!worldHandlers.TryGetValue(section.Id, out var handler)) { report.Add($"  {section.Id}: no such system in this world"); continue; }
                var lines = new List<string>();
                try
                {
                    handler.Import(new PassportImportContext(sapi!, "", "", exportId, mode, section.Version, lines, c => policy.ModeFor(c, "*", "*")), section.Data);
                    MarkApplied(exportId, "*", section.Id);
                }
                catch (Exception ex) { MarkFailed(exportId, "*", section.Id, ex); }
                foreach (var line in lines) report.Add("  " + line);
            }
            var skippedPlayers = new List<string>();
            int waiting = 0;
            foreach (var entry in manifest.Players.Where(e => onlyUid == null || string.Equals(e.Uid, onlyUid, StringComparison.OrdinalIgnoreCase)))
            {
                if (!policy.IsEnabled(entry.Uid, entry.Name)) { skippedPlayers.Add(entry.Name); continue; }
                var passport = LoadPassport(dir, entry, out string? error);
                if (passport == null) { report.Errors.Add($"{entry.Name}: {error}"); continue; }
                report.Players++;

                foreach (var section in passport.Sections)
                {
                    var mode = policy.ModeFor(section.Category, passport.PlayerUid, passport.PlayerName);
                    string done = Applied(exportId, passport.PlayerUid, section.Id) ? " (already applied)" : "";
                    string key = $"{section.Category}: {mode.ToString().ToLowerInvariant()}{done}";
                    tally[key] = tally.TryGetValue(key, out int n) ? n + 1 : 1;
                }

                if (!apply) continue;
                var lines = new List<string>();
                ApplyWorldPart(exportId, passport, lines);
                ledger!.Data.Imported[$"{exportId}|{passport.PlayerUid}"] = passport.PlayerName;
                if (Online(passport.PlayerUid) is { Entity: not null } online)
                {
                    ApplyCharacterPart(exportId, passport, online, lines);
                    RunAfterImport(passport.PlayerUid, online);
                }
                else if (passport.Sections.Any(s => PlayerPassports.NeedsOnlinePlayer(s.Id) && !Applied(exportId, passport.PlayerUid, s.Id)))
                {
                    var list = ledger.Data.Pending.TryGetValue(passport.PlayerUid, out var l) ? l : ledger.Data.Pending[passport.PlayerUid] = new List<string>();
                    if (!list.Contains(exportId)) list.Add(exportId);
                    waiting++;
                }
                else RunAfterImport(passport.PlayerUid, null);
                if (onlyUid != null) foreach (var line in lines) report.Add("  " + line);
            }

            if (apply)
            {
                ledger!.MarkDirty();
                ledger.Save();
            }

            report.Add((apply ? "Imported" : "Would import") + $" export '{exportId}' from world {manifest.SourceWorld}: {report.Players} players" +
                       (skippedPlayers.Count > 0 ? $", left out by policy: {string.Join(", ", skippedPlayers)}" : ""));
            foreach (var kv in tally) report.Add($"  {kv.Key} — {kv.Value} section(s)");
            if (apply && waiting > 0) report.Add($"  character part waits for {waiting} player(s) to join");
            if (apply) foreach (var f in FailuresOf(exportId)) report.Errors.Add(f);
            return report;
        }

        private PlayerPassportFile? LoadPassport(string dir, PassportManifestEntry entry, out string? error)
        {
            error = null;
            if (string.IsNullOrEmpty(entry.File) || entry.File != FileNameFor(entry.Uid)) { error = "file name does not match the uid"; return null; }
            string path = Path.Combine(dir, entry.File);
            if (!File.Exists(path)) { error = "passport file is missing"; return null; }
            if (new FileInfo(path).Length > MaxPassportBytes) { error = "passport file is too large"; return null; }
            byte[] bytes = File.ReadAllBytes(path);
            if (!string.Equals(Sha256(bytes), entry.Sha256, StringComparison.OrdinalIgnoreCase)) { error = "checksum mismatch (file changed after the export)"; return null; }
            PlayerPassportFile? passport;
            try { passport = PassportJson.Read<PlayerPassportFile>(Encoding.UTF8.GetString(bytes)); }
            catch (Exception ex) { error = "unreadable: " + ex.Message; return null; }
            if (passport == null || passport.Format > PlayerPassportFile.CurrentFormat) { error = "unsupported passport format"; return null; }
            if (!string.Equals(passport.PlayerUid, entry.Uid, StringComparison.Ordinal)) { error = "uid inside the file does not match the manifest"; return null; }
            return passport;
        }

        private bool Applied(string exportId, string uid, string sectionId) => ledger!.Data.Applied.Contains($"{exportId}|{uid}|{sectionId}");

        private void MarkApplied(string exportId, string uid, string sectionId)
        {
            string key = $"{exportId}|{uid}|{sectionId}";
            ledger!.Data.Applied.Add(key);
            ledger.Data.Failures.Remove(key);
        }

        private void MarkFailed(string exportId, string uid, string sectionId, Exception ex)
        {
            ledger!.Data.Failures[$"{exportId}|{uid}|{sectionId}"] = ex.Message;
            sapi!.Logger.Error("[Passport] import of '{0}' for {1} ({2}) failed: {3}", sectionId, uid, exportId, ex);
        }

        private IEnumerable<string> FailuresOf(string exportId)
            => ledger!.Data.Failures.Where(kv => kv.Key.StartsWith(exportId + "|", StringComparison.Ordinal))
                .Select(kv => $"{NameOf(kv.Key.Split('|')[1])} / {kv.Key.Split('|')[2]}: {kv.Value}");

        private string NameOf(string uid) => sapi!.PlayerData.GetPlayerDataByUid(uid)?.LastKnownPlayername ?? uid;

        private PassportMode ModeFor(PlayerPassportFile passport, string category) => policy.ModeFor(category, passport.PlayerUid, passport.PlayerName);

        /// <summary>Mod sections and server-side player data: applied right away, online or not.</summary>
        private void ApplyWorldPart(string exportId, PlayerPassportFile passport, List<string> lines)
        {
            var sections = PlayerPassports.Sections.ToDictionary(s => s.Id, StringComparer.OrdinalIgnoreCase);
            foreach (var section in passport.Sections)
            {
                if (PlayerPassports.NeedsOnlinePlayer(section.Id) || Applied(exportId, passport.PlayerUid, section.Id)) continue;
                var mode = ModeFor(passport, section.Category);
                try
                {
                    if (section.Id.StartsWith(PlayerPassports.ServerDataSectionPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        lines.Add($"{section.Id}: {ApplyServerData(passport.PlayerUid, section, mode)}");
                        MarkApplied(exportId, passport.PlayerUid, section.Id);
                        continue;
                    }
                    if (mode == PassportMode.Skip) continue;   // not marked: a later import with another policy may still apply it
                    if (!sections.TryGetValue(section.Id, out var handler))
                    {
                        lines.Add($"{section.Id}: no such system in this world, kept in the passport");
                        continue;
                    }
                    if (section.Data == null) continue;
                    var ctx = new PassportImportContext(sapi!, passport.PlayerUid, passport.PlayerName, exportId, mode, section.Version, lines, c => ModeFor(passport, c));
                    handler.Import(ctx, section.Data);
                    MarkApplied(exportId, passport.PlayerUid, section.Id);
                }
                catch (Exception ex) { MarkFailed(exportId, passport.PlayerUid, section.Id, ex); }
            }
        }

        /// <summary>
        /// Server-side player data lives outside the world and is normally still there in the new world, so a merge
        /// never adds numbers twice: it fills only what is missing. "import" overwrites, "skip" erases the old world's keys.
        /// </summary>
        private string ApplyServerData(string uid, PassportSection section, PassportMode mode)
        {
            var custom = sapi!.PlayerData.GetPlayerDataByUid(uid)?.CustomPlayerData;
            if (custom == null) return "player unknown to this server, nothing to do";
            var data = section.Data as JObject ?? new JObject();
            int changed = 0;
            foreach (var prop in data.Properties())
            {
                string value = prop.Value.Type == JTokenType.String ? (string)prop.Value! : prop.Value.ToString();
                switch (mode)
                {
                    case PassportMode.Skip:
                        if (custom.Remove(prop.Name)) changed++;
                        break;
                    case PassportMode.Import:
                        if (!custom.TryGetValue(prop.Name, out var cur) || cur != value) { custom[prop.Name] = value; changed++; }
                        break;
                    default:
                        if (!custom.TryGetValue(prop.Name, out var have) || string.IsNullOrEmpty(have)) { custom[prop.Name] = value; changed++; }
                        break;
                }
            }
            return mode == PassportMode.Skip ? $"{changed} key(s) erased" : $"{changed} key(s) set";
        }

        /// <summary>Entity attributes and WorldData mod data of an online player.</summary>
        private void ApplyCharacterPart(string exportId, PlayerPassportFile passport, IServerPlayer player, List<string> lines)
        {
            bool entityChanged = false;
            foreach (var section in passport.Sections)
            {
                if (!PlayerPassports.NeedsOnlinePlayer(section.Id) || Applied(exportId, passport.PlayerUid, section.Id)) continue;
                var mode = ModeFor(passport, section.Category);
                if (mode == PassportMode.Skip) continue;
                try
                {
                    if (section.Id.StartsWith(PlayerPassports.EntitySectionPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        int n = ApplyEntity(player, section, mode);
                        entityChanged |= n > 0;
                        lines.Add($"{section.Id}: {n} attribute(s)");
                    }
                    else
                    {
                        int n = 0;
                        foreach (var prop in (section.Data as JObject ?? new JObject()).Properties())
                        {
                            if (mode == PassportMode.Merge && player.WorldData.GetModdata(prop.Name) != null) continue;
                            player.WorldData.SetModdata(prop.Name, Convert.FromBase64String((string)prop.Value!));
                            n++;
                        }
                        lines.Add($"{section.Id}: {n} key(s)");
                    }
                    MarkApplied(exportId, passport.PlayerUid, section.Id);
                }
                catch (Exception ex) { MarkFailed(exportId, passport.PlayerUid, section.Id, ex); }
            }

            if (entityChanged)
            {
                player.Entity.WatchedAttributes.MarkAllDirty();
                foreach (var hook in PlayerDataTransfer.AfterMergeHooks)
                {
                    try { hook(player); }
                    catch (Exception ex) { sapi!.Logger.Error("[Passport] after-merge hook failed: {0}", ex); }
                }
            }
        }

        /// <summary>Merges (shared rules), overwrites or fills the attributes of one entity section. Returns how many keys it wrote.</summary>
        public static int ApplyEntity(IServerPlayer player, PassportSection section, PassportMode mode)
        {
            string? b64 = section.Data?["tree"]?.Value<string>();
            if (string.IsNullOrEmpty(b64)) return 0;
            var snapshot = new TreeAttribute();
            snapshot.FromBytes(Convert.FromBase64String(b64));
            var wa = player.Entity.WatchedAttributes;
            int n = 0;
            foreach (var kv in snapshot.ToList())
            {
                if (mode == PassportMode.Import) { wa[kv.Key] = kv.Value.Clone(); n++; continue; }
                if (PlayerDataTransfer.IsFillOnlyKey(kv.Key))
                {
                    if (!wa.HasAttribute(kv.Key)) { wa[kv.Key] = kv.Value.Clone(); n++; }
                    continue;
                }
                var existing = wa[kv.Key];
                var merged = PlayerDataMerge.MergeAttribute(kv.Key, existing, kv.Value);
                if (merged != null && !ReferenceEquals(merged, existing)) { wa[kv.Key] = merged; n++; }
            }
            return n;
        }

        private void RunAfterImport(string uid, IServerPlayer? player)
        {
            foreach (var hook in PlayerPassports.AfterImport)
            {
                try { hook(uid, player); }
                catch (Exception ex) { sapi!.Logger.Error("[Passport] after-import hook failed for {0}: {1}", uid, ex); }
            }
        }

        private void OnPlayerNowPlaying(IServerPlayer player)
        {
            if (ledger == null || ledger.LoadFailed || player?.Entity == null || PolicyError != null) return;
            if (!ledger.Data.Pending.TryGetValue(player.PlayerUID, out var exports) || exports.Count == 0) return;
            if (!policy.IsEnabled(player.PlayerUID, player.PlayerName) || policy.Problems().Any()) return;
            foreach (var exportId in exports.ToList())
            {
                if (!IsSafeId(exportId)) continue;
                string dir = Path.Combine(RootPath, exportId);
                PlayerPassportFile? passport = null;
                string? error = "export is gone";
                try
                {
                    var manifest = PassportJson.Read<PassportManifest>(File.ReadAllText(Path.Combine(dir, "manifest.json")));
                    var entry = manifest?.Players.FirstOrDefault(e => string.Equals(e.Uid, player.PlayerUID, StringComparison.Ordinal));
                    if (entry != null) passport = LoadPassport(dir, entry, out error);
                }
                catch (Exception ex) { error = ex.Message; }

                if (passport == null)
                {
                    ledger.Data.Failures[$"{exportId}|{player.PlayerUID}|character"] = error ?? "passport not found";
                    sapi!.Logger.Error("[Passport] character part of {0} from {1} not applied: {2}", player.PlayerName, exportId, error);
                    continue;   // stays pending: the admin can restore the files and the next login retries
                }

                var lines = new List<string>();
                ApplyCharacterPart(exportId, passport, player, lines);
                exports.Remove(exportId);
                RunAfterImport(player.PlayerUID, player);
                sapi!.Logger.Notification("[Passport] {0}: character part of export {1} applied: {2}", player.PlayerName, exportId, string.Join("; ", lines));
            }
            if (exports.Count == 0) ledger.Data.Pending.Remove(player.PlayerUID);
            ledger.MarkDirty();
            ledger.Save();
        }

        /// <summary>Lines for <c>/arcanum passport status</c>.</summary>
        public PassportReport Status(string? exportId)
        {
            var report = new PassportReport();
            var exports = ledger!.Data.Imported.Keys.Select(k => k.Split('|')[0]).Distinct().OrderBy(x => x).ToList();
            if (exportId != null) exports = exports.Where(e => e == exportId).ToList();
            if (exports.Count == 0) report.Add("Nothing was imported into this world yet.");
            foreach (var e in exports)
            {
                int imported = ledger.Data.Imported.Keys.Count(k => k.StartsWith(e + "|", StringComparison.Ordinal));
                var waiting = ledger.Data.Pending.Where(kv => kv.Value.Contains(e)).Select(kv => NameOf(kv.Key)).OrderBy(n => n).ToList();
                report.Add($"Export '{e}': {imported} player(s) imported, {waiting.Count} waiting to join" + (waiting.Count > 0 ? ": " + string.Join(", ", waiting) : ""));
                foreach (var f in FailuresOf(e)) report.Errors.Add(f);
            }
            var onDisk = Directory.Exists(RootPath)
                ? Directory.GetDirectories(RootPath).Select(Path.GetFileName).Where(n => n != null && n != "live" && File.Exists(Path.Combine(RootPath, n!, "manifest.json"))).OrderBy(n => n).ToList()
                : new List<string?>();
            report.Add("Exports on disk: " + (onDisk.Count > 0 ? string.Join(", ", onDisk) : "none"));
            return report;
        }

        // ================================================================== helpers

        private IServerPlayer? Online(string uid)
            => sapi!.World.AllOnlinePlayers.FirstOrDefault(pl => string.Equals(pl.PlayerUID, uid, StringComparison.OrdinalIgnoreCase)) as IServerPlayer;

        /// <summary>Player uids may hold '/', '+' and '='; the file name is the uid with those replaced.</summary>
        public static string FileNameFor(string uid)
        {
            var sb = new StringBuilder(uid.Length + 5);
            foreach (char c in uid) sb.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : c == '/' ? '_' : c == '+' ? '-' : '~');
            return sb.Append(".json").ToString();
        }

        private static string SafeFolder(string s) => FileNameFor(s).Replace(".json", "");

        public static bool IsSafeId(string id) => !string.IsNullOrWhiteSpace(id) && id.Length <= 64 && id.All(c => char.IsLetterOrDigit(c) || c == '-' || c == '_') && !id.Equals("live", StringComparison.OrdinalIgnoreCase);

        public static string Sha256(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

        private static void WriteAtomic(string path, byte[] bytes)
        {
            string tmp = path + ".tmp";
            File.WriteAllBytes(tmp, bytes);
            File.Move(tmp, path, overwrite: true);
        }
    }
}
