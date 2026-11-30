#nullable enable
using System;
using System.Collections.Generic;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace ArcanumLib.Rendering;

/// <summary>
/// Implemented by multi-block mining tools to preview the blocks that will break on the next swing.
/// Handled automatically on the client by <see cref="MiningAreaPreviewSystem"/>.
/// </summary>
public interface IMiningAreaPreview
{
    /// <summary>
    /// Populates <paramref name="blocks"/> with the target block first followed by any extra blocks that will break.
    /// Return <c>false</c> to hide the preview (e.g. single-block mode, sneaking, or out of charge).
    /// </summary>
    bool GetMiningPreviewBlocks(
        ICoreClientAPI capi,
        IPlayer player,
        ItemSlot slot,
        BlockSelection blockSel,
        List<BlockPos> blocks,
        out int originColor,
        out int extraColor);
}

/// <summary>
/// Client-side ModSystem that renders block-break area previews for any held <see cref="IMiningAreaPreview"/> tool.
/// </summary>
public sealed class MiningAreaPreviewSystem : ModSystem
{
    public const int HighlightSlotId = 48172;
    public static readonly int DefaultOriginColor = ColorUtil.ColorFromRgba(245, 210, 80, 105);
    public static readonly int DefaultExtraColor = ColorUtil.ColorFromRgba(240, 185, 60, 75);

    private ICoreClientAPI? _capi;
    private long _tickId;
    private bool _active;
    private int _lastItemId = -1;
    private BlockPos? _lastPos;
    private BlockFacing? _lastFace;
    private int _lastStateHash;
    private long _nextRefreshMs;

    private readonly List<BlockPos> _blocks = new(16);
    private readonly List<int> _colors = new(16);

    public override bool ShouldLoad(EnumAppSide forSide) => forSide == EnumAppSide.Client;

    public override void StartClientSide(ICoreClientAPI api)
    {
        _capi = api;
        _tickId = api.Event.RegisterGameTickListener(_ => Tick(), 50);
    }

    public override void Dispose()
    {
        if (_capi != null && _tickId != 0)
        {
            _capi.Event.UnregisterGameTickListener(_tickId);
            _tickId = 0;
        }
        Clear(_capi?.World?.Player);
        _capi = null;
        base.Dispose();
    }

    private void Clear(IPlayer? player)
    {
        if (!_active) return;
        _active = false;
        _lastItemId = -1;
        _lastPos = null;
        _lastFace = null;
        _lastStateHash = 0;
        if (player != null && _capi?.World != null)
        {
            _capi.World.HighlightBlocks(player, HighlightSlotId, new List<BlockPos>(), new List<int>(),
                EnumHighlightBlocksMode.Absolute, EnumHighlightShape.Arbitrary);
        }
    }

    private void Tick()
    {
        var capi = _capi;
        var player = capi?.World?.Player;
        if (capi == null || player?.Entity is not { Alive: true } entity)
        {
            Clear(player);
            return;
        }

        var slot = entity.RightHandItemSlot;
        var stack = slot?.Itemstack;
        if (slot == null || stack?.Collectible is not IMiningAreaPreview preview
            || player.CurrentBlockSelection is not { Position: not null } bsel)
        {
            Clear(player);
            return;
        }

        var origin = bsel.Position;
        var face = bsel.Face ?? BlockFacing.HorizontalFromYaw(entity.Pos.Yaw);
        var hit = bsel.HitPosition ?? new Vec3d(0.5, 0.5, 0.5);
        int feetY = (int)Math.Floor(entity.Pos.Y + 0.01);
        int stateHash = (hit.X >= 0.5 ? 1 : 0)
            | (hit.Z >= 0.5 ? 2 : 0)
            | (origin.Y <= feetY ? 4 : 0)
            | (entity.Controls.Sneak ? 8 : 0)
            | (BlockFacing.HorizontalFromYaw(entity.Pos.Yaw).Index << 4)
            | (stack.Collectible.GetToolMode(slot, player, bsel) << 8);

        long now = entity.World.ElapsedMilliseconds;
        if (_active && now < _nextRefreshMs
            && _lastItemId == stack.Id
            && _lastPos != null && _lastPos.Equals(origin)
            && _lastFace == face
            && _lastStateHash == stateHash)
            return;

        _lastItemId = stack.Id;
        _lastPos = origin.Copy();
        _lastFace = face;
        _lastStateHash = stateHash;
        _nextRefreshMs = now + 150;

        _blocks.Clear();
        _colors.Clear();
        if (!preview.GetMiningPreviewBlocks(capi, player, slot, bsel, _blocks, out int originColor, out int extraColor)
            || _blocks.Count == 0)
        {
            Clear(player);
            return;
        }

        for (int i = 0; i < _blocks.Count; i++)
            _colors.Add(i == 0 ? originColor : extraColor);

        capi.World.HighlightBlocks(player, HighlightSlotId, _blocks, _colors,
            EnumHighlightBlocksMode.Absolute, EnumHighlightShape.Arbitrary);
        _active = true;
    }
}
