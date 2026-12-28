using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using ArcanumLib.Core;
using ArcanumLib.Persistence;
using ArcanumLib.PlayerTransfer.Passport;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.Server;

namespace ArcanumLib.PlayerTransfer
{
    /// <summary>A transfer whose entity-attribute half is still waiting for one of the accounts to join.</summary>
    public class PendingPlayerTransfer
    {
        public string FromUid { get; set; } = "";
        public string ToUid { get; set; } = "";
        public string FromName { get; set; } = "";
        public string ToName { get; set; } = "";
        public long CreatedMs { get; set; }

        /// <summary>The source's progress attributes, lifted off its entity (TreeAttribute bytes, base64).</summary>
        public string? Snapshot { get; set; }
        public string? PrivateSnapshot { get; set; }

        /// <summary>The source's registered WorldData mod-data blobs (key -> base64).</summary>
        public Dictionary<string, string> Moddata { get; set; } = new();
        public bool Extracted { get; set; }
        public bool ClaimLimitsOnly { get; set; }
    }

    // Read offline characters without rewriting the game's entire serialized player record.
    // Only the exact keys captured here are removed at the source's next login, before gameplay.
    public sealed class TransferCleanup
    {
        public bool ClaimLimitsOnly { get; set; }
        public string[] Watched { get; set; } = Array.Empty<string>();
        public string[] Private { get; set; } = Array.Empty<string>();
        public string[] Moddata { get; set; } = Array.Empty<string>();
    }

