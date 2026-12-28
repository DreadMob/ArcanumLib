using System;
using System.Linq;
using ArcanumLib.PlayerTransfer.Passport;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.Server;

namespace ArcanumLib.PlayerTransfer
{
    public partial class PlayerTransferModSystem
    {
        // Quests and purchases mirror the vanilla account bonuses on the character.
        // They are two copies of the same credit. Never include the role's base limits.
        private const string Areas = "landclaimmaxareas";
        private const string Volume = "landclaimallowance";

        private static (int areas, int volume) Bonuses(IServerPlayerData? data, ITreeAttribute wa)
        {
            static int Read(int server, int mirror) => server < 0 ? server : Math.Max(server, mirror);
            return (Read(data?.ExtraLandClaimAreas ?? 0, wa.GetInt(Areas)),
                    Read(data?.ExtraLandClaimAllowance ?? 0, wa.GetInt(Volume)));
        }

        private static void CaptureLimits(IServerPlayerData? data, ITreeAttribute wa, TreeAttribute selected)
        {
            var (areas, volume) = Bonuses(data, wa);
            // A pack may also have tracked either key as an ordinary quest attribute.
            selected.RemoveAttribute(Areas);
            selected.RemoveAttribute(Volume);
            if (areas > 0) selected.SetInt(Areas, areas);
            if (volume > 0) selected.SetInt(Volume, volume);
            var prefixes = PlayerDataTransfer.ClaimFlagPrefixes;
            foreach (var pair in wa)
                if (pair.Value is BoolAttribute && prefixes.Any(p => pair.Key.StartsWith(p, StringComparison.Ordinal)))
                    selected[pair.Key] = pair.Value.Clone();
        }

        private static void ApplyLimits(IServerPlayer player, ITreeAttribute incoming)
        {
            int addedAreas = incoming.GetInt(Areas), addedVolume = incoming.GetInt(Volume);
            if (addedAreas <= 0 && addedVolume <= 0) return;
            var wa = player.Entity.WatchedAttributes;
            var data = player.ServerData ?? throw new InvalidOperationException("Missing player data for land limits.");
            var (areas, volume) = Bonuses(data, wa);
            int nextAreas = checked(areas + Math.Max(0, addedAreas));
            int nextVolume = checked(volume + Math.Max(0, addedVolume));
            if (addedAreas > 0)
            {
                data.ExtraLandClaimAreas = nextAreas;
                wa.SetInt(Areas, nextAreas);
                wa.MarkPathDirty(Areas);
            }
            if (addedVolume > 0)
            {
                data.ExtraLandClaimAllowance = nextVolume;
                wa.SetInt(Volume, nextVolume);
                wa.MarkPathDirty(Volume);
            }
        }

        // A completed transfer from an older build can leave both bonuses on the source.
        // Repair only those keys and their one-time flags, without running any participants,
        // reward delivery, custom data, or website steps a second time.
        internal TextCommandResult RepairLimits(string fromUid, string toUid, string fromName, string toName, bool confirm)
        {
            if (store == null || sapi == null || store.LoadFailed)
                return TextCommandResult.Error("Cannot read the transfer queue.");
            if (store.Data.Pending.Any(p => Same(p.FromUid, fromUid) || Same(p.ToUid, fromUid)
                || Same(p.FromUid, toUid) || Same(p.ToUid, toUid)))
                return TextCommandResult.Error("Finish the pending transfer first. Check /arcanum transfer status.");
            // A previous full transfer can still have unrelated offline cleanup to run.
            if (store.Data.Cleanup.TryGetValue(fromUid, out var prior)
                && (prior.Watched.Contains(Areas) || prior.Watched.Contains(Volume)))
                return TextCommandResult.Success("Claim bonuses already transferred. Waiting for the old account to log in.");

            var source = Online(fromUid);
            var data = source?.ServerData ?? sapi.PlayerData.GetPlayerDataByUid(fromUid);
            string? error = null;
            var wa = source?.Entity?.WatchedAttributes ?? OfflinePlayerReader.Read(sapi, fromUid, out error)?.WatchedAttributes;
            if (wa == null)
                return TextCommandResult.Error($"Cannot read the saved character of {fromName}. {error}");
            var selected = new TreeAttribute();
            CaptureLimits(data, wa, selected);
            int areas = selected.GetInt(Areas), volume = selected.GetInt(Volume);
            if (areas == 0 && volume == 0)
                return TextCommandResult.Success($"No extra claim areas or volume left on {fromName}.");

            string summary = $"{fromName} to {toName}: +{areas} claim areas, +{volume} m3.";
            if (!confirm)
                return TextCommandResult.Success($"Preview only. {summary} Existing plots and role limits stay unchanged.\n" +
                    $"Run /arcanum transfer {fromName} {toName} claims confirm");
            var p = new PendingPlayerTransfer
            {
                FromUid = fromUid, ToUid = toUid, FromName = fromName, ToName = toName,
                CreatedMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), ClaimLimitsOnly = true
            };
            store.Data.Pending.Add(p);
            try
            {
                ParkSnapshot(p, selected, new TreeAttribute(), source, data);
                ProcessOnline(p);
            }
            finally
            {
                if (!p.Extracted) store.Data.Pending.Remove(p);
                store.MarkDirty();
                store.Save();
            }
            if (store.IsDirty) return TextCommandResult.Error("Transfer queue save failed. Check the server log.");
            string state = store.Data.Pending.Contains(p) ? $"Waiting for {toName} to log in." : "Applied.";
            sapi.Logger.Notification("[PlayerTransfer] Claim bonuses only ({0} -> {1}) {2} {3}", fromUid, toUid, summary, state);
            return TextCommandResult.Success($"{summary} {state}");
        }
    }
}
