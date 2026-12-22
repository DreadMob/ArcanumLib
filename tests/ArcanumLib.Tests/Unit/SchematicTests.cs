using ArcanumLib.Events;
using ArcanumLib.Schematics;
using Vintagestory.API.Datastructures;

namespace ArcanumLib.Tests.Unit;

public class SchematicTests
{
    private const string Rock = "game:rock-granite", Lamp = "example:lamp-west";
    private static readonly SitePosition Origin = new(-11, 4, 17, 3);
    private static readonly Schematic Plan = new(new(3, 2, 2),
        [new(0, 0, 1, Lamp), new(2, 1, 1, Rock), new(1, 0, 0, Rock)]);
    private static BlockRule? Resolve(string code) => code switch
    {
        Rock => new BlockRule(new("example:stone", 2)),
        Lamp => new BlockRule(new("example:lamp"), 1),
        _ => null
    };

    private sealed class Site : ISchematicSite
    {
        public readonly Dictionary<SitePosition, string> World = [];
        public readonly Dictionary<SitePosition, SchematicStatus> Restrictions = [];
        public int Stock;
        public int Reads;
        public CellRead Read(SitePosition pos)
        {
            Reads++;
            return new(Restrictions.GetValueOrDefault(pos, SchematicStatus.Ready), World.GetValueOrDefault(pos));
        }
        public SchematicStatus TryPlace(Placement p)
        {
            if (Stock < p.Cost.Quantity) return SchematicStatus.MissingMaterial;
            World.Add(p.Position, p.Code);
            Stock -= p.Cost.Quantity;
            return SchematicStatus.Ready;
        }
    }

    [Fact]
    public void TreeRoundTripIsCanonicalAndPreservesSparseMargins()
    {
        var tree = new TreeAttribute();
        Assert.Null(SchematicCodec.Load(tree, "s"));
        SchematicCodec.Save(tree, "s", Plan);
        var restored = SchematicCodec.Load(TreeAttribute.CreateFromBytes(tree.ToBytes()), "s")!;
        Assert.Equal(Plan.Size, restored.Size);
        Assert.Equal(Plan.Cells.ToArray(), restored.Cells.ToArray());
        Assert.Equal(SchematicCodec.Encode(Plan), SchematicCodec.Encode(new(Plan.Size, Plan.Cells.Reverse())));
        var empty = new Schematic(new(4, 2, 3), []);
        Assert.Empty(SchematicCodec.Decode(SchematicCodec.Encode(empty)).Cells);
    }

