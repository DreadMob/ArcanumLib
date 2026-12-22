using ArcanumLib.Events;
using Vintagestory.API.Datastructures;

namespace ArcanumLib.Schematics;

public enum SchematicStatus
{
    Invalid, Ready, Complete, OutOfBounds, Unloaded, Denied, Unsupported, Occupied, MissingMaterial, PlacementFailed
}

public readonly record struct CellRead(SchematicStatus Status, string? Code = null);
public readonly record struct MaterialCost(string Code, int Quantity = 1);
public readonly record struct BlockRule(MaterialCost Cost, int Phase = 0);
public readonly record struct Placement(SitePosition Position, string Code, MaterialCost Cost);
public readonly record struct JobStep(SchematicStatus Status, int Advanced, int Placed = 0);

/// <summary>Implement on the server. Ready + null means air. Do not treat unloaded cells as air.</summary>
public interface ISchematicSite
{
    CellRead Read(SitePosition position);

    /// <summary>Recheck access and vacancy. Return Ready only after charging and placing exactly once.
    /// Any other status leaves the operation pending, without consuming materials.</summary>
    SchematicStatus TryPlace(Placement placement);
}

public sealed record ScanCompleted(SitePosition Origin, Schematic Schematic) : IEvent;
public sealed record SchematicBlockPlaced(SitePosition Origin, Placement Placement, int Cursor) : IEvent;
public sealed record ConstructionCompleted(SitePosition Origin, Schematic Schematic) : IEvent;

/// <summary>Call Step on the main thread. Budget counts inspected cells, including air.</summary>
public sealed class SchematicScan
{
    private readonly List<SchematicCell> _cells = [];
    private readonly HashSet<string> _codes = new(StringComparer.Ordinal);
    private readonly IEventBusService? _events;
    private bool _running;
    public SitePosition Origin { get; }
    public SchematicSize Size { get; }
    public int Cursor { get; private set; }
    public Schematic? Result { get; private set; }

    public SchematicScan(SitePosition origin, SchematicSize size, IEventBusService? events = null)
    {
        _ = size.Volume;
        _ = origin.At(size.Width - 1, size.Height - 1, size.Depth - 1);
        Origin = origin;
        Size = size;
        _events = events;
    }

    public JobStep Step(ISchematicSite site, int budget)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(budget);
        if (_running) throw new InvalidOperationException("Reentrant scan.");
        if (Result != null) return new(SchematicStatus.Complete, 0);
        _running = true;
        try
        {
            int start = Cursor, total = Size.Volume;
            while (Cursor < total && Cursor - start < budget)
            {
                var cell = Size.Cell(Cursor, "");
                var read = site.Read(cell.At(Origin));
                if (read.Status != SchematicStatus.Ready) return new(read.Status, Cursor - start);
                if (read.Code != null)
                {
                    Schematic.CheckCode(read.Code);
                    if (_codes.Count >= Schematic.MaxVariants && !_codes.Contains(read.Code))
                        return new(SchematicStatus.Unsupported, Cursor - start);
                    _codes.Add(read.Code);
                    _cells.Add(cell with { Code = read.Code });
                }
                Cursor++;
            }
            if (Cursor < total) return new(SchematicStatus.Ready, Cursor - start);
            Result = new Schematic(Size, _cells);
            _events?.Publish(new ScanCompleted(Origin, Result));
            return new(SchematicStatus.Complete, Cursor - start);
        }
        finally { _running = false; }
    }

    /// <summary>Save at unload or explicit checkpoints, not every tick.</summary>
    public void Save(ITreeAttribute tree, string key)
    {
        var state = Checkpoint.Create(Origin, Cursor);
        SchematicCodec.Save(state, "cells", Result ?? new Schematic(Size, _cells));
        tree[key] = state;
    }

    public static SchematicScan Load(ITreeAttribute tree, string key, IEventBusService? events = null)
    {
        var state = Checkpoint.Read(tree, key, out var origin, out int cursor);
        var partial = SchematicCodec.Load(state, "cells") ?? throw new InvalidDataException("Missing scan.");
        if (cursor > partial.Size.Volume || partial.Cells.Any(c => partial.Size.Index(c) >= cursor))
            throw new InvalidDataException("Invalid scan cursor.");
        var scan = new SchematicScan(origin, partial.Size, events) { Cursor = cursor };
        scan._cells.AddRange(partial.Cells);
        scan._codes.UnionWith(partial.Cells.Select(c => c.Code));
        if (cursor == partial.Size.Volume) scan.Result = partial;
        return scan;
    }
}

internal static class Checkpoint
{
    internal static TreeAttribute Create(SitePosition origin, int cursor)
    {
        var state = new TreeAttribute();
        state.SetInt("version", 1);
        state.SetInt("x", origin.X);
        state.SetInt("y", origin.Y);
        state.SetInt("z", origin.Z);
        state.SetInt("dimension", origin.Dimension);
        state.SetInt("cursor", cursor);
        return state;
    }

    internal static ITreeAttribute Read(ITreeAttribute tree, string key, out SitePosition origin, out int cursor)
    {
        var state = tree.GetTreeAttribute(key) ?? throw new InvalidDataException("Missing job.");
        int Field(string name) => state[name] is IntAttribute n ? n.value : throw new InvalidDataException(name);
        origin = new(Field("x"), Field("y"), Field("z"), Field("dimension"));
        cursor = Field("cursor");
        if (Field("version") != 1 || cursor < 0) throw new InvalidDataException("Invalid job.");
        return state;
    }
}
