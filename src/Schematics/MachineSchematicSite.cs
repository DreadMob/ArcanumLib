using ArcanumLib.Common;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace ArcanumLib.Schematics;

/// <summary>
/// Server adapter for explicitly allowed, self-contained solid blocks and a machine's dedicated supply slots.
/// Never register blocks requiring attachment, special placement, drops, companion cells or stored state.
/// For those, implement ISchematicSite with the mod's own placement contract.
/// </summary>
public sealed class MachineSchematicSite : ISchematicSite
{
    private readonly BlockEntity _machine;
    private readonly string _ownerUid;
    private readonly System.Func<string, BlockRule?> _resolve;
    private readonly System.Func<MaterialCost, ItemSlot?> _supply;

    public MachineSchematicSite(BlockEntity machine, string ownerUid, System.Func<string, BlockRule?> resolve,
        System.Func<MaterialCost, ItemSlot?> supply)
    {
        if (machine.Api?.Side != EnumAppSide.Server) throw new InvalidOperationException("Server machine required.");
        _machine = machine;
        _ownerUid = ownerUid;
        _resolve = resolve;
        _supply = supply;
    }

    internal static bool Supported(Block? block) => block is { Id: > 0, IsMissing: false, EntityClass: null }
        && !block.IsLiquid() && block.Code != null && block.Code.Path != "multiblock"
        && !block.Code.Path.StartsWith("multiblock-", StringComparison.Ordinal);

    public CellRead Read(SitePosition position)
    {
        var world = _machine.Api.World;
        var blocks = world.BlockAccessor;
        var pos = position.ToBlockPos();
        if (pos.dimension != _machine.Pos.dimension || !blocks.IsValidPos(pos)) return new(SchematicStatus.OutOfBounds);
        if (blocks.GetChunkAtBlockPos(pos) == null) return new(SchematicStatus.Unloaded);
        var player = !string.IsNullOrEmpty(_ownerUid) && world.PlayerByUid(_ownerUid) is IServerPlayer
            { ConnectionState: EnumClientState.Playing } online ? online : null;
        if (!MachineClaims.MayWork(_machine, player, _ownerUid, pos, EnumBlockAccessFlags.BuildOrBreak))
            return new(SchematicStatus.Denied);
        if (blocks.GetBlock(pos, BlockLayersAccess.Fluid)?.Id != 0 || blocks.GetBlockEntity(pos) != null)
            return new(SchematicStatus.Unsupported);
        var block = blocks.GetBlock(pos, BlockLayersAccess.Solid);
        if (block == null) return new(SchematicStatus.Unloaded);
        if (block.Id == 0) return new(SchematicStatus.Ready);
        if (!Supported(block) || _resolve(block.Code.ToString()) == null) return new(SchematicStatus.Unsupported);
        return new(SchematicStatus.Ready, block.Code.ToString());
    }

    public SchematicStatus TryPlace(Placement placement)
    {
        if (placement.Cost.Quantity <= 0 || _resolve(placement.Code)?.Cost != placement.Cost)
            return SchematicStatus.Unsupported;
        var world = _machine.Api.World;
        var block = world.GetBlock(new AssetLocation(placement.Code));
        if (block == null || !Supported(block) || block.Code.ToString() != placement.Code) return SchematicStatus.Unsupported;
        var slot = _supply(placement.Cost);
        var stack = slot?.Itemstack;
        int count = placement.Cost.Quantity;
        if (slot == null || stack == null || stack.StackSize < count || stack.Collectible.Code.ToString() != placement.Cost.Code)
            return SchematicStatus.MissingMaterial;

        var current = Read(placement.Position);
        if (current.Status != SchematicStatus.Ready) return current.Status;
        if (current.Code != null) return SchematicStatus.Occupied;
        var pos = placement.Position.ToBlockPos();
        var blocks = world.BlockAccessor;
        // Reserve before callbacks can observe the world change. The supply is machine-owned for this tick.
        int before = stack.StackSize;
        if (before == count) slot.Itemstack = null;
        else stack.StackSize -= count;
        bool placed = false;
        try
        {
            blocks.SetBlock(block.BlockId, pos, BlockLayersAccess.Solid);
        }
        finally
        {
            placed = blocks.GetBlock(pos, BlockLayersAccess.Solid)?.Id == block.BlockId;
            if (!placed)
            {
                stack.StackSize = before;
                slot.Itemstack = stack;
            }
            slot.MarkDirty();
        }
        return placed ? SchematicStatus.Ready : SchematicStatus.PlacementFailed;
    }
}
