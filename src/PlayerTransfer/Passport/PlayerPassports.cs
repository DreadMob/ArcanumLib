using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using Vintagestory.API.Server;

namespace ArcanumLib.PlayerTransfer.Passport
{
    /// <summary>What a section's export gets: the player and the old world.</summary>
    public sealed class PassportExportContext
    {
        public ICoreServerAPI Sapi { get; }
        public string Uid { get; }
        public string Name { get; }

        public PassportExportContext(ICoreServerAPI sapi, string uid, string name)
        {
            Sapi = sapi;
            Uid = uid;
            Name = name;
        }
    }

    /// <summary>What a section's import gets: the player, the new world and what the policy wants done.</summary>
    public sealed class PassportImportContext
    {
        public ICoreServerAPI Sapi { get; }
        public string Uid { get; }
        public string Name { get; }
        public string ExportId { get; }
        public PassportMode Mode { get; }

        /// <summary>Version of the section as it was written (to upgrade old data step by step).</summary>
        public int FromVersion { get; }

        /// <summary>Lines for the admin report.</summary>
        public List<string> Report { get; }

        /// <summary>Whether another category is carried over for this player (e.g. "records" inside a reputation entry).</summary>
        public Func<string, PassportMode> ModeOf { get; }

        public PassportImportContext(ICoreServerAPI sapi, string uid, string name, string exportId, PassportMode mode, int fromVersion,
            List<string> report, Func<string, PassportMode> modeOf)
        {
            Sapi = sapi;
            Uid = uid;
            Name = name;
            ExportId = exportId;
            Mode = mode;
            FromVersion = fromVersion;
            Report = report;
            ModeOf = modeOf;
        }

        public void Note(string sectionId, string what) => Report.Add($"{sectionId}: {what}");
    }

    /// <summary>A mod's world-level per-player data, written into the passport and applied in the new world.</summary>
    public interface IPlayerPassportSection
    {
        string Id { get; }
        string Category { get; }
        int Version { get; }

        /// <summary>The player's data, or null when there is none. Runs on the server thread; the player may be offline.</summary>
        JToken? Export(PassportExportContext ctx);

        /// <summary>
        /// Applies the data in the new world (immediately, the player may be offline). Never called for
        /// <see cref="PassportMode.Skip" />, and at most once per export, player and section.
        /// </summary>
        void Import(PassportImportContext ctx, JToken data);
    }

    /// <summary>
    /// Registry for world-to-world passports, next to the account-transfer registry
    /// (<see cref="PlayerDataTransfer" />): entity attributes, WorldData mod data and server-side player data
    /// registered there are carried by the passport automatically; here mods add their world-level sections and
    /// say which category each piece belongs to.
    /// </summary>
    public static class PlayerPassports
    {
        private static readonly object Gate = new();
        private static readonly List<IPlayerPassportSection> SectionList = new();
        private static readonly List<IPlayerPassportSection> WorldSectionList = new();
        private static readonly Dictionary<string, string> KeyCategories = new(StringComparer.OrdinalIgnoreCase);
        private static readonly List<Action<string, IServerPlayer?>> AfterImportHooks = new();

        /// <summary>Registers (or replaces, by id) a world-level section.</summary>
        public static void Register(IPlayerPassportSection section)
        {
            if (section == null || string.IsNullOrWhiteSpace(section.Id)) return;
            if (IsBuiltInId(section.Id)) throw new ArgumentException($"passport section id '{section.Id}' is reserved");
            lock (Gate)
            {
                SectionList.RemoveAll(s => string.Equals(s.Id, section.Id, StringComparison.OrdinalIgnoreCase));
                SectionList.Add(section);
            }
        }

        /// <summary>Registers a section from two delegates over a plain data type (serialized as JSON).</summary>
        public static void Register<T>(string id, string category, int version, Func<PassportExportContext, T?> export, Action<PassportImportContext, T> import)
            where T : class
            => Register(new DelegateSection<T>(id, category, version, export, import));

        /// <summary>
        /// A server-wide record that belongs to no single player (who was first to earn a one-of-a-kind reward, first
        /// boss kills). Written once into the export's manifest and applied once per export, before the players.
        /// The import context's <see cref="PassportImportContext.Uid" /> is empty; the mode is the common one for the category.
        /// </summary>
        public static void RegisterWorld<T>(string id, string category, int version, Func<PassportExportContext, T?> export, Action<PassportImportContext, T> import)
            where T : class
        {
            if (string.IsNullOrWhiteSpace(id)) return;
            var section = new DelegateSection<T>(id, category, version, export, import);
            lock (Gate)
            {
                WorldSectionList.RemoveAll(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase));
                WorldSectionList.Add(section);
            }
        }

