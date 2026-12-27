using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ArcanumLib.PlayerTransfer.Passport
{
    /// <summary>
    /// One player's progress, written by the old world and read by the new one (<c>/arcanum passport</c>).
    /// Every system puts its own section in; which sections the new world applies is decided at import
    /// time by <see cref="PassportPolicy" />, so the choice can change without going back to the old world.
    /// </summary>
    public sealed class PlayerPassportFile
    {
        /// <summary>Format of the passport file itself. Sections carry their own version.</summary>
        public const int CurrentFormat = 1;

        public int Format { get; set; } = CurrentFormat;
        public string ExportId { get; set; } = "";
        public string SourceWorld { get; set; } = "";
        public string PlayerUid { get; set; } = "";
        public string PlayerName { get; set; } = "";
        public long ExportedAtMs { get; set; }

        /// <summary>Where the entity half came from: "online", "savegame", "live" (last logout copy) or "none".</summary>
        public string EntitySource { get; set; } = "none";

        public List<PassportSection> Sections { get; set; } = new();
    }

    public sealed class PassportSection
    {
        /// <summary>Stable id ("reputation", "entity/achievements", "serverdata").</summary>
        public string Id { get; set; } = "";
        public string Category { get; set; } = PassportCategories.Progress;
        public int Version { get; set; } = 1;
        public JToken? Data { get; set; }
    }

    /// <summary>The list of passports of one export (<c>ModData/alegacy-transfer/&lt;exportId&gt;/manifest.json</c>).</summary>
    public sealed class PassportManifest
    {
        public int Format { get; set; } = PlayerPassportFile.CurrentFormat;
        public string ExportId { get; set; } = "";
        public string SourceWorld { get; set; } = "";
        public long ExportedAtMs { get; set; }
        public List<PassportManifestEntry> Players { get; set; } = new();

        /// <summary>Server-wide records that belong to no single player ("first on the server" claims), applied once per export.</summary>
        public List<PassportSection> World { get; set; } = new();

        /// <summary>Players that could not be written, with the reason.</summary>
        public List<PassportManifestEntry> Failed { get; set; } = new();
    }

    public sealed class PassportManifestEntry
    {
        public string Uid { get; set; } = "";
        public string Name { get; set; } = "";
        public string File { get; set; } = "";
        public string Sha256 { get; set; } = "";
        public int Sections { get; set; }
        public string EntitySource { get; set; } = "";
        public string? Reason { get; set; }
    }

    /// <summary>Category names used by the shipped systems. A mod may use its own; unknown ones default to merge.</summary>
    public static class PassportCategories
    {
        public const string Achievements = "achievements";
        public const string Titles = "titles";
        public const string QuestsCompleted = "quests-completed";
        public const string QuestsActive = "quests-active";
        public const string Reputation = "reputation";
        public const string Runes = "runes";
        public const string Cosmetics = "cosmetics";
        public const string Playtime = "playtime";
        public const string Counters = "counters";
        public const string Moderation = "moderation";
        public const string Settings = "settings";
        public const string ActivityLog = "activity-log";
        public const string Records = "records";
        public const string Cooldowns = "cooldowns";
        public const string Progress = "progress";
    }

    /// <summary>What the import does with one category.</summary>
    public enum PassportMode
    {
        /// <summary>Combined with what the player already has in the new world (counters add up, levels/flags keep the best).</summary>
        Merge,
        /// <summary>The passport's value replaces the new world's.</summary>
        Import,
        /// <summary>Not carried over. Data the server keeps outside the world (and so would survive by itself) is erased.</summary>
        Skip
    }

    /// <summary>
    /// <c>ModConfig/alegacy-transfer-policy.json</c>: one mode per category, plus per-player overrides
    /// (a player can be left out entirely or get his own set of categories on top of the common one).
    /// </summary>
    public sealed class PassportPolicy
    {
        public const string FileName = "alegacy-transfer-policy.json";

        /// <summary>Write fallback character snapshots on disconnect and world save. Existing files are retained.</summary>
        public bool WriteLiveCopies { get; set; } = true;

        public Dictionary<string, string> Categories { get; set; } = DefaultCategories();

        /// <summary>Key: player name or uid.</summary>
        public Dictionary<string, PassportPlayerPolicy> Players { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        public static Dictionary<string, string> DefaultCategories() => new(StringComparer.OrdinalIgnoreCase)
        {
            [PassportCategories.Achievements] = "merge",
            [PassportCategories.Titles] = "merge",
            [PassportCategories.QuestsCompleted] = "merge",
            [PassportCategories.Reputation] = "merge",
            [PassportCategories.Runes] = "merge",
            [PassportCategories.Cosmetics] = "merge",
            [PassportCategories.Playtime] = "merge",
            [PassportCategories.Counters] = "merge",
            [PassportCategories.Moderation] = "import",
            [PassportCategories.Settings] = "import",
            [PassportCategories.Progress] = "merge",
            [PassportCategories.ActivityLog] = "skip",
            [PassportCategories.Records] = "skip",
            [PassportCategories.Cooldowns] = "skip",
            [PassportCategories.QuestsActive] = "skip",
        };

        /// <summary>Whether this player's passport is imported at all.</summary>
        public bool IsEnabled(string uid, string name) => Find(uid, name)?.Enabled ?? true;

        /// <summary>The mode for a category: the player's own override, else the common setting, else merge.</summary>
        public PassportMode ModeFor(string category, string uid, string name)
        {
            var player = Find(uid, name);
            if (player?.Categories != null && player.Categories.TryGetValue(category, out var own) && TryParseMode(own, out var ownMode))
                return ownMode;
            var common = Categories ?? DefaultCategories();
            if (common.TryGetValue(category, out var raw) && TryParseMode(raw, out var mode)) return mode;
            return PassportMode.Merge;
        }

        private PassportPlayerPolicy? Find(string uid, string name)
        {
            if (Players == null || Players.Count == 0) return null;
            foreach (var kv in Players)
                if (string.Equals(kv.Key, uid, StringComparison.OrdinalIgnoreCase) || string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase))
                    return kv.Value;
            return null;
        }

        public static bool TryParseMode(string? raw, out PassportMode mode)
        {
            switch ((raw ?? "").Trim().ToLowerInvariant())
            {
                case "merge": mode = PassportMode.Merge; return true;
                case "import": case "replace": mode = PassportMode.Import; return true;
                case "skip": case "never": case "off": mode = PassportMode.Skip; return true;
                default: mode = PassportMode.Merge; return false;
            }
        }

        /// <summary>Unknown mode words, for the admin (a typo would otherwise silently merge).</summary>
        public IEnumerable<string> Problems()
        {
            foreach (var kv in Categories ?? new Dictionary<string, string>())
                if (!TryParseMode(kv.Value, out _)) yield return $"category '{kv.Key}': unknown mode '{kv.Value}'";
            foreach (var p in Players ?? new Dictionary<string, PassportPlayerPolicy>())
            {
                if (p.Value == null || p.Value.Categories == null)
                {
                    yield return $"player '{p.Key}': expected a player policy with categories";
                    continue;
                }
                foreach (var kv in p.Value.Categories)
                    if (!TryParseMode(kv.Value, out _)) yield return $"player '{p.Key}', category '{kv.Key}': unknown mode '{kv.Value}'";
            }
        }
    }

    public sealed class PassportPlayerPolicy
    {
        public bool Enabled { get; set; } = true;
        public Dictionary<string, string> Categories { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Serializer settings shared by every passport file (stable, readable, no type names).</summary>
    public static class PassportJson
    {
        public static readonly JsonSerializerSettings Settings = new()
        {
            Formatting = Formatting.Indented,
            NullValueHandling = NullValueHandling.Ignore,
            TypeNameHandling = TypeNameHandling.None,
            MaxDepth = 64,
        };

        public static readonly JsonSerializer Serializer = JsonSerializer.Create(Settings);

        public static string Write<T>(T value) => JsonConvert.SerializeObject(value, Settings);
        public static T? Read<T>(string json) => JsonConvert.DeserializeObject<T>(json, Settings);
        public static JToken? ToToken(object? value) => value == null ? null : JToken.FromObject(value, Serializer);
        public static T? FromToken<T>(JToken? token) => token == null || token.Type == JTokenType.Null ? default : token.ToObject<T>(Serializer);
    }
}
