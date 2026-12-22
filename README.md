# Arcanum Lib

**A collection of reusable game mechanics and client/server utilities for Vintage Story mods**

[![License](https://img.shields.io/badge/License-MIT-green.svg)](LICENSE)
[![Game Version](https://img.shields.io/badge/Vintage%20Story-1.22.1+-green.svg)](https://www.vintagestory.at/)
[![Version](https://img.shields.io/badge/Version-1.0.0--rc.17-orange.svg)](resources/modinfo.json)
[![C#](https://img.shields.io/badge/C%23-.NET%2010-purple.svg)]()

---

## About

Arcanum Lib is a shared library mod for [Vintage Story](https://www.vintagestory.at/). It bundles game mechanics and infrastructure that several mods may need: themed GUI, typed asset loading, status effects, action registry, particle builders, persistence, networking, and scheduling. It is not a generic "everything for everyone" toolkit, but rather a set of focused subsystems you can pick from if they fit your mod.

The library is built around a few headline features that have no vanilla equivalent:

- **Status Effects** — timed buffs/debuffs with stacking, refresh, override, and independent modes. No vanilla equivalent.
- **HUDs & Overlays** — generic `HudPanel`, `HudDialog`, and `HudClientSystem`, plus `TransientOverlay` for toasts, `PacketIconHud` for packet-driven icon bars, and `IHudElementRenderer` for reusable panel elements. No vanilla equivalent.
- **Holograms** — floating text labels above blocks with `SingleHologramRenderer` and `AreaHologramRenderer`, versioned texture caching, and 3D projection. No vanilla equivalent.
- **Action Registry** — JSON-declared actions with typed handlers, cooldowns, and permissions. Lets content packs add behaviour without recompiling.
- **EventBusService** — typed publish/subscribe event bus for cross-mod communication. Mods publish events without knowing who subscribes.

- **Particle Effect Builder** — fluent builder with named presets (explosions, auras, impacts, shockwaves, ambient). Replaces 20-field `SimpleParticleProperties` setup with one line.
- **Radial Menu** — Cairo-styled pie menu with pluggable `IRadialMenuStyle` themes. No vanilla equivalent.
- **ModDataStore** — versioned per-savegame persistence with schema migrations. Replaces raw `StoreData` string dictionaries.
- **PityTracker** — per-player pity/guarantee counters for loot systems.
- **Account transfer** — `/arcanum transfer` moves a player's progress to another account through every mod that registered its data, with shared merge rules.
- **[Schematics](docs/Schematics.md)** — incremental scans, palette storage, native schematic exchange, transforms, material planning, client highlights and resumable construction.
- **Shared blocks & vehicles** — face-the-player placement, multiblock forwarding and reach, ground piles, a data-driven clock, a drivable-entity behavior and see-through entity glass, all usable from JSON.

Beyond those, the library ships thinner helpers (color structs, wildcard matching, watched-attributes helpers, damage source factories, etc.) collected under [Misc Helpers](docs/MiscHelpers.md) so they don't dilute the main feature pages.

The subsystems are designed so that several Vintage Story mods can reuse the same implementation instead of duplicating it. Pick what you need; not every mod needs every feature.

## Growing with feedback

Arcanum Lib is actively expanding. If you are interested in using it and have an idea, a missing helper, or a whole subsystem in mind, feel free to suggest it in the [Discord](https://discord.gg/uvybdcAdV8) &mdash; we will implement it.

---

## Quick Start

### Installation

1. Add `ArcanumLib.csproj` as a project reference in your mod project.
2. Set the `VINTAGE_STORY` environment variable to your Vintage Story installation directory.
3. Add `arcanumlib` to the `dependson` list in your `modinfo.json`.

### Example: charge-gated item

```csharp
using ArcanumLib.Items;

float charge = ItemCharge.GetChargeValue(stack);
if (ItemCharge.TryConsumeCharge(stack, 1f))
{
    // consume one use and proceed
}
```

### Example: per-save data

```csharp
using ArcanumLib.Persistence;

var store = ModDataStore.GetOrCreate<MySaveData>(sapi, "mymod", "state", 1);
store.Data.Counter++;
store.MarkDirty();
store.Save(); // no-op if nothing changed
```

See [`docs/GettingStarted.md`](docs/GettingStarted.md) for a hands-on introduction, and the [`docs/`](docs) folder for the full API reference.

---

## Key Features

### GUI & Rendering

| Module | Description |
|--------|-------------|
| **Arcanum GUI Toolkit** | Themed colour palette, `ArcanumGuiTheme`, `ArcanumComposer`, layout helpers, `ArcanumFont`, and controls (`ArcanumCard`, `ArcanumIcon`, `ArcanumButton`, `ArcanumScrollbar`, `ArcanumList<T>`). |
| **Radial Menu** | Generic Cairo-styled radial (pie) menu with pluggable `IRadialMenuStyle` themes and `RadialMenuStyleRegistry`. |
| **ItemListElement** | Scrollable vertical list with icon nodes, status colours, tooltips, and `CustomIconRegistry` support. |
| **CustomTabContent** | Data-driven scrollable tab content with decorative Cairo icons and `CustomTabData` model. |
| **GuiDateTimePicker** | Reusable date/time picker for `GuiComposer` with Now/Clear buttons. |
| **Custom Icons** | `ICustomIconRenderer`, `CustomIconRegistry`, and `CustomTabIconRenderer` for custom Cairo-drawn GUI icons. |
| **HUDs & Overlays** | `HudPanel`/`HudDialog`/`HudClientSystem`, `TransientOverlay` for toasts, `PacketIconHud` for packet-driven icon bars, and `IHudElementRenderer` element registry. |
| **Holograms** | `SingleHologramRenderer` and `AreaHologramRenderer` for floating block labels with `IHologramTextSource`, versioned texture caching, and 3D projection. |
| **ImageIconCache** | Load, cache and draw icon image surfaces with circle, hexagon, and diamond clipping plus optional tinting. |
| **ModeIconBuilder** | Factory for tool-mode icons (in-game icon, letter, or live `ItemStack` rendering). |
| **GUI Controls** | Checkbox, toggle, spinner, slider, dropdown, tab strip, text input/area, progress bar, tooltips, rivet/plaque/dial ornaments, fitted item slots (`GuiItemFit`), `GlyphText`, `PaletteScope`, `ArcanumTexturePool`, the brass dialog skin. |
| **Chunk grid map** | `ChunkTerrainSource` + `GuiElementChunkGrid`: zoomable chunk map with terrain thumbnails, selection and overlays. |
| **Rendering helpers** | `ArcanumGlassShape` entity renderer (real see-through `renderPass 3` panes) and the `ArcanumCullFaces` item behavior. |

### Blocks, Entities & Players

| Module | Description |
|--------|-------------|
| **Blocks** | `arcanumlib.FacePlayer`, `IMultiBlockForwarding` / `IMultiBlockForwardingBoxes`, `MultiblockReach` (fillers 5 sideways, 23 up), `GroundPiles` (`groundPile` item attribute). |
| **Clock** | `BlockClock` / `BlockEntityClock`, configured by `attributes.clock`. |
| **Vehicles & mounts** | `EntityBehaviorDrivable` with `drive` tuning, `RiderPoses.Keep`. |
| **Player animations** | `config/playeranimations/*.json` injected into any player shape, synced to all clients. |
| **Account transfer** | `PlayerDataTransfer` participants, `PlayerDataMerge` rules, `/arcanum transfer`. |
| **Player trackers** | `OnlinePlayerCache`, `PlayerZoneTracker`, `PlayerProximityTracker`, `PlayerInLandTracker`. |

### Items & Equipment

| Module | Description |
|--------|-------------|
| **ItemCharge** | Generic charge, drain, refuel, and stat-gating helpers for any `ItemStack` with charge attributes. |
| **ItemModeManager** | Generic item mode data and F-key tool-mode integration (parsing, switching, effect gating). |
| **Inventory / ItemStack helpers** | Give, count, find, and consume items. |

### Services & Lifecycle

| Module | Description |
|--------|-------------|
| **ArcanumServices** | World-scoped service registry (`Register<T>` / `Get<T>` / `Shutdown`) for cross-mod instances. |
| **ArcanumLibModSystem** | Central `ModSystem` that registers the client/server API and clears caches on unload. |
| **ActionRegistryService / ActionExecutorService** | Typed action registry with JSON-declared actions, cooldowns, and permissions. |
| **CategorizedLogger** | File and console logger with per-category files and throttled debug output. |

### Events

| Module | Description |
|--------|-------------|
| **EventBus** | Typed publish/subscribe event bus for cross-mod communication. Mods publish events without knowing who subscribes. |


### Persistence & Progression

| Module | Description |
|--------|-------------|
| **ModDataStore** | Versioned per-savegame data persistence with dirty tracking and JSON migrations. |
| **PityTracker** | Thread-safe per-player pity counters with tiered guarantee rules, persistence, and legacy migration. |

### Status & Effects

| Module | Description |
|--------|-------------|
| **StatusEffectService** | Apply, tick, and remove timed status effects with refresh, stack, override, and independent modes. |
| **StatModifierEffect** | Reusable effect that adds or removes values from an `EntityStats` category. |

### Assets & Data

| Module | Description |
|--------|-------------|
| **ModAssetLoader** | Loads and merges typed JSON assets from all loaded mods, supporting multi-pack content definitions. |
| **ModAssetRegistry** | Builds validated, keyed, source-tracked registries from `ModAssetLoader` output. |
| **TagMatcher** | Match collectibles and stacks against include/exclude tag sets and code patterns. |
| **ValidationResult** | Immutable result object that accumulates errors and warnings from validation pipelines. |

### Caching & Performance

| Module | Description |
|--------|-------------|
| **TimedCache<TKey, TValue>** | Thread-safe cache with TTL eviction and optional size limit. |
| **DeferredWork** | Game-tick scheduler for one-shot, coalesced and end-of-tick work. |
| **GameTimeScheduler** | Daily/hourly/after-hours scheduling based on `World.Calendar.TotalHours`. |
| **CleanupScope** | Cancels `DeferredWork` keys, tick listeners, and nested disposables in one `Dispose()`. |
| **StatCoalescingEngine** | Batches rapid `EntityStats.Set` calls into a single network sync. |

### Randomization & Geometry

| Module | Description |
|--------|-------------|
| **WeightedRandom / WeightedTable** | Weighted random picks and reusable weighted tables with merge strategies. |
| **LootTable** | JSON-friendly loot tables with tiers, weighted entries, and luck multipliers. |
| **PositionUtils** | Random horizontal offsets and ground-level position finding around entities. |
| **BlockEntitySearchUtils** | Chunk-based block entity counting within a region. |

### Particle Effects

| Module | Description |
|--------|-------------|
| **ParticleEffectBuilder** | Fluent builder with named color presets and ready-to-use effect presets (explosions, auras, impacts, shockwaves, ambient). |

### Networking & Inventory

| Module | Description |
|--------|-------------|
| **TypedNetworkChannel** | Typed network channel wrapper with duplicate message-type protection. |
| **ServerBroadcaster** | Snapshot-based packet broadcast to all or filtered online players. |
| **InventoryChangeTracker** | Fingerprint-based inventory change detection with disconnect cleanup. |
| **ArcanumChannelHub** | One shared `TypedNetworkChannel` per (side, name). |
| **Packet security** | `BlockEntityAccessGate` (range + claim check for block-entity packets), `InventorySlotPacketGuard`. |

### Common & Utility

| Module | Description |
|--------|-------------|
| **ChatFormatUtil** | Colorize chat and HUD text with `<font>` tags; alert-prefixed messages. |
| **DamageHelper** | Factory for `DamageSource` with common field combinations (Entity/Player/Weather/Internal). |
| **EventScope** | Disposable event subscription scope with automatic unsubscription. |
| **PlaytimeTracker** | Per-player online time tracking, login streaks, real-time cooldowns, and combat-state checks. |
| **WatchedAttributesExtensions** | Get-or-create, set-if-missing, and set-and-mark-dirty helpers for `ITreeAttribute`. |
| **CooldownTracker** | Per-entity cooldown state in `WatchedAttributes` with readiness, remaining, and progress checks. |
| **ArcanumHotkeyService** | Named hotkeys with key-combination parsing and real unregistration. |
| **ChatAnnounce** | Server-wide announcements with a pluggable per-player filter. |
| **Misc Helpers** | Thin sugar: `IsClient`/`IsServer`, `RGBA`, `Pretty`, `Wildcard`, `CollectibleNameResolver`, `EntityHealthExtensions`, `PlayerExtensions`, `ShapeCloner`. |

---

## Architecture

```
ArcanumLib/
├── src/
│   ├── Core/                  — ArcanumRuntime, ArcanumServices, the library's ModSystems
│   ├── Gui/                   — theme, composer, controls, layout, icons, radial menu, HUDs, chunk map
│   ├── Hologram/              — floating block text, texture caching, 3D projection
│   ├── Blocks/                — FacePlayer, multiblock forwarding/reach, GroundPiles, Clock
│   ├── Entities/              — EntityBehaviorDrivable, RiderPoses
│   ├── PlayerAnimations/      — PlayerAnimationSystem
│   ├── PlayerTransfer/        — PlayerDataTransfer, PlayerDataMerge, /arcanum transfer
│   ├── Rendering/             — GlassEntityShapeRenderer, cull-face behavior
│   ├── Spatial/               — zone, proximity and land-claim trackers
│   ├── Geometry/              — PositionUtils, BlockEntitySearchUtils, ShapeCloner
│   ├── Caching/               — TimedCache
│   ├── Common/                — scopes, PlaytimeTracker, OnlinePlayerCache, hotkeys, packet guards, helpers
│   ├── Events/                — EventBusService
│   ├── Data/                  — TagMatcher, WatchedAttributes, CooldownTracker
│   ├── Validation/            — ValidationResult
│   ├── Assets/                — ModAssetLoader, ModAssetRegistry
│   ├── Performance/           — DeferredWorkService, GameTimeScheduler, StatCoalescingEngine
│   ├── Random/                — WeightedRandom, WeightedTable, LootTable
│   ├── Text/                  — Pretty, Wildcard, ChatAnnounce
│   ├── Network/               — TypedNetworkChannel, ArcanumChannelHub, ServerBroadcaster
│   ├── Helpers/               — CollectibleNameResolver
│   ├── Persistence/           — ModDataStore, ModConfig
│   ├── Actions/               — ActionRegistryService, ActionExecutorService
│   ├── Effects/               — StatusEffectService, EffectResistanceService
│   ├── Progression/           — PityTracker
│   ├── Inventory/             — InventoryChangeTracker, InventoryFingerprint, InventoryExtensions, ItemStackBuilder
│   ├── Items/                 — ItemCharge, ItemMode, ItemModeManager
│   ├── Particles/             — ParticleEffectBuilder, ParticleUtils
│   ├── Logging/               — CategorizedLogger
│   └── Diagnostics/           — /arcanum diagnose, runtime monitor
├── resources/                 — modinfo.json, lang, player-animation patch
├── tests/                     — unit and Atlas integration tests
├── docs/                      — API documentation
├── LICENSE                    — MIT License
└── README.md                  — this file
```

---

## Service ownership

Most subsystems publish themselves through `ArcanumServices`. The table below shows which `ModSystem` owns each public service and how consumers should resolve it.

| Service | Interface | Owner (`ModSystem`) | How to resolve |
|---------|-----------|---------------------|----------------|
| `ArcanumRuntime` / `ICoreAPI` | `ICoreAPI`, `ICoreServerAPI`, `ICoreClientAPI` | `ArcanumLibModSystem` | `ArcanumServices.Get<ICoreServerAPI>(ArcanumServiceScope.Server)` |
| `ActionRegistry` | `IActionRegistryService` | `ArcanumDataModSystem` | `ArcanumServices.Get<IActionRegistryService>(ArcanumServiceScope.Server)` |
| `ActionExecutor` | `IActionExecutorService` | `ArcanumDataModSystem` | `ArcanumServices.Get<IActionExecutorService>(ArcanumServiceScope.Server)` |
| `PlaytimeTracker` | `IPlaytimeTracker` | `ArcanumDataModSystem` | `ArcanumServices.Get<IPlaytimeTracker>(ArcanumServiceScope.Server)` |
| `OnlinePlayerCache` | `IOnlinePlayerCache` | `OnlinePlayerCache` | `ArcanumServices.Get<IOnlinePlayerCache>(ArcanumServiceScope.Server)` |
| `EventBus` | `IEventBusService` | `ArcanumLibModSystem` | `ArcanumServices.Get<IEventBusService>(scope)` — per side |
| `CategorizedLogger` | `ICategorizedLogger` | `CategorizedLogger` (consumer calls `Init`) | `ArcanumServices.Get<ICategorizedLogger>()` or `CategorizedLogger.Instance` |
| `DeferredWork` | `IDeferredWorkService` | `ArcanumLibModSystem` | `ArcanumServices.Get<IDeferredWorkService>(scope)` — one instance for both sides, a scheduler per side |
| `GameTimeScheduler` | `IGameTimeScheduler` | `ArcanumPerformanceModSystem` | `ArcanumServices.Get<IGameTimeScheduler>(ArcanumServiceScope.Server)` |
| `StatCoalescingEngine` | `IStatCoalescingEngine` | `ArcanumPerformanceModSystem` | `ArcanumServices.Get<IStatCoalescingEngine>(ArcanumServiceScope.Server)` |
| `StatusEffectService` | `IStatusEffectService` | `StatusEffectModSystem` | `ArcanumServices.Get<IStatusEffectService>(scope)` — per side |
| `EffectResistanceService` | `IEffectResistanceService` | `ArcanumLibModSystem` | `ArcanumServices.Get<IEffectResistanceService>(scope)` — per side |
| `PityTracker` | `IPityTracker`, `IPityProvider` | **Consumer** (e.g. quest/progression mod) | `ArcanumServices.Get<IPityTracker>(ArcanumServiceScope.Server)` |

Notes:

- `PityTracker` is intentionally **not** owned by ArcanumLib. The library provides the implementation; the consuming mod decides the save key and publishes the instance. This avoids multiple mods fighting over the same global tracker.
- `CategorizedLogger` is published by whichever mod calls `CategorizedLogger.Init(api, ...)`. ArcanumLib does not create one automatically.
- `ArcanumLibModSystem` runs first (`ExecuteOrder = -1000`), the performance system at 0.1, so the owned services above are available before most other `StartServerSide` / `StartClientSide` calls.
- Services marked *per side* are registered once per side; in singleplayer both exist in one process, so pass `ArcanumServiceScope.Client` / `Server`, or use `ArcanumServices.GetForSide<T>(side)` / `GetFor<T>(api)` — an unscoped `Get` returns the server's one first.

---

## Building

```bash
dotnet build
```

Requires:

- .NET 10 SDK
- Vintage Story 1.22.1+ (the build expects the `VINTAGE_STORY` environment variable to point to the game directory)

---

## Documentation

Full documentation site: **https://dreadmob.github.io/ArcanumLib/**

API documentation also lives in the [`docs/`](docs) folder. See [`docs/index.md`](docs/index.md) for the complete category index.

---

## Authors

- **[DreadMob](https://gitlab.com/DreadMob)**

---

## License

This project is licensed under the [MIT License](LICENSE).

You are free to use, modify, and distribute this library, provided that the original copyright notice and license text remain intact in any copy or substantial modification.
