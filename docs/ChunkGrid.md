---
layout: default
title: Chunk grid map
parent: "Arcanum GUI Toolkit"
nav_order: 20
---

# Chunk grid map

`ArcanumLib.Gui.Map` — a top-down chunk map for dialogs (land claims, zones, region pickers).

- **`ChunkTerrainSource`** (client): 32×32 terrain thumbnails per chunk column in the vanilla world-map style. Reads the client's world-map cache (`Maps/<save>.db`, read-only connection) so explored-but-unloaded land shows, and renders loaded chunks live. Main thread only; keep one per session.
- **`GuiElementChunkGrid`**: LMB click/drag selects chunks (drag starting on a selected chunk deselects), RMB/MMB drag pans, wheel zooms. Base layer baked into one texture; only re-baked on change.

```csharp
var terrain = new ChunkTerrainSource(capi);   // once per session, Dispose on shutdown

composer.AddChunkGrid(ElementBounds.Fixed(0, 30, 600, 560), g =>
{
    g.Terrain = terrain;
    g.MaxTerrainLookupsPerFrame = 32;
    g.MaxTerrainRendersPerFrame = 4;
    g.CenterOn(playerChunkX, playerChunkZ);
    g.IsSelectable = (cx, cz) => !IsForeign(cx, cz);
    g.PaintOverlay = (ctx, geo) => GuiElementChunkGrid.PaintCells(ctx, geo, myChunks, fill, edge, GuiElement.scaled(2));
    g.MarkerPos = () => capi.World.Player.Entity.Pos.XYZ;
    g.SelectionChanged += () => Use(g.Selection);   // keys: ChunkTerrainSource.Key(cx, cz)
    g.ViewChanged += RequestDataForNewView;
}, "map");
```

`ChunkGridGeometry` (passed to painters) maps chunk → element pixels (`X(cx)`, `Y(cz)`, `Cell`) and world blocks → pixels (`WorldX`, `WorldZ`). `PaintCells` fills a chunk set and strokes only its outer border.

## Budgeting terrain work

The existing `new ChunkTerrainSource(capi)` keeps up to 6,000 thumbnails and retries missing tiles after 4,000 ms. The thumbnail edge of 32 pixels follows the game chunk format. For a small custom map use `new ChunkTerrainSource(capi, maxCached: 512, retryMissingMs: 2000)`. Capacity must be positive. A zero retry delay disables negative caching. Remembered misses have their own bound equal to the thumbnail capacity.

The grid requests visible tiles and processes the queue once per frame. Configure the grid in the setup callback. Values must be positive. These limits apply to one grid, so include all active views when tuning a shared source.

| Grid property | Default | Effect |
|---|---|---|
| `MaxTerrainLookupsPerFrame` | `int.MaxValue` | Drain queued map database reads. Set a smaller number if panning causes stalls. |
| `MaxTerrainRendersPerFrame` | 8 | Limit live tile generation. |
| `TerrainRequestIntervalMs` | 500 | Delay between requests while the view stays unchanged. |
| `TerrainRebakeMs` | 1000 | Delay between terrain-driven repaints. User interaction can repaint sooner. |

In a custom view without a grid, call `Request(cx, cz)` for visible tiles and `Process(maxRenders: 4, maxLookups: 32)` once per tick. This caps database lookups separately from live renders. Remaining work stays queued. The one-argument overload still drains all queued lookups. Use `Invalidate(cx, cz)` after a known change and dispose the source when the client world closes.
