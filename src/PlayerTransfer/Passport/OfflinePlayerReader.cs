using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.Server;
using Vintagestory.API.Util;
using Vintagestory.Common;
using Vintagestory.Server;

namespace ArcanumLib.PlayerTransfer.Passport
{
    /// <summary>
    /// Reads the character of a player who is not online: the entity attributes (achievements, titles, runes…)
    /// and the WorldData mod data. The game offers no public way to do this, so it reads what the server itself
    /// reads at login: the in-memory copy of a player who left since the server started, else the player's
    /// record in the savegame, deserialized exactly as <c>ServerWorldPlayerData.Init</c> does (without spawning anything).
    /// Read-only: nothing is written back.
    /// </summary>
    public static class OfflinePlayerReader
    {
        public sealed class Result
        {
            public ITreeAttribute WatchedAttributes { get; init; } = new TreeAttribute();
            public ITreeAttribute Attributes { get; init; } = new TreeAttribute();
            public Dictionary<string, byte[]> Moddata { get; init; } = new();

            /// <summary>"memory" or "savegame".</summary>
            public string Source { get; init; } = "";
        }

        private static readonly FieldInfo? ChunkThreadField = typeof(ServerMain).GetField("chunkThread", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly FieldInfo? EntitySerializedField = typeof(ServerWorldPlayerData).GetField("EntityPlayerSerialized", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

        /// <summary>The player's stored character, or null when this world has none (never joined, or unreadable — see <paramref name="error" />).</summary>
        public static Result? Read(ICoreServerAPI sapi, string uid, out string? error)
        {
            error = null;
            if (sapi.World is not ServerMain server)
            {
                error = "not a dedicated/integrated server world";
                return null;
            }

            if (server.PlayerDataManager.WorldDataByUID.TryGetValue(uid, out var memory) && memory?.EntityPlayer != null)
            {
                return new Result
                {
                    WatchedAttributes = memory.EntityPlayer.WatchedAttributes,
                    Attributes = memory.EntityPlayer.Attributes,
                    Moddata = new Dictionary<string, byte[]>(memory.ModData ?? new Dictionary<string, byte[]>()),
                    Source = "memory",
                };
            }

            try
            {
                var chunkThread = ChunkThreadField?.GetValue(server);
                var db = chunkThread?.GetType().GetField("gameDatabase", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)?.GetValue(chunkThread) as GameDatabase;
                if (db == null)
                {
                    error = "savegame database is not reachable (game version changed?)";
                    return null;
                }
                byte[]? bytes = db.GetPlayerData(uid);
                if (bytes == null || bytes.Length == 0) return null;
                return Parse(sapi, bytes, out error);
            }
            catch (Exception ex)
            {
                error = ex.GetType().Name + ": " + ex.Message;
                return null;
            }
        }

        /// <summary>Parses one savegame player record (the bytes of the <c>playerdata</c> table).</summary>
        public static Result? Parse(ICoreServerAPI sapi, byte[] record, out string? error)
        {
            error = null;
            var worldData = SerializerUtil.Deserialize<ServerWorldPlayerData>(record);
            var moddata = new Dictionary<string, byte[]>(worldData?.ModData ?? new Dictionary<string, byte[]>());
            var entityBytes = EntitySerializedField?.GetValue(worldData) as byte[];
            if (EntitySerializedField == null)
            {
                error = "the game's player record has no EntityPlayerSerialized field (game version changed?)";
                return null;
            }
            if (entityBytes == null || entityBytes.Length == 0)
                return new Result { Moddata = moddata, Source = "savegame" };

            using var input = new MemoryStream(entityBytes);
            using var reader = new BinaryReader(input);
            string className = reader.ReadString();
            if (sapi.ClassRegistry.CreateEntity(className) is not EntityPlayer entity)
            {
                error = $"entity class '{className}' is not a player";
                return null;
            }
            entity.Code = new AssetLocation("game:player");
            entity.FromBytes(reader, false);
            return new Result { WatchedAttributes = entity.WatchedAttributes, Attributes = entity.Attributes, Moddata = moddata, Source = "savegame" };
        }
    }
}
