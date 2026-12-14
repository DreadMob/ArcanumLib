using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using ArcanumLib.PlayerTransfer;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.Server;

namespace ArcanumLib.Common;

/// <summary>Outcome of <see cref="PlayerPrivacy.SetHidden"/>.</summary>
public enum PlayerPrivacyResult
{
    /// <summary>The setting now has the requested value.</summary>
    Changed,
    /// <summary>It already had the requested value.</summary>
    Unchanged,
    /// <summary>Staff may not hide themselves: players must be able to tell who the moderators are.</summary>
    RefusedStaff
}

/// <summary>
/// "Nobody mode" (режим никого): a per-player switch after which other players see this player as an ordinary
/// nobody — no role, prefix, title or seal, an empty profile, «Неизвестный» on leaderboards, no server-wide
/// announcements. The player still sees themselves as usual and staff always see everyone as they are.
/// Quest Framework, AlegacyServerMods and alegacy_patches all ask this one class.
/// </summary>
/// <remarks>
/// <para>
/// Stored in the server's player data (<see cref="IServerPlayerData.CustomPlayerData"/>, key <see cref="DataKey"/>):
/// readable while the player is offline (someone opens their profile) and kept across world changes. The value is
/// mirrored to the player entity's watched attribute <see cref="EntityAttr"/> so the owner's client can show the
/// switch and other clients can leave the title off the name tag. Known limitation: watched attributes (equipped
/// title, achievements) are synced to nearby clients, so a modified client can still read them.
/// </para>
/// <para>
/// Staff (see <see cref="IsStaff(IPlayer)"/>) = a player with the <c>kick</c> or <c>controlserver</c> privilege:
/// <c>kick</c> gates the moderators' in-game tools (mute, warn, karma), <c>controlserver</c> the administrators'.
/// Staff cannot turn the mode on, and a player who becomes staff is no longer hidden.
/// </para>
/// </remarks>
public static class PlayerPrivacy
{
    /// <summary>ServerData.CustomPlayerData key; "1" = on.</summary>
    public const string DataKey = "arcanumlib:privacy:nobody";

    /// <summary>Watched attribute (bool) on the player entity mirroring the setting.</summary>
    public const string EntityAttr = "arcanumlib:nobody";

    /// <summary>Lang key of the name shown instead of a hidden player's name («Неизвестный»).</summary>
    public const string UnknownNameKey = "arcanumlib:privacy-unknown";

    /// <summary>Privileges that make a player staff.</summary>
    public static readonly IReadOnlyList<string> StaffPrivileges = new[] { Privilege.kick, Privilege.controlserver };

    /// <summary>Raised on the server after a player's setting changed: (api, player, hidden).</summary>
    public static event Action<ICoreServerAPI, IServerPlayer, bool>? HiddenChanged;

    /// <summary>Test seam: uid -> switch on (null = unknown/off). Null reads the server's player data.</summary>
    public static System.Func<string, bool?>? HiddenLookup;

    /// <summary>Test seam: uid -> is staff (null = ask the server). Used for offline players and bots.</summary>
    public static System.Func<string, bool?>? StaffLookup;

    // Last known value per uid. Every write goes through SetHidden, so a cached value stays true; it also lets
    // leaderboards built off the main thread avoid reading the (non-concurrent) player data dictionary.
    private static readonly ConcurrentDictionary<string, bool> Known = new(StringComparer.OrdinalIgnoreCase);

    // ---------------------------------------------------------------- pure rules

    /// <summary>Whether a viewer sees the target as they are.</summary>
    public static bool Reveals(bool targetHidden, bool viewerIsTarget, bool viewerIsStaff)
        => !targetHidden || viewerIsTarget || viewerIsStaff;

    /// <summary>The target's name as the viewer sees it: the real one, or <paramref name="unknownName"/>.</summary>
    public static string NameFor(string? realName, bool reveal, string unknownName)
        => reveal ? realName ?? "" : unknownName;

    /// <summary>Whether a set of privileges makes its holder staff.</summary>
    public static bool IsStaffPrivileges(IEnumerable<string>? privileges)
        => privileges != null && privileges.Any(p => StaffPrivileges.Contains(p, StringComparer.OrdinalIgnoreCase));

