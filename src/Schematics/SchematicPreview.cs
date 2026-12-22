using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace ArcanumLib.Schematics;

/// <summary>Local translucent cell highlights. Caller owns a unique highlight slot and disposes on deselect.</summary>
public sealed class SchematicPreview(ICoreClientAPI api, int slotId) : IDisposable
{
    public const int MaxCells = 4096;

    /// <summary>Show a layer or a small whole plan. Omit already matching cells, mark conflicts in red.</summary>
    public int Show(Schematic schematic, SitePosition origin, int? layer = null)
    {
        var world = api.World;
        if (world.Player.Entity.Pos.Dimension != origin.Dimension) { Clear(); return 0; }
        if (layer is < 0 || layer >= schematic.Size.Height) throw new ArgumentOutOfRangeException(nameof(layer));
        var positions = new List<BlockPos>();
        var colors = new List<int>();
        foreach (var cell in schematic.Cells)
        {
            if (layer.HasValue && cell.Y != layer) continue;
            var pos = cell.At(origin).ToBlockPos();
            var accessor = world.BlockAccessor;
            if (!accessor.IsValidPos(pos) || accessor.GetChunkAtBlockPos(pos) == null) continue;
            var block = accessor.GetBlock(pos, BlockLayersAccess.Solid);
            bool fluid = accessor.GetBlock(pos, BlockLayersAccess.Fluid).Id != 0;
            if (!fluid && block.Code?.ToString() == cell.Code) continue;
            if (positions.Count == MaxCells)
            {
                Clear();
                throw new InvalidOperationException("Too many highlights. Select a smaller layer or region.");
            }
            positions.Add(pos);
            colors.Add(block.Id == 0 && !fluid
                ? ColorUtil.ColorFromRgba(82, 210, 246, 85) : ColorUtil.ColorFromRgba(242, 91, 55, 125));
        }
        world.HighlightBlocks(world.Player, slotId, positions, colors, EnumHighlightBlocksMode.Absolute, EnumHighlightShape.Arbitrary);
        return positions.Count;
    }

    public void Clear()
    {
        if (api.World?.Player is { } player)
            api.World.HighlightBlocks(player, slotId, [], [], EnumHighlightBlocksMode.Absolute, EnumHighlightShape.Arbitrary);
    }

    public void Dispose() => Clear();
}