    public class PendingPlayerTransferData
    {
        public List<PendingPlayerTransfer> Pending { get; set; } = new();
        public Dictionary<string, TransferCleanup> Cleanup { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Runs account transfers: every registered <see cref="IPlayerDataTransfer" /> immediately,
    /// server-side player data (CustomPlayerData) immediately, and the progress WatchedAttributes
    /// from the live character or its saved record. Only delivery needs an online target.
    /// </summary>
    public partial class PlayerTransferModSystem : ModSystem
    {
        private ICoreServerAPI? sapi;
        private IModDataStore<PendingPlayerTransferData>? store;

        public override bool ShouldLoad(EnumAppSide forSide) => forSide == EnumAppSide.Server;

        // After ArcanumDataModSystem, which registers the ModDataStore registry.
        public override double ExecuteOrder() => 0.15;

        public override void StartServerSide(ICoreServerAPI api)
        {
            sapi = api;
            store = ModDataStore.GetOrCreate<PendingPlayerTransferData>(api, "arcanumlib", "playertransfer", 1);
            api.Event.PlayerJoin += OnPlayerJoin;
            api.Event.PlayerNowPlaying += OnPlayerNowPlaying;
            ArcanumServices.Register(this, ArcanumServiceScope.Server);
            PlayerTransferCommands.Register(api, this);
        }

        public override void Dispose()
        {
            if (sapi != null)
            {
                sapi.Event.PlayerJoin -= OnPlayerJoin;
                sapi.Event.PlayerNowPlaying -= OnPlayerNowPlaying;
            }
            ArcanumServices.Unregister<PlayerTransferModSystem>(ArcanumServiceScope.Server);
            if (sapi != null) PlayerDataTransfer.Clear();
            sapi = null;
        }

        /// <summary>Pending entity-attribute halves (for <c>/arcanum transfer status</c>).</summary>
        public IReadOnlyList<PendingPlayerTransfer> Pending => store?.Data.Pending.ToList() ?? new List<PendingPlayerTransfer>();

        /// <summary>
        /// Moves all progress of <paramref name="fromUid" /> onto <paramref name="toUid" />.
        /// Returns the report; entity attributes may still be pending (see <see cref="Pending" />).
        /// </summary>
        public PlayerTransferContext Execute(string fromUid, string toUid, string fromName, string toName)
        {
            if (sapi == null) throw new InvalidOperationException("PlayerTransferModSystem is not started");
            if (string.IsNullOrWhiteSpace(fromUid) || string.IsNullOrWhiteSpace(toUid))
                throw new ArgumentException("both uids are required");
            if (string.Equals(fromUid, toUid, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("source and target are the same account");

            var data = store!.Data;
            if (store.LoadFailed) throw new InvalidOperationException("The transfer queue could not be read.");
            if (data.Cleanup.ContainsKey(fromUid))
                throw new InvalidOperationException($"Progress already taken from {fromName}. The old account must join before it can transfer again.");
            if (data.Pending.Any(p =>
                Same(p.FromUid, fromUid) || Same(p.ToUid, fromUid) || Same(p.FromUid, toUid)))
                throw new InvalidOperationException("An earlier transfer involves these accounts. Check /arcanum transfer status and let the affected account join first.");

            var ctx = new PlayerTransferContext(sapi, fromUid, toUid, fromName, toName);

            foreach (var participant in PlayerDataTransfer.All)
            {
                try { participant.Transfer(ctx); }
                catch (Exception ex)
                {
                    ctx.Failures.Add(participant.Id);
                    sapi.Logger.Error("[PlayerTransfer] participant '{0}' failed ({1} -> {2}): {3}", participant.Id, fromUid, toUid, ex);
                }
            }

            try { TransferCustomPlayerData(ctx); }
            catch (Exception ex)
            {
                ctx.Failures.Add("customplayerdata");
                sapi.Logger.Error("[PlayerTransfer] CustomPlayerData failed: {0}", ex);
            }

            var pending = new PendingPlayerTransfer
            {
                FromUid = fromUid, ToUid = toUid, FromName = fromName, ToName = toName,
                CreatedMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            };
            store!.Data.Pending.Add(pending);
            store.MarkDirty();

            try { ProcessOnline(pending); }
            catch (Exception ex)
            {
                ctx.Failures.Add("entity");
                sapi.Logger.Error("[PlayerTransfer] character transfer queued for retry: {0}", ex);
            }
            ctx.Note("entity", pending.Extracted
                ? (store.Data.Pending.Contains(pending) ? $"captured from {fromName}, waiting for {toName} to join" : "merged")
                : $"waiting for {fromName} to join");

            store.Save();
            if (store.IsDirty) ctx.Failures.Add("saving transfer queue");
            sapi.Logger.Notification("[PlayerTransfer] {0} ({1}) -> {2} ({3}): {4}", fromName, fromUid, toName, toUid, string.Join("; ", ctx.Report));
            return ctx;
        }

        // ------------------------------------------------------------------ CustomPlayerData

        private void TransferCustomPlayerData(PlayerTransferContext ctx)
        {
            var from = sapi!.PlayerData.GetPlayerDataByUid(ctx.FromUid);
            var to = sapi.PlayerData.GetPlayerDataByUid(ctx.ToUid);
            if (from?.CustomPlayerData == null || to?.CustomPlayerData == null) return;

            int moved = 0;
            foreach (var key in from.CustomPlayerData.Keys.ToList())
            {
                if (!PlayerDataTransfer.IsTransferredCustomDataKey(key)) continue;
                string value = from.CustomPlayerData[key];

                var custom = PlayerDataTransfer.GetCustomDataMerger(key);
                if (custom != null && to.CustomPlayerData.TryGetValue(key, out var existingCustom) && !string.IsNullOrEmpty(existingCustom))
                {
                    to.CustomPlayerData[key] = custom(existingCustom, value);
                }
                else if (to.CustomPlayerData.TryGetValue(key, out var existing) &&
                    double.TryParse(existing, NumberStyles.Float, CultureInfo.InvariantCulture, out double a) &&
                    double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double b))
                {
                    double merged = PlayerDataMerge.Combine(a, b, PlayerDataMerge.Classify(key));
                    bool integral = !existing.Contains('.') && !value.Contains('.');
                    to.CustomPlayerData[key] = integral ? ((long)merged).ToString(CultureInfo.InvariantCulture) : merged.ToString(CultureInfo.InvariantCulture);
                }
                else if (!to.CustomPlayerData.ContainsKey(key) || string.IsNullOrEmpty(to.CustomPlayerData[key]))
                {
                    to.CustomPlayerData[key] = value;
                }
                from.CustomPlayerData.Remove(key);
                moved++;
            }
            if (moved > 0) ctx.Note("customplayerdata", $"{moved} keys");
        }

        // ------------------------------------------------------------------ entity attributes

        private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        // PlayerJoin runs before reward recovery and the normal initial sync of the character.
        private void OnPlayerJoin(IServerPlayer player)
        {
            if (store == null || player?.Entity == null) return;
            if (!store.Data.Cleanup.TryGetValue(player.PlayerUID, out var cleanup)) return;
            RemoveCaptured(player, cleanup);
            store.Data.Cleanup.Remove(player.PlayerUID);
            store.MarkDirty();
            store.Save();
        }

        private void OnPlayerNowPlaying(IServerPlayer player)
        {
            if (store == null || player?.Entity == null) return;
            OnPlayerJoin(player); // also covers servers that had no entity yet at PlayerJoin
            foreach (var p in store.Data.Pending.ToList())
            {
                if (!Same(p.FromUid, player.PlayerUID) && !Same(p.ToUid, player.PlayerUID)) continue;
                try { ProcessOnline(p); }
                catch (Exception ex)
                {
                    sapi!.Logger.Error("[PlayerTransfer] could not apply {0} -> {1}, keeping it queued: {2}", p.FromUid, p.ToUid, ex);
                }
            }
            if (store.IsDirty) store.Save();
        }

        private void ProcessOnline(PendingPlayerTransfer p)
        {
            if (!p.Extracted)
            {
                // A pre-update pending transfer can also be completed when only the target returns.
                if (store!.Data.Cleanup.ContainsKey(p.FromUid)) return;
                var src = Online(p.FromUid);
                if (src?.Entity != null)
                {
                    Capture(p, src.Entity.WatchedAttributes, src.Entity.Attributes, src.WorldData.GetModdata, src);
                }
                else
                {
                    var saved = OfflinePlayerReader.Read(sapi!, p.FromUid, out var error);
                    if (saved == null)
                    {
                        if (error != null) sapi!.Logger.Warning("[PlayerTransfer] cannot read {0}, waiting for login: {1}", p.FromUid, error);
                        return;
                    }
                    Capture(p, saved.WatchedAttributes, saved.Attributes, key => saved.Moddata.GetValueOrDefault(key), null);
                }
            }

            if (Online(p.ToUid) is not { Entity: not null } dst) return;
            var snapshot = Decode(p.Snapshot);
            var privateData = Decode(p.PrivateSnapshot);
            foreach (var kv in p.Moddata ?? new Dictionary<string, string>())
                if (dst.WorldData.GetModdata(kv.Key) == null)
                    dst.WorldData.SetModdata(kv.Key, Convert.FromBase64String(kv.Value));
            PlayerDataMerge.MergeTree(dst.Entity.Attributes, privateData);
            if (p.ClaimLimitsOnly)
            {
                ApplyLimits(dst, snapshot);
                foreach (var kv in snapshot)
                    if (kv.Value is BoolAttribute flag && flag.value)
                    {
                        dst.Entity.WatchedAttributes.SetBool(kv.Key, true);
                        dst.Entity.WatchedAttributes.MarkPathDirty(kv.Key);
                    }
            }
            else MergeAttributes(dst, snapshot);
            store!.Data.Pending.Remove(p);
            store.MarkDirty();
            sapi!.Logger.Notification("[PlayerTransfer] entity progress of {0} merged into {1}", p.FromName, p.ToName);
        }

        private static TreeAttribute Decode(string? snapshot)
            => string.IsNullOrEmpty(snapshot) ? new TreeAttribute() : TreeAttribute.CreateFromBytes(Convert.FromBase64String(snapshot));

        private void Capture(PendingPlayerTransfer p, ITreeAttribute watched, ITreeAttribute attributes,
            System.Func<string, byte[]?> readModdata, IServerPlayer? live)
        {
            var selected = SelectAttributes(watched);
            var privateData = new TreeAttribute();
            foreach (string key in PlayerDataTransfer.PrivateAttributeKeys)
                if (attributes[key] is { } value) privateData[key] = value.Clone();
            foreach (string key in PlayerDataTransfer.WorldModdata)
                if (readModdata(key) is { } blob) p.Moddata[key] = Convert.ToBase64String(blob);

            var serverData = live?.ServerData ?? sapi!.PlayerData.GetPlayerDataByUid(p.FromUid);
            CaptureLimits(serverData, watched, selected);
            ParkSnapshot(p, selected, privateData, live, serverData);
        }

        private void ParkSnapshot(PendingPlayerTransfer p, TreeAttribute selected, TreeAttribute privateData,
            IServerPlayer? live, IServerPlayerData? serverData)
        {
            // Build both snapshots before removing anything from the source.
            p.Snapshot = Convert.ToBase64String(selected.ToBytes());
            p.PrivateSnapshot = Convert.ToBase64String(privateData.ToBytes());
            var cleanup = new TransferCleanup
            {
                ClaimLimitsOnly = p.ClaimLimitsOnly,
                Watched = selected.Select(kv => kv.Key).ToArray(),
                Private = privateData.Select(kv => kv.Key).ToArray(),
                Moddata = p.Moddata.Keys.ToArray()
            };
            if (serverData != null)
            {
                if (selected.HasAttribute(Areas)) serverData.ExtraLandClaimAreas = 0;
                if (selected.HasAttribute(Volume)) serverData.ExtraLandClaimAllowance = 0;
            }
            if (live != null) RemoveCaptured(live, cleanup);
            else if (store!.Data.Cleanup.TryGetValue(p.FromUid, out var prior))
                prior.Watched = prior.Watched.Union(cleanup.Watched).ToArray();
            else store.Data.Cleanup[p.FromUid] = cleanup;
            p.Extracted = true;
            store!.MarkDirty();
        }

        private static void RemoveCaptured(IServerPlayer player, TransferCleanup cleanup)
        {
            foreach (var key in cleanup.Watched) player.Entity.WatchedAttributes.RemoveAttribute(key);
            foreach (var key in cleanup.Private) player.Entity.Attributes.RemoveAttribute(key);
            foreach (var key in cleanup.Moddata) player.WorldData.RemoveModdata(key);
            player.Entity.WatchedAttributes.MarkAllDirty();
            if (cleanup.ClaimLimitsOnly) return;
            foreach (var hook in PlayerDataTransfer.AfterEntityLiftHooks)
            {
                try { hook(player); }
                catch (Exception ex) { player.Entity.Api.Logger.Error("[PlayerTransfer] after-lift hook failed: {0}", ex); }
            }
        }

        private IServerPlayer? Online(string uid)
            => sapi!.World.AllOnlinePlayers.FirstOrDefault(pl => Same(pl.PlayerUID, uid)) as IServerPlayer;

        private static TreeAttribute SelectAttributes(ITreeAttribute wa)
        {
            var snapshot = new TreeAttribute();
            var selected = new HashSet<string>(StringComparer.Ordinal);
            foreach (var selector in PlayerDataTransfer.Selectors)
                foreach (var k in selector(wa) ?? Enumerable.Empty<string>())
                    if (!string.IsNullOrEmpty(k)) selected.Add(k);
            foreach (var kv in wa.ToList())
                if (PlayerDataTransfer.IsTransferredKey(kv.Key) || selected.Contains(kv.Key))
                    snapshot[kv.Key] = kv.Value.Clone();
            return snapshot;
        }

        /// <summary>Copies the progress attributes into a snapshot and removes them from the entity.</summary>
        public static TreeAttribute LiftAttributes(IServerPlayer player)
        {
            var snapshot = SelectAttributes(player.Entity.WatchedAttributes);
            RemoveCaptured(player, new TransferCleanup { Watched = snapshot.Select(kv => kv.Key).ToArray() });
            return snapshot;
        }

        /// <summary>Merges a snapshot into the player's attributes and runs the after-merge hooks.</summary>
        public static void MergeAttributes(IServerPlayer player, ITreeAttribute snapshot)
        {
            var wa = player.Entity.WatchedAttributes;
            var prepared = new HashSet<string>(StringComparer.Ordinal);
            foreach (var hook in PlayerDataTransfer.BeforeEntityMergeHooks) hook(player, snapshot, prepared);
            ApplyLimits(player, snapshot);
            foreach (var kv in snapshot.ToList())
            {
                if (kv.Key == Areas || kv.Key == Volume) continue;
                if (prepared.Contains(kv.Key))
                {
                    wa[kv.Key] = kv.Value.Clone();
                    continue;
                }
                if (PlayerDataTransfer.IsFillOnlyKey(kv.Key))
                {
                    if (!wa.HasAttribute(kv.Key)) wa[kv.Key] = kv.Value.Clone();
                    continue;
                }
                var existing = wa[kv.Key];
                var merged = PlayerDataMerge.MergeAttribute(kv.Key, existing, kv.Value);
                if (merged != null && !ReferenceEquals(merged, existing)) wa[kv.Key] = merged;
            }
            wa.MarkAllDirty();
            foreach (var hook in PlayerDataTransfer.AfterAccountMergeHooks)
            {
                try { hook(player, snapshot); }
                catch (Exception ex) { player.Entity.Api.Logger.Error("[PlayerTransfer] account refresh failed: {0}", ex); }
            }
            foreach (var hook in PlayerDataTransfer.AfterMergeHooks)
            {
                try { hook(player); }
                catch (Exception ex) { player.Entity.Api.Logger.Error("[PlayerTransfer] after-merge hook failed: {0}", ex); }
            }
        }
    }
}
