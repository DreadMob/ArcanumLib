---
layout: default
title: Schematics
nav_order: 23
---

# Schematics

`ArcanumLib.Schematics` scans a region incrementally, stores a portable solid layer, and replays it on the server. A consuming mod owns the bounds, user interaction, animation, work rate, inventory and permission to start the job. The library registers no new items or commands.

## Server integration

Create the site on the server thread. Use a positive allowlist of simple, self-contained blocks. Never derive costs or permission from an item attribute sent by the client. The example uses a single dedicated slot.

```csharp
using ArcanumLib.Core;
using ArcanumLib.Events;
using ArcanumLib.Schematics;
using Vintagestory.API.Common;

static BlockRule? Rule(string code) => code switch
{
    "game:rock-granite" => new BlockRule(new MaterialCost(code)),
    _ => null
};

// machine is an initialized server BlockEntity. ownerUid is the trusted machine owner.
// supply is an ItemSlot in the machine inventory. source and destination are BlockPos values.
var site = new MachineSchematicSite(machine, ownerUid, Rule, cost => supply);
var events = ArcanumServices.GetForSide<IEventBusService>(EnumAppSide.Server);
var scan = new SchematicScan(new SitePosition(source), new SchematicSize(7, 4, 4), events);
```

Keep the jobs between ticks. Call `scan.Step(site, 32)` once per work interval. The budget includes air. The scan reads live cells over time, so it is not an atomic world snapshot. Only use `scan.Result` after completion.

```csharp
var plan = scan.Result!;
SchematicCodec.Save(sheet.Attributes, "example:plan", plan); // sheet is a server-owned ItemStack
var rotated = plan.Transform(new SchematicTransform(1, MirrorX: true),
    (code, t) => t.ResolveVariant(machine.Api.World, code));
var build = new ConstructionJob(new SitePosition(destination), rotated, Rule, events);
var bill = build.Materials();             // all outstanding operations
var needed = build.Materials(site);       // reads the destination, excludes matching cells
```

Use `build.Next` for animation. On a work tick call `var result = build.Step(site, 2);`. The budget limits targets, including matching blocks. The job can commit the first target and pause at the second. `Advanced` counts both matching and newly placed blocks, while `Placed` counts new blocks only. Smaller phase numbers run first. Each phase runs in ascending Y, Z, X order.

| Status | Action |
| --- | --- |
| Ready | Advance again on a later tick. |
| Complete | Retire the job. Repeated calls do nothing. |
| MissingMaterial | Restock the required slot and retry. |
| Unloaded, Denied | Pause or cancel. Never treat these cells as air. |
| Occupied | Clear the obstruction manually or cancel. The builder does not overwrite. |
| Unsupported, OutOfBounds, PlacementFailed, Invalid | Report the problem and stop. |

Both jobs support `Save(tree, key)` and static `Load` methods. Save the machine inventory and job together in server-owned state. Store a job checkpoint only when needed. Loading a build resolves costs again and rejects a changed placement order. The format embeds the plan and cursor, including the dimension. Checkpoints are trusted server data. For example:

```csharp
scan.Save(tree, "example:scan");
build.Save(tree, "example:build");
scan = SchematicScan.Load(tree, "example:scan", events);
build = ConstructionJob.Load(tree, "example:build", Rule, events);
```

The optional bus publishes `ScanCompleted`, `SchematicBlockPlaced` and `ConstructionCompleted` synchronously. Do not call Step recursively from a handler. Matching cells never emit a placement event. A completed checkpoint does not replay its completion event.

## Boundaries and extensions

- The machine adapter checks the dimension, loaded chunk and `MachineClaims.MayWork` for each cell. It accepts only allowed stateless solids. Air leaves gaps untouched. Fluids, block entities, missing blocks and multiblock fillers stop the operation. A resolution rule is a grant to place that specific code with direct SetBlock, so exclude support-dependent, gravity, multiblock, stateful and otherwise special blocks. Validate the permitted build volume and protect players and equipment in the host mod.
- Supply a dedicated, non-reentrant slot with the entire required quantity. The adapter matches the qualified material code, reserves the cost, verifies the resulting block and restores the slot on a rejected write. For other inventory rules, custom placement semantics or modded blocks, implement `ISchematicSite`. Its TryPlace must enforce permissions, costs and vacancy at commit time. A failed attempt must be retryable.
- `SchematicCodec.Encode/Decode` uses a versioned palette of qualified codes. Maximum side 256, volume 262144, variants 4096, 192 ASCII characters per code. The API bounds decoding but does not authorize untrusted plans. For large plans store the bytes server-side and put a reference on the item. Avoid sending whole plans on tick updates.
- `VintageSchematic.Import(packed, world)` and `VintageSchematic.Export(plan, world)` exchange the packed solid layer with the native BlockSchematic format. Import accepts current block codes only. Resolve legacy remaps before import. Entity payloads, decoration and overlapping layers are rejected. Use the construction job to enforce costs and claims even for imported plans.
- Positive quarter turns move east to south. Mirror X applies before rotation. For directional blocks use ResolveVariant as above or supply your own mapping. Omitting the mapping changes coordinates only.

## Client preview

Create `new SchematicPreview(capi, uniqueHighlightSlot)` once per preview. Call `Show(plan, origin, layer: 0)` when the plan, placement or visible layer changes. A missing cell is translucent blue, an occupied one red. Matches are hidden. The overlay uses the native highlight API with up to 4096 visible cells per call. It is a placement aid, not an access check. Call `Clear()` on deselection and `Dispose()` on teardown. Never run world updates on the client.
