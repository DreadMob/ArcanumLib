using System.Collections.ObjectModel;
using ArcanumLib.Events;
using Vintagestory.API.Datastructures;

namespace ArcanumLib.Schematics;

/// <summary>Resolves costs from trusted mod rules. Lower phases run first, bottom up within each phase.</summary>
public sealed class ConstructionJob
{
    private readonly IEventBusService? _events;
    private bool _running;
    public SitePosition Origin { get; }
    public Schematic Schematic { get; }
    public ReadOnlyCollection<Placement> Steps { get; }
    public int Cursor { get; private set; }
    public bool Complete { get; private set; }
    public Placement? Next => Cursor < Steps.Count ? Steps[Cursor] : null;

    public ConstructionJob(SitePosition origin, Schematic schematic, Func<string, BlockRule?> resolve,
        IEventBusService? events = null)
    {
        Origin = origin;
        Schematic = schematic;
        _events = events;
        var rules = new Dictionary<string, BlockRule>(StringComparer.Ordinal);
        foreach (var cell in schematic.Cells)
        {
            if (rules.ContainsKey(cell.Code)) continue;
            var rule = resolve(cell.Code) ?? throw new NotSupportedException(cell.Code);
            Schematic.CheckCode(rule.Cost.Code);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rule.Cost.Quantity);
            rules.Add(cell.Code, rule);
        }
        Steps = Array.AsReadOnly(schematic.Cells.OrderBy(c => rules[c.Code].Phase)
            .Select(c => new Placement(c.At(origin), c.Code, rules[c.Code].Cost)).ToArray());
    }

    /// <summary>Unprocessed bill. Optionally exclude matching blocks in the destination.</summary>
    public IReadOnlyDictionary<string, long> Materials(ISchematicSite? site = null)
    {
        var bill = new Dictionary<string, long>(StringComparer.Ordinal);
        for (int i = Cursor; i < Steps.Count; i++)
        {
            var step = Steps[i];
            if (site != null)
            {
                var current = site.Read(step.Position);
                if (current.Status != SchematicStatus.Ready) throw new InvalidOperationException(current.Status.ToString());
                if (current.Code == step.Code) continue;
            }
            bill[step.Cost.Code] = bill.GetValueOrDefault(step.Cost.Code) + step.Cost.Quantity;
        }
        return bill;
    }

    /// <summary>At most budget targets. A blocked target is retried, while earlier placements stay committed.</summary>
    public JobStep Step(ISchematicSite site, int budget)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(budget);
        if (_running) throw new InvalidOperationException("Reentrant construction.");
        if (Complete) return new(SchematicStatus.Complete, 0);
        _running = true;
        try
        {
            int start = Cursor, placed = 0;
            while (Cursor < Steps.Count && Cursor - start < budget)
            {
                var step = Steps[Cursor];
                var current = site.Read(step.Position);
                if (current.Status != SchematicStatus.Ready) return new(current.Status, Cursor - start, placed);
                if (current.Code == step.Code) { Cursor++; continue; }
                if (current.Code != null) return new(SchematicStatus.Occupied, Cursor - start, placed);
                var status = site.TryPlace(step);
                if (status != SchematicStatus.Ready) return new(status, Cursor - start, placed);
                Cursor++;
                placed++;
                _events?.Publish(new SchematicBlockPlaced(Origin, step, Cursor));
            }
            if (Cursor < Steps.Count) return new(SchematicStatus.Ready, Cursor - start, placed);
            Complete = true;
            _events?.Publish(new ConstructionCompleted(Origin, Schematic));
            return new(SchematicStatus.Complete, Cursor - start, placed);
        }
        finally { _running = false; }
    }

    // Bind the cursor to the ordered operations, even when a mod changes the phase of a variant.
    private byte[] Order()
    {
        var result = new byte[Steps.Count * 4];
        for (int i = 0; i < Steps.Count; i++)
        {
            var p = Steps[i].Position;
            int index = ((p.Y - Origin.Y) * Schematic.Size.Depth + p.Z - Origin.Z) * Schematic.Size.Width + p.X - Origin.X;
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(i * 4), index);
        }
        return result;
    }

    public void Save(ITreeAttribute tree, string key)
    {
        var state = Checkpoint.Create(Origin, Cursor);
        SchematicCodec.Save(state, "plan", Schematic);
        state.SetBytes("order", Order());
        state.SetBool("complete", Complete);
        tree[key] = state;
    }

    public static ConstructionJob Load(ITreeAttribute tree, string key, Func<string, BlockRule?> resolve,
        IEventBusService? events = null)
    {
        var state = Checkpoint.Read(tree, key, out var origin, out int cursor);
        var plan = SchematicCodec.Load(state, "plan") ?? throw new InvalidDataException("Missing plan.");
        var job = new ConstructionJob(origin, plan, resolve, events);
        if (cursor > job.Steps.Count || state.GetBytes("order") is not { } order || !order.AsSpan().SequenceEqual(job.Order()))
            throw new InvalidDataException("Invalid cursor or changed placement order.");
        job.Cursor = cursor;
        job.Complete = state.GetBool("complete");
        if (job.Complete && cursor != job.Steps.Count) throw new InvalidDataException("Early completion.");
        return job;
    }
}