    // ---------------------------------------------------------------- staff

    /// <summary>Staff: the <c>kick</c> or <c>controlserver</c> privilege (works on the client for the own player too).</summary>
    public static bool IsStaff(IPlayer? player)
    {
        if (player == null) return false;
        if (StaffLookup?.Invoke(player.PlayerUID) is bool known) return known;
        try
        {
            if (player is IServerPlayer sp) return StaffPrivileges.Any(sp.HasPrivilege);
            return IsStaffPrivileges(player.Privileges);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Staff by uid; an offline player is judged by their role and personal privileges.</summary>
    public static bool IsStaff(ICoreServerAPI? sapi, string? uid)
    {
        if (string.IsNullOrEmpty(uid)) return false;
        if (StaffLookup?.Invoke(uid) is bool known) return known;
        if (sapi == null) return false;
        IServerPlayer? online = null;
        try { online = sapi.World.PlayerByUid(uid) as IServerPlayer; }
        catch { /* not known in this world */ }
        if (online != null && online.ConnectionState != EnumClientState.Offline) return IsStaff(online);
        try
        {
            var data = sapi.PlayerData.GetPlayerDataByUid(uid);
            if (data == null) return false;
            var role = sapi.Server.Config.Roles?.FirstOrDefault(r => string.Equals(r.Code, data.RoleCode, StringComparison.OrdinalIgnoreCase));
            var privileges = new HashSet<string>(role?.Privileges ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            if (data.PermaPrivileges != null) privileges.UnionWith(data.PermaPrivileges);
            if (data.DeniedPrivileges != null) privileges.ExceptWith(data.DeniedPrivileges);
            return IsStaffPrivileges(privileges);
        }
        catch
        {
            return false;
        }
    }

    // ---------------------------------------------------------------- reading

    /// <summary>Whether the player with this uid chose nobody mode (and is not staff).</summary>
    public static bool IsHidden(ICoreServerAPI? sapi, string? uid)
    {
        if (string.IsNullOrEmpty(uid)) return false;
        if (!HasSwitchOn(sapi, uid)) return false;
        return !IsStaff(sapi, uid);
    }

    /// <summary>Whether this player chose nobody mode (and is not staff).</summary>
    public static bool IsHidden(IServerPlayer? player)
    {
        if (player == null || !HasSwitchOn(player)) return false;
        return !IsStaff(player);
    }

    /// <summary>The raw switch, ignoring the staff rule.</summary>
    public static bool HasSwitchOn(ICoreServerAPI? sapi, string uid)
    {
        if (HiddenLookup != null) return HiddenLookup(uid) == true;
        if (Known.TryGetValue(uid, out bool cached)) return cached;
        if (sapi == null) return false;
        try
        {
            var data = sapi.PlayerData.GetPlayerDataByUid(uid);
            if (data == null) return false;
            bool on = Read(data);
            Known[uid] = on;
            return on;
        }
        catch
        {
            return false;
        }
    }

    private static bool HasSwitchOn(IServerPlayer player)
    {
        if (HiddenLookup != null) return HiddenLookup(player.PlayerUID) == true;
        if (Known.TryGetValue(player.PlayerUID, out bool cached)) return cached;
        var data = player.ServerData;
        if (data == null) return false;
        bool on = Read(data);
        Known[player.PlayerUID] = on;
        return on;
    }

    private static bool Read(IServerPlayerData data)
        => data.CustomPlayerData != null && data.CustomPlayerData.TryGetValue(DataKey, out var v) && v == "1";

    /// <summary>Client or server: the mirrored switch on a player entity.</summary>
    public static bool IsHiddenEntity(Entity? entity)
        => entity?.WatchedAttributes?.GetBool(EntityAttr, false) ?? false;

    /// <summary>Whether <paramref name="viewer"/> (null = the public: Discord, holograms) sees the target as they are.</summary>
    public static bool CanSee(ICoreServerAPI? sapi, IPlayer? viewer, string? targetUid)
    {
        if (string.IsNullOrEmpty(targetUid)) return true;
        bool hidden = IsHidden(sapi, targetUid);
        if (!hidden) return true;
        bool self = viewer != null && string.Equals(viewer.PlayerUID, targetUid, StringComparison.OrdinalIgnoreCase);
        return Reveals(true, self, IsStaff(viewer));
    }

    /// <summary>The name shown to <paramref name="viewer"/> (null = the public) for a player: real or «Неизвестный».</summary>
    public static string PublicName(ICoreServerAPI? sapi, string? uid, string? name, IPlayer? viewer = null, string? langCode = null)
        => NameFor(name, CanSee(sapi, viewer, uid), UnknownName(langCode ?? (viewer as IServerPlayer)?.LanguageCode));

    /// <summary>«Неизвестный» in the given language (null = server language).</summary>
    public static string UnknownName(string? langCode = null)
    {
        string text;
        try { text = string.IsNullOrEmpty(langCode) ? Lang.Get(UnknownNameKey) : Lang.GetL(langCode, UnknownNameKey); }
        catch { text = ""; }
        return string.IsNullOrEmpty(text) || text == UnknownNameKey ? "???" : text;
    }

    // ---------------------------------------------------------------- writing

    /// <summary>Turns nobody mode on or off for a player; staff are refused turning it on.</summary>
    public static PlayerPrivacyResult SetHidden(ICoreServerAPI sapi, IServerPlayer player, bool on)
    {
        if (player == null) throw new ArgumentNullException(nameof(player));
        if (on && IsStaff(player)) return PlayerPrivacyResult.RefusedStaff;

        var data = player.ServerData;
        bool was = data != null ? Read(data) : Known.TryGetValue(player.PlayerUID, out bool k) && k;
        if (data?.CustomPlayerData != null)
        {
            if (on) data.CustomPlayerData[DataKey] = "1";
            else data.CustomPlayerData.Remove(DataKey);
        }
        Known[player.PlayerUID] = on;
        SyncEntity(player);
        if (was == on) return PlayerPrivacyResult.Unchanged;

        foreach (Action<ICoreServerAPI, IServerPlayer, bool> handler in HiddenChanged?.GetInvocationList() ?? Array.Empty<Delegate>())
        {
            try { handler(sapi, player, on); }
            catch (Exception ex) { sapi.Logger.Error("[PlayerPrivacy] change handler failed: {0}", ex); }
        }
        return PlayerPrivacyResult.Changed;
    }

    /// <summary>Copies the effective setting onto the player's entity (on join and after a change).</summary>
    public static void SyncEntity(IServerPlayer player)
    {
        var attrs = player?.Entity?.WatchedAttributes;
        if (attrs == null) return;
        bool hidden = IsHidden(player);
        if (attrs.GetBool(EntityAttr, false) == hidden && attrs.HasAttribute(EntityAttr)) return;
        attrs.SetBool(EntityAttr, hidden);
        attrs.MarkPathDirty(EntityAttr);
    }

    /// <summary>Re-read this player's setting from the player data next time (after it was changed elsewhere, e.g. an account transfer).</summary>
    public static void Forget(string uid)
    {
        if (!string.IsNullOrEmpty(uid)) Known.TryRemove(uid, out _);
    }

    /// <summary>Test seam: forget the cached values.</summary>
    internal static void ResetCache() => Known.Clear();
}

/// <summary>Server side of <see cref="PlayerPrivacy"/>: mirrors the setting onto the entity when a player joins.</summary>
public class PlayerPrivacySystem : ModSystem
{
    public override bool ShouldLoad(EnumAppSide forSide) => forSide == EnumAppSide.Server;

    public override void StartServerSide(ICoreServerAPI api)
    {
        // Moves with the account like the rest of the player's server data.
        PlayerDataTransfer.RegisterCustomDataPrefix("arcanumlib:privacy:");
        ArcanumLib.PlayerTransfer.Passport.PlayerPassports.SetCategory("arcanumlib:privacy:", ArcanumLib.PlayerTransfer.Passport.PassportCategories.Settings);
        PlayerDataTransfer.OnAfterEntityMerge(Refresh);
        api.Event.PlayerNowPlaying += Refresh;
    }

    private static void Refresh(IServerPlayer player)
    {
        if (player == null) return;
        PlayerPrivacy.Forget(player.PlayerUID);
        PlayerPrivacy.SyncEntity(player);
    }
}
