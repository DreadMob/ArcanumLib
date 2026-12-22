using Vintagestory.API.Common;

namespace ArcanumLib.Schematics;

/// <summary>Exchange the solid layer with Vintage Story's packed BlockSchematic format.</summary>
public static class VintageSchematic
{
    public static Schematic Import(BlockSchematic source, IWorldAccessor world)
    {
        var size = new SchematicSize(source.SizeX, source.SizeY, source.SizeZ);
        int volume = size.Volume;
        if (source.Indices == null || source.BlockIds == null || source.BlockCodes == null
            || source.Indices.Count > volume || source.Indices.Count != source.BlockIds.Count)
            throw new InvalidDataException("Invalid packed schematic.");
        if (source.Entities?.Count > 0 || source.BlockEntities?.Count > 0 || source.DecorIndices?.Count > 0
            || source.DecorIds?.Count > 0 || source.EntitiesUnpacked?.Count > 0 || source.BlockEntitiesUnpacked?.Count > 0
            || source.FluidsLayerUnpacked?.Count > 0 || source.DecorsUnpacked?.Count > 0)
            throw new NotSupportedException("Only packed, stateless solid blocks are supported.");
        if (source.BlocksUnpacked?.Count > 0 && source.Indices.Count == 0)
            throw new InvalidDataException("Call Pack before importing.");
        var codes = new Dictionary<int, string>();
        var cells = new List<SchematicCell>();
        for (int i = 0; i < source.Indices.Count; i++)
        {
            int id = source.BlockIds[i];
            uint index = source.Indices[i];
            if (index >> 30 != 0) throw new InvalidDataException("Invalid packed position.");
            if (!codes.TryGetValue(id, out string? code))
            {
                if (codes.Count >= Schematic.MaxVariants || !source.BlockCodes.TryGetValue(id, out var loc) || loc == null)
                    throw new InvalidDataException("Invalid block palette.");
                code = loc.ToString();
                Schematic.CheckCode(code);
                if (!MachineSchematicSite.Supported(world.GetBlock(loc))) throw new NotSupportedException(code);
                codes.Add(id, code);
            }
            cells.Add(new((int)(index & 1023), (int)(index >> 20), (int)(index >> 10 & 1023), code));
        }
        return new Schematic(size, cells);
    }

    public static BlockSchematic Export(Schematic schematic, IWorldAccessor world)
    {
        var size = schematic.Size;
        var packed = new BlockSchematic
        {
            SizeX = size.Width, SizeY = size.Height, SizeZ = size.Depth, ReplaceMode = EnumReplaceMode.ReplaceOnlyAir
        };
        var ids = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var cell in schematic.Cells)
        {
            if (!ids.TryGetValue(cell.Code, out int id))
            {
                var block = world.GetBlock(new AssetLocation(cell.Code));
                if (block == null || !MachineSchematicSite.Supported(block) || block.Code.ToString() != cell.Code)
                    throw new NotSupportedException(cell.Code);
                ids.Add(cell.Code, id = block.Id);
                packed.BlockCodes[id] = block.Code.Clone();
            }
            packed.Indices.Add((uint)((cell.Y << 20) | (cell.Z << 10) | cell.X));
            packed.BlockIds.Add(id);
        }
        return packed;
    }
}