        public static IReadOnlyList<IPlayerPassportSection> WorldSections { get { lock (Gate) return WorldSectionList.ToList(); } }

        /// <summary>
        /// The common case: a store keyed by player uid. Export copies the player's entry; import merges it into the
        /// new world's entry with <paramref name="merge" /> (default: the shared merge rules), or replaces it in "import" mode.
        /// <paramref name="changed" /> marks the store dirty. Lock inside the delegates if the store is shared with other threads.
        /// </summary>
        public static void RegisterUidEntry<TValue>(string id, string category, int version, Func<IDictionary<string, TValue>?> store,
            Action changed, Func<TValue, TValue, TValue>? merge = null)
            where TValue : class
        {
            Register<TValue>(id, category, version,
                ctx => store() is { } dict && dict.TryGetValue(ctx.Uid, out var value) ? value : null,
                (ctx, incoming) =>
                {
                    var dict = store();
                    if (dict == null) return;
                    if (ctx.Mode == PassportMode.Merge && dict.TryGetValue(ctx.Uid, out var existing) && existing != null)
                        dict[ctx.Uid] = merge != null ? merge(existing, incoming) : PlayerDataMerge.MergeValues(existing, incoming);
                    else
                        dict[ctx.Uid] = incoming;
                    changed();
                    ctx.Note(id, ctx.Mode == PassportMode.Merge ? "merged" : "imported");
                });
        }

        /// <summary>
        /// The category of entity attributes, WorldData keys or server-side player data keys starting with
        /// <paramref name="keyPrefix" /> (the longest matching prefix wins; unmatched keys are "progress").
        /// </summary>
        public static void SetCategory(string keyPrefix, string category)
        {
            if (string.IsNullOrWhiteSpace(keyPrefix) || string.IsNullOrWhiteSpace(category)) return;
            lock (Gate) KeyCategories[keyPrefix] = category;
        }

        /// <summary>Runs after a player's passport was applied (world part at import, entity part on join; player null when offline).</summary>
        public static void OnAfterImport(Action<string, IServerPlayer?> hook)
        {
            if (hook == null) return;
            lock (Gate) AfterImportHooks.Add(hook);
        }

        public static IReadOnlyList<IPlayerPassportSection> Sections { get { lock (Gate) return SectionList.ToList(); } }
        internal static IReadOnlyList<Action<string, IServerPlayer?>> AfterImport { get { lock (Gate) return AfterImportHooks.ToList(); } }

        public static string CategoryOf(string key)
        {
            if (string.IsNullOrEmpty(key)) return PassportCategories.Progress;
            lock (Gate)
            {
                string? best = null;
                foreach (var prefix in KeyCategories.Keys)
                    if (key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && (best == null || prefix.Length > best.Length))
                        best = prefix;
                return best != null ? KeyCategories[best] : PassportCategories.Progress;
            }
        }

        public const string EntitySectionPrefix = "entity/";
        public const string WorldDataSectionPrefix = "worlddata/";
        public const string ServerDataSectionPrefix = "serverdata/";

        internal static bool IsBuiltInId(string id)
            => id.StartsWith(EntitySectionPrefix, StringComparison.OrdinalIgnoreCase)
               || id.StartsWith(WorldDataSectionPrefix, StringComparison.OrdinalIgnoreCase)
               || id.StartsWith(ServerDataSectionPrefix, StringComparison.OrdinalIgnoreCase);

        /// <summary>Sections applied only while the player is online (they live on the player's character).</summary>
        internal static bool NeedsOnlinePlayer(string id)
            => id.StartsWith(EntitySectionPrefix, StringComparison.OrdinalIgnoreCase)
               || id.StartsWith(WorldDataSectionPrefix, StringComparison.OrdinalIgnoreCase);

        internal static void Clear()
        {
            lock (Gate)
            {
                SectionList.Clear();
                WorldSectionList.Clear();
                KeyCategories.Clear();
                AfterImportHooks.Clear();
            }
        }

        private sealed class DelegateSection<T> : IPlayerPassportSection where T : class
        {
            private readonly Func<PassportExportContext, T?> export;
            private readonly Action<PassportImportContext, T> import;
            public string Id { get; }
            public string Category { get; }
            public int Version { get; }

            public DelegateSection(string id, string category, int version, Func<PassportExportContext, T?> export, Action<PassportImportContext, T> import)
            {
                Id = id;
                Category = category;
                Version = version;
                this.export = export;
                this.import = import;
            }

            public JToken? Export(PassportExportContext ctx) => PassportJson.ToToken(export(ctx));

            public void Import(PassportImportContext ctx, JToken data)
            {
                var value = PassportJson.FromToken<T>(data);
                if (value != null) import(ctx, value);
            }
        }
    }
}
