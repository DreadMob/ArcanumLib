using ArcanumLib.Core;
using ArcanumLib.Events;
using ArcanumLib.Schematics;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.Server;
using Vintagestory.API.MathTools;

namespace ArcanumLib.AtlasTests;

[AtlasWorld(SaveFile = "fixtures/world.vcdbs")]
public class SchematicAtlasTests : AtlasScenarioBase
{
    private sealed class TestMachine : BlockEntity { }
    private const string Granite = "game:rock-granite";
    private static BlockRule? Resolve(string code) => code == Granite ? new BlockRule(new MaterialCost(code)) : null;

    [AtlasScenario]
    public async Task ScanRotateBuildAndResumeOnServer()
    {
        var sapi = (ICoreServerAPI)World.Api;
        var origin = new SitePosition(World.Spawn.UpCopy(8));
        var dest = origin.At(4, 0, 0);
        var machine = new TestMachine { Api = sapi, Pos = origin.At(-1, 0, 0).ToBlockPos() };
        var rock = sapi.World.GetBlock(new AssetLocation(Granite))!;
        var slot = new DummySlot(new ItemStack(rock, 2));
        var site = new MachineSchematicSite(machine, "", Resolve, _ => slot);
        var bus = ArcanumServices.GetForSide<IEventBusService>(EnumAppSide.Server)!;
        int placed = 0;
        using var token = bus.Subscribe<SchematicBlockPlaced>(_ => placed++);
        for (int x = 0; x < 2; x++)
        {
            World.SetBlock(Granite, origin.At(x, 0, 0).ToBlockPos());
            sapi.World.BlockAccessor.SetBlock(0, dest.At(0, 0, x).ToBlockPos());
        }
        World.SetBlock("game:chest-east", origin.At(2, 0, 0).ToBlockPos());
        await World.Ticks(4);
        Assert.Equal(SchematicStatus.Unsupported, site.Read(origin.At(2, 0, 0)).Status);
        Assert.Equal(SchematicStatus.OutOfBounds, site.Read(origin with { Dimension = 7 }).Status);
        var scan = new SchematicScan(origin, new(2, 1, 1), bus);
        Assert.Equal(SchematicStatus.Complete, scan.Step(site, 2).Status);
        var plan = scan.Result!.Transform(new(1), (code, t) => t.ResolveVariant(sapi.World, code));
        var packed = VintageSchematic.Export(plan, sapi.World);
        Assert.Equal(new uint[] { 0, 1024 }, packed.Indices);
        var copy = VintageSchematic.Import(packed, sapi.World);
        Assert.Equal(plan.Cells.ToArray(), copy.Cells.ToArray());
        packed.BlockEntities.Add(0, "state");
        Assert.Throws<NotSupportedException>(() => VintageSchematic.Import(packed, sapi.World));
        var job = new ConstructionJob(dest, copy, Resolve, bus);
        Assert.Equal(2L, job.Materials(site)[Granite]);
        Assert.Equal(new JobStep(SchematicStatus.Ready, 1, 1), job.Step(site, 1));
        Assert.Equal(1, slot.StackSize);
        var state = new TreeAttribute();
        job.Save(state, "build");
        job = ConstructionJob.Load(TreeAttribute.CreateFromBytes(state.ToBytes()), "build", Resolve, bus);
        Assert.Equal(new JobStep(SchematicStatus.Complete, 1, 1), job.Step(site, 2));
        Assert.Equal(2, placed);
        Assert.True(slot.Empty);
        await World.Ticks(2);
        Assert.Equal(Granite, World.BlockAt(dest.ToBlockPos()).Code.ToString());
        Assert.Equal(Granite, World.BlockAt(dest.At(0, 0, 1).ToBlockPos()).Code.ToString());
        Assert.Equal(0, new ConstructionJob(dest, plan, Resolve).Step(site, 2).Placed);
    }

    [AtlasScenario]
    public async Task ForeignClaimWaterAndMissingSupplyStopBeforeCharging()
    {
        var sapi = (ICoreServerAPI)World.Api;
        var origin = new SitePosition(World.Spawn.UpCopy(12));
        var pos = origin.ToBlockPos();
        var machine = new TestMachine { Api = sapi, Pos = pos.AddCopy(-3, 0, 0) };
        var slot = new DummySlot();
        var site = new MachineSchematicSite(machine, "offline-owner", Resolve, _ => slot);
        var job = new ConstructionJob(origin, new Schematic(new(1, 1, 1), [new(0, 0, 0, Granite)]), Resolve);
        sapi.World.BlockAccessor.SetBlock(0, pos);
        Assert.Equal(SchematicStatus.MissingMaterial, job.Step(site, 1).Status);
        slot.Itemstack = new ItemStack(sapi.World.GetBlock(new AssetLocation(Granite))!, 2);
        var claim = new LandClaim { OwnedByPlayerUid = "other", LastKnownOwnerName = "other", Description = "test" };
        claim.Areas.Add(new Cuboidi(pos.X - 1, pos.Y - 1, pos.Z - 1, pos.X + 1, pos.Y + 1, pos.Z + 1));
        sapi.World.Claims.Add(claim);
        try
        {
            await World.Ticks(2);
            Assert.Equal(SchematicStatus.Denied, job.Step(site, 1).Status);
            Assert.Equal(SchematicStatus.Denied, new SchematicScan(origin, new(1, 1, 1)).Step(site, 1).Status);
        }
        finally { sapi.World.Claims.Remove(claim); }
        var ba = sapi.World.BlockAccessor;
        int water = sapi.World.GetBlock(new AssetLocation("game:water-still-7"))!.Id;
        ba.SetBlock(water, pos, BlockLayersAccess.Fluid);
        Assert.Equal(SchematicStatus.Unsupported, job.Step(site, 1).Status);
        Assert.Equal(2, slot.StackSize);
        Assert.Equal(0, job.Cursor);
        ba.SetBlock(0, pos, BlockLayersAccess.Fluid);
        Assert.Equal(new JobStep(SchematicStatus.Complete, 1, 1), job.Step(site, 1));
        Assert.Equal(1, slot.StackSize);
    }
}
