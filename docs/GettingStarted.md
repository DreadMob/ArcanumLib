---
layout: default
title: Getting Started
nav_order: 2
---

# Your first dependent mod

Use this guide with ArcanumLib **1.0.0**, Vintage Story **1.22.1–1.22.7** and a .NET 10 code mod. The sample project in `tests/Consumer` contains a complete mod. Its two systems share one manifest.

## Install and reference

Put the original ArcanumLib ZIP in the active data directory's `Mods` folder on the server and every client. Extract a separate copy of the DLL into a development directory outside `Mods`. Set `ArcanumLibDir` to that directory. Set `VINTAGE_STORY` to the game installation. Example references inside your project file follow.

```xml
<ItemGroup>
  <Reference Include="VintagestoryAPI" HintPath="$(VINTAGE_STORY)/VintagestoryAPI.dll" Private="false" />
  <Reference Include="ArcanumLib" HintPath="$(ArcanumLibDir)/ArcanumLib.dll" Private="false" />
  <Reference Include="Newtonsoft.Json" HintPath="$(VINTAGE_STORY)/Lib/Newtonsoft.Json.dll" Private="false" />
  <Reference Include="protobuf-net" HintPath="$(VINTAGE_STORY)/Lib/protobuf-net.dll" Private="false" />
</ItemGroup>
```

Use the game's Newtonsoft and protobuf assemblies for config and packets. Keep the DLLs out of your own distribution. For development with a local checkout, replace the ArcanumLib reference with a `ProjectReference` to `ArcanumLib.csproj` and check the package contents before distributing.

Merge this entry into your existing [modinfo.json](https://wiki.vintagestory.at/Modding:Modinfo). Use your own mod ID.

```json
{
  "type": "code",
  "modid": "arcanumexample",
  "name": "Arcanum Example",
  "version": "1.0.0",
  "side": "universal",
  "dependencies": {
    "game": "1.22.1",
    "arcanumlib": "1.0.0"
  }
}
```

## Follow the sample

1. In `tests/Consumer/ExampleSystem.cs`, `StartServerSide` loads a validated limit from the server's `ModConfig/arcanumexample.json`. A missing file gives the default 12. It resolves the server event bus and logs `[ArcanumExample] Ready with limit 12` through a short-lived subscription.
2. In `WelcomeSystem.cs`, the server obtains a per-world counter and registers a protobuf message. The client registers the same message on the same channel. On `PlayerNowPlaying` the server increments the counter, calls `MarkDirty()` and sends the new count to that player. Disconnect and reconnect to observe the next number in the client log.
3. Run `bash build/verify.sh` from the repository on Linux. It builds the sample against the **packaged DLL**, boots the sample ZIP alongside the library in a temporary server data folder, verifies the startup line, then runs Atlas. Interactive join, rendering and client packet delivery require a game client.

## Choose the right hook

| Hook | Appropriate work |
| --- | --- |
| `StartPre` | ArcanumLib joins the runtime at order −1000. Later systems can register shared contracts. Side services may still be unavailable. |
| `AssetsLoaded` | Read assets from your domain. Make asset codes unique across mods. |
| `StartServerSide` | Register stores, migrations and server packet handlers. For stores, choose an order after the default data system, such as 1. Keep authority over inventory and progression on the server. |
| `StartClientSide` | Set up channel types in matching order, HUDs and per-client caches. |
| `Dispose` | Detach handlers, dispose subscriptions, cancel scheduled keys and release your own textures on the client thread. The library owns the shared runtime. |

In singleplayer both sides share a process. Use `ArcanumServices.GetFor<T>(api)` for side-aware lookup or an explicit client/server scope for strict isolation. Unscoped lookup prefers Global, Server, Client, then World. A registry lock protects registrations only. Treat mutable game objects, config updates and store mutations as main-thread work. Marshal background results through the appropriate game event API.

## Extend existing features

- Publish a shared `IEvent` type from a common assembly. Use [typed network messages](TypedNetworkChannel.md) across processes. Never use client-supplied identity or a successful decode as authorization.
- Register a contract goal or reward handler using [IBoardGoal and IBoardRewardSource](ContractBoards.md). Use a mod-specific kind and keep it stable across saves.
- Provide an [IRadialMenuStyle](RadialMenu.md) for custom client drawing. Keep per-world textures out of long-lived style objects.
- Add [player animation files](PlayerAnimations.md) under your asset domain. Existing channel and attribute names are compatibility details.
- For server configuration, see [ModConfig](ModConfig.md). For persistence, check [load failures and schema migrations](ModDataStore.md) before changing a live save.

## Compatibility and migration

Stop all instances and back up the save, player data, config and passport exports. Replace the RC archive on both sides and update the dependency version when adopting 1.0.0 features. Remove any embedded copy of the library. Existing 1.0.0-rc.19 store keys, packet names, board field numbers and passport paths are retained. Do not rename `alegacy-transfer`, `alegacy-transfer-policy.json`, `alegacyplayeranimations` or the `alegacyvsquest` animation identifiers.

From rc.17, check the [passport policy](PlayerTransfer.md), multiblock reach (23 up), map colors and side-specific lookups. Back up first and rehearse imports without `confirm`. Existing settings default to writing live passport copies. Unknown policy modes now block imports. A throwing config callback now keeps the previous settings. Check for remaining registrations if a shared disposable stays alive.

The supported test targets are the stable 1.22.1 and 1.22.7 Linux servers. The minimum in the manifest cannot enforce an upper bound. Revalidate Harmony targets, Cairo, GUI and serialization before changing game branches. To roll back, restore matching mods, world and config from the same backup.

## Troubleshooting

| Symptom | What to check |
| --- | --- |
| Dependency missing or wrong version | Check the active data path, duplicate copies, ZIP root and matching client/server versions in the logs. |
| MSBuild cannot resolve game assemblies | Use an absolute installation path, including the original `Lib` and `Mods` subfolders. Rebuild after switching versions. |
| Service is null | Check the side and execution order. Consumer-provided trackers and loggers require registration. |
| Save appears empty | Inspect `LoadFailed` and the log before editing. Restore or migrate the original data, then load again. Use `MarkDirty()` after edits. |
| Client misses packets | Match channel names, registration order and protobuf field numbers. Send after the player is ready. Only the latest handler for each channel/type runs. |
| Passport command reports an invalid policy | Fix the named setting, run `/arcanum passport policy`, repeat the dry run and review the reported changes. |
| GUI or map fails | Check `client-main.log` for game/library versions and patch errors. Try a clean profile with the library and one consumer. |

The examples in `tests/Consumer` are compiled in CI. Other feature pages include illustrative fragments with surrounding mod code omitted. They are not all compiled as standalone programs.
