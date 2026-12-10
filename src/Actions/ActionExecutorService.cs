using System;
using System.Collections.Generic;
using ArcanumLib.Core;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace ArcanumLib.Actions;

/// <summary>
/// Interface for an action executor that tracks cooldowns and executes descriptors.
/// </summary>
public interface IActionExecutorService
{
    /// <summary>
    /// Executes an <see cref="ActionDescriptor" /> with cooldown and permission checks.
    /// </summary>
    /// <param name="descriptor">The descriptor value.</param>
    /// <param name="context">The operation context.</param>
    /// <returns>The execute result.</returns>
    ActionResult Execute(ActionDescriptor descriptor, ActionContext context);

    /// <summary>
    /// Returns the remaining cooldown in milliseconds for the given player and action.
    /// </summary>
    /// <param name="playerEntityId">The player entity id value.</param>
    /// <param name="actionId">The action id value.</param>
    /// <param name="sapi">The server API instance.</param>
    /// <returns>The remaining cooldown.</returns>
    long GetRemainingCooldown(long playerEntityId, string actionId, ICoreServerAPI sapi);

    /// <summary>
    /// Returns the remaining cooldown in milliseconds for the given player and action.
    /// </summary>
    /// <param name="playerEntityId">The player entity id value.</param>
    /// <param name="actionId">The action id value.</param>
    /// <returns>The remaining cooldown.</returns>
    long GetRemainingCooldown(long playerEntityId, string actionId);

    /// <summary>
    /// Clears all cooldowns for the player whose entity has <paramref name="playerEntityId" />.
    /// </summary>
    /// <param name="playerEntityId">The player entity id value.</param>
    void ClearCooldowns(long playerEntityId);

    /// <summary>
    /// Clears all cooldown state. Intended for world unload / test teardown.
    /// </summary>
    void ClearAllCooldowns();
}

/// <summary>
/// Instance-based executor for <see cref="ActionDescriptor" /> instances.
/// Tracks per-player, per-action cooldowns and delegates execution to
/// <see cref="IActionRegistryService" />.
/// </summary>
/// <remarks>
/// Cooldowns belong to the player (keyed by <see cref="IPlayer.PlayerUID" />), so they survive a reconnect and a new
/// player entity. Methods that take an entity id resolve it to the player that last acted with that entity.
/// </remarks>
public sealed class ActionExecutorService : IActionExecutorService
{
    private readonly ICoreServerAPI? _sapi;
    private readonly IActionRegistryService _registry;
    private readonly Dictionary<string, Dictionary<string, long>> _cooldowns = new(StringComparer.Ordinal);
    private readonly Dictionary<long, string> _uidByEntityId = new();
    private readonly object _syncLock = new();

    /// <summary>
    /// Creates an executor with an optional server API used for cooldown timing.
    /// If no API is supplied, the service will resolve one from <see cref="ArcanumServices" />.
    /// </summary>
    /// <param name="sapi">The server API instance.</param>
    /// <param name="registry">The action registry used to execute actions. If null, resolves from <see cref="ArcanumServices" />.</param>
    public ActionExecutorService(ICoreServerAPI? sapi = null, IActionRegistryService? registry = null)
    {
        _sapi = sapi;
        _registry = registry ?? ArcanumServices.Get<IActionRegistryService>()
            ?? throw new InvalidOperationException(
                "IActionRegistryService is not registered. Ensure ActionRegistryModSystem has started.");
    }

    /// <summary>
    /// Executes an <see cref="ActionDescriptor" /> with cooldown and permission checks.
    /// </summary>
    /// <param name="descriptor">The descriptor value.</param>
    /// <param name="context">The operation context.</param>
    /// <returns>The execute.</returns>
    public ActionResult Execute(ActionDescriptor descriptor, ActionContext context)
    {
        if (descriptor == null) return ActionResult.Invalid("Action descriptor is null.");

        // Permission check.
        if (!string.IsNullOrWhiteSpace(descriptor.RequiredPermission) && context.Player != null)
        {
            if (!context.Player.HasPrivilege(descriptor.RequiredPermission))
            {
                return ActionResult.NotAvailable(
                    $"Player lacks permission '{descriptor.RequiredPermission}' for action '{descriptor.Id}'.");
            }
        }

        // Declarative condition check.
        if (descriptor.Condition != null && !descriptor.Condition.Evaluate(context))
        {
            return ActionResult.NotAvailable(
                $"Condition for action '{descriptor.Id}' was not satisfied.");
        }

        // Cooldown check.
        if (descriptor.CooldownMs > 0 && context.PlayerEntity != null)
        {
            long now = context.Sapi.World.ElapsedMilliseconds;

            lock (_syncLock)
            {
                if (_cooldowns.TryGetValue(ActorKeyLocked(context), out var byAction)
                    && byAction.TryGetValue(descriptor.Id, out var until)
                    && now < until)
                {
                    long remaining = until - now;
                    return ActionResult.NotAvailable(
                        $"Action '{descriptor.Id}' is on cooldown ({remaining}ms remaining).");
                }
            }
        }

        // Build a context with the descriptor's args.
        var effectiveContext = new ActionContext(
            context.Sapi,
            context.Player,
            context.ItemSlot,
            context.TargetPos,
            descriptor.Args);

        var result = _registry.Execute(descriptor, effectiveContext);

        // Record cooldown on success.
        if (result.IsSuccess && descriptor.CooldownMs > 0 && context.PlayerEntity != null)
        {
            long now = context.Sapi.World.ElapsedMilliseconds;
            long until = now + descriptor.CooldownMs;

            lock (_syncLock)
            {
                string key = ActorKeyLocked(context);
                if (!_cooldowns.TryGetValue(key, out var byAction))
                {
                    byAction = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
                    _cooldowns[key] = byAction;
                }
                byAction[descriptor.Id] = until;
            }
        }

        return result;
    }