    [Fact]
    public void RejectsPartialUnknownDuplicateAndOversizeData()
    {
        var bytes = SchematicCodec.Encode(Plan);
        for (int i = 0; i < bytes.Length; i++)
            Assert.Throws<InvalidDataException>(() => SchematicCodec.Decode(bytes[..i]));
        Assert.Throws<InvalidDataException>(() => SchematicCodec.Decode([..bytes, 0]));
        void Tamper(int offset, byte b)
        {
            var changed = bytes.ToArray();
            changed[offset] = b;
            Assert.Throws<InvalidDataException>(() => SchematicCodec.Decode(changed));
        }
        Tamper(3, 12);
        Tamper(7, 127);
        Tamper(16, 255);
        Tamper(bytes.Length - 1, 255);
        Tamper(bytes.Length - 6, bytes[^12]);
        Assert.Throws<ArgumentException>(() => new Schematic(Plan.Size, [Plan.Cells[0], Plan.Cells[0]]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Schematic(new(256, 256, 256), []));
        Assert.Throws<ArgumentException>(() => new Schematic(new(1, 1, 1), [new(1, 0, 0, Rock)]));
        Assert.Throws<OverflowException>(() => new SchematicScan(Origin with { X = int.MaxValue }, Plan.Size));
    }

    [Theory]
    [InlineData("game:air")]
    [InlineData("bad path")]
    [InlineData("a:../b")]
    [InlineData("mod:")]
    [InlineData("mod:a:b")]
    public void RejectsInvalidCodes(string code)
        => Assert.Throws<ArgumentException>(() => new Schematic(new(1, 1, 1), [new(0, 0, 0, code)]));

    [Fact]
    public void TransformMirrorsBeforeRotationAndResolvesOncePerVariant()
    {
        int calls = 0;
        var result = Plan.Transform(new(1, true), (code, t) =>
        {
            calls++;
            Assert.Equal(1, t.Turns);
            return code == Lamp ? "example:lamp-south" : code;
        });
        Assert.Equal(2, calls);
        Assert.Equal(new SchematicSize(2, 2, 3), result.Size);
        Assert.Contains(new SchematicCell(0, 0, 2, "example:lamp-south"), result.Cells);
        Assert.Contains(new SchematicCell(0, 1, 0, Rock), result.Cells);
        Assert.Equal(Plan.Cells.ToArray(), Plan.Transform(new(1)).Transform(new(-1)).Cells.ToArray());
        Assert.Equal(Plan.Cells.ToArray(), Plan.Transform(new(0, true)).Transform(new(0, true)).Cells.ToArray());
    }

    [Theory]
    [InlineData(SchematicStatus.Unloaded)]
    [InlineData(SchematicStatus.Denied)]
    [InlineData(SchematicStatus.Unsupported)]
    public void ScanChecksAirAndResumesExactlyOnce(SchematicStatus reason)
    {
        using var bus = new EventBusService();
        int completed = 0;
        using var sub = bus.Subscribe<ScanCompleted>(_ => completed++);
        var site = new Site();
        foreach (var cell in Plan.Cells) site.World.Add(cell.At(Origin), cell.Code);
        var scan = new SchematicScan(Origin, Plan.Size, bus);
        site.Restrictions[Origin.At(2, 0, 0)] = reason;
        Assert.Equal(new JobStep(reason, 2), scan.Step(site, 12));
        Assert.Null(scan.Result);
        var tree = new TreeAttribute();
        scan.Save(tree, "scan");
        scan = SchematicScan.Load(TreeAttribute.CreateFromBytes(tree.ToBytes()), "scan", bus);
        site.Restrictions.Clear();
        Assert.Equal(new JobStep(SchematicStatus.Ready, 2), scan.Step(site, 2));
        Assert.Equal(new JobStep(SchematicStatus.Complete, 8), scan.Step(site, 20));
        Assert.Equal(Plan.Cells.ToArray(), scan.Result!.Cells.ToArray());
        scan.Save(tree, "scan");
        SchematicScan.Load(tree, "scan", bus).Step(site, 1);
        Assert.Equal(1, completed);
        Assert.Equal(13, site.Reads);
    }

    [Fact]
    public void CostsUseTrustedRulesAndResumeWithoutChargingMatchingBlocks()
    {
        var job = new ConstructionJob(Origin, Plan, Resolve);
        var site = new Site();
        Assert.Equal(4, job.Materials()["example:stone"]);
        Assert.Equal(Lamp, job.Steps.Last().Code);
        site.World.Add(job.Next!.Value.Position, Rock);
        Assert.Equal(2, job.Materials(site)["example:stone"]);
        Assert.Equal(new JobStep(SchematicStatus.MissingMaterial, 1), job.Step(site, 2));
        var tree = new TreeAttribute();
        job.Save(tree, "build");
        job = ConstructionJob.Load(TreeAttribute.CreateFromBytes(tree.ToBytes()), "build", Resolve);
        Assert.Equal(Origin, job.Origin);
        site.Stock = 3;
        Assert.Equal(new JobStep(SchematicStatus.Complete, 2, 2), job.Step(site, 2));
        Assert.Equal(0, site.Stock);
        Assert.Empty(job.Materials());
        Assert.Equal(3, site.World.Count);
        Assert.Throws<InvalidDataException>(() => ConstructionJob.Load(tree, "build", c => new BlockRule(new(c))));
        tree.GetTreeAttribute("build").SetInt("cursor", -1);
        Assert.Throws<InvalidDataException>(() => ConstructionJob.Load(tree, "build", Resolve));
    }

    [Fact]
    public void OccupiedAndDeniedTargetsDoNotSpendOrAdvance()
    {
        var job = new ConstructionJob(Origin, Plan, Resolve);
        var site = new Site { Stock = 5 };
        var at = job.Next!.Value.Position;
        site.Restrictions[at] = SchematicStatus.Denied;
        Assert.Equal(new JobStep(SchematicStatus.Denied, 0), job.Step(site, 2));
        site.Restrictions.Clear();
        site.World[at] = Lamp;
        Assert.Equal(new JobStep(SchematicStatus.Occupied, 0), job.Step(site, 2));
        Assert.Equal(5, site.Stock);
        Assert.Equal(Lamp, site.World[at]);
        Assert.Equal(0, job.Cursor);
        Assert.Throws<NotSupportedException>(() => new ConstructionJob(Origin, Plan, _ => null));
        Assert.Throws<ArgumentOutOfRangeException>(() => job.Step(site, 0));
    }

    [Fact]
    public void PairBudgetAndEventsSurviveReloadWithoutDuplicates()
    {
        using var bus = new EventBusService();
        var job = new ConstructionJob(Origin, Plan, Resolve, bus);
        var site = new Site { Stock = 5 };
        var log = new List<int>();
        using var placed = bus.Subscribe<SchematicBlockPlaced>(e => log.Add(e.Cursor));
        using var done = bus.Subscribe<ConstructionCompleted>(_ => log.Add(-1));
        Assert.Equal(new JobStep(SchematicStatus.Ready, 2, 2), job.Step(site, 2));
        Assert.Equal(new JobStep(SchematicStatus.Complete, 1, 1), job.Step(site, 2));
        var tree = new TreeAttribute();
        job.Save(tree, "build");
        job = ConstructionJob.Load(tree, "build", Resolve, bus);
        Assert.Equal(new JobStep(SchematicStatus.Complete, 0), job.Step(site, 2));
        Assert.Equal(new[] { 1, 2, 3, -1 }, log);
    }
}