    /// <summary>
    /// Returns the remaining cooldown in milliseconds for the given player and action,
    /// using the provided server API's world time.
    /// </summary>
    /// <param name="playerEntityId">The player entity id value.</param>
    /// <param name="actionId">The action id value.</param>
    /// <param name="sapi">The server API instance.</param>
    /// <returns>The remaining cooldown.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="sapi" /> is <see langword="null" />.</exception>
    public long GetRemainingCooldown(long playerEntityId, string actionId, ICoreServerAPI sapi)
    {
        if (sapi == null) throw new ArgumentNullException(nameof(sapi));
        if (string.IsNullOrWhiteSpace(actionId)) return 0;

        long now = sapi.World.ElapsedMilliseconds;
        lock (_syncLock)
        {
            return RemainingLocked(EntityKeyLocked(playerEntityId), actionId, now);
        }
    }

    /// <summary>
    /// Returns the remaining cooldown in milliseconds for the player with <paramref name="playerUid" /> and the action,
    /// using the provided server API's world time.
    /// </summary>
    /// <param name="playerUid">The player's UID.</param>
    /// <param name="actionId">The action id value.</param>
    /// <param name="sapi">The server API instance.</param>
    /// <returns>The remaining cooldown, or 0 when the action is not on cooldown.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="sapi" /> is <see langword="null" />.</exception>
    public long GetRemainingCooldown(string playerUid, string actionId, ICoreServerAPI sapi)
    {
        if (sapi == null) throw new ArgumentNullException(nameof(sapi));
        if (string.IsNullOrEmpty(playerUid) || string.IsNullOrWhiteSpace(actionId)) return 0;

        long now = sapi.World.ElapsedMilliseconds;
        lock (_syncLock)
        {
            return RemainingLocked(UidKey(playerUid), actionId, now);
        }
    }

    /// <summary>
    /// Returns the remaining cooldown in milliseconds for the given player and action,
    /// or 0 if not on cooldown. Uses the currently registered server API time.
    /// </summary>
    /// <param name="playerEntityId">The player entity id value.</param>
    /// <param name="actionId">The action id value.</param>
    /// <returns>The remaining cooldown.</returns>
    public long GetRemainingCooldown(long playerEntityId, string actionId)
    {
        var sapi = _sapi ?? ArcanumServices.Get<ICoreServerAPI>(ArcanumServiceScope.Server);
        if (sapi == null)
        {
            // Without a server API we cannot compute a reliable remaining time.
            return 0;
        }
        return GetRemainingCooldown(playerEntityId, actionId, sapi);
    }

    /// <summary>
    /// Clears all cooldowns for the player whose entity has <paramref name="playerEntityId" />.
    /// </summary>
    /// <param name="playerEntityId">The player entity id value.</param>
    public void ClearCooldowns(long playerEntityId)
    {
        lock (_syncLock)
        {
            _cooldowns.Remove(EntityKeyLocked(playerEntityId));
            _cooldowns.Remove(EntityIdKey(playerEntityId));
            _uidByEntityId.Remove(playerEntityId);
        }
    }

    /// <summary>
    /// Clears all cooldowns for the player with <paramref name="playerUid" />.
    /// </summary>
    /// <param name="playerUid">The player's UID.</param>
    public void ClearCooldowns(string playerUid)
    {
        if (string.IsNullOrEmpty(playerUid)) return;
        lock (_syncLock)
        {
            _cooldowns.Remove(UidKey(playerUid));
        }
    }

    /// <summary>
    /// Drops the entity-to-player mapping of a disconnecting player and the player's expired cooldowns.
    /// Active cooldowns stay, so reconnecting does not reset them.
    /// </summary>
    internal void ForgetEntity(long playerEntityId, long now)
    {
        lock (_syncLock)
        {
            string key = EntityKeyLocked(playerEntityId);
            _uidByEntityId.Remove(playerEntityId);
            if (!_cooldowns.TryGetValue(key, out var byAction)) return;

            List<string>? expired = null;
            foreach (var kvp in byAction)
            {
                if (kvp.Value <= now) (expired ??= new List<string>()).Add(kvp.Key);
            }
            if (expired != null)
            {
                foreach (var actionId in expired) byAction.Remove(actionId);
            }
            if (byAction.Count == 0) _cooldowns.Remove(key);
        }
    }

    private string ActorKeyLocked(ActionContext context)
    {
        long entityId = context.PlayerEntity!.EntityId;
        string? uid = context.Player?.PlayerUID;
        if (string.IsNullOrEmpty(uid)) return EntityIdKey(entityId);

        _uidByEntityId[entityId] = uid;
        return UidKey(uid);
    }

    private string EntityKeyLocked(long entityId)
        => _uidByEntityId.TryGetValue(entityId, out var uid) ? UidKey(uid) : EntityIdKey(entityId);

    private long RemainingLocked(string key, string actionId, long now)
    {
        if (!_cooldowns.TryGetValue(key, out var byAction)) return 0;
        if (!byAction.TryGetValue(actionId, out var until)) return 0;
        return Math.Max(0, until - now);
    }

    private static string UidKey(string uid) => "uid:" + uid;

    private static string EntityIdKey(long entityId) => "eid:" + entityId;

    /// <summary>
    /// Clears all cooldown state. Intended for world unload / test teardown.
    /// </summary>
    public void ClearAllCooldowns()
    {
        lock (_syncLock)
        {
            _cooldowns.Clear();
            _uidByEntityId.Clear();
        }
    }
}
