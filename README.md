# ArcanumLib

[![Version 1.0.0](https://img.shields.io/badge/version-1.0.0-blue.svg)](resources/modinfo.json)
[![Vintage Story 1.22](https://img.shields.io/badge/Vintage_Story-1.22.1–1.22.7-6b853e.svg)](docs/GettingStarted.md)
[![MIT](https://img.shields.io/badge/license-MIT-green.svg)](LICENSE)

A shared code mod for Vintage Story. Use it to persist world data, schedule work on the game thread, exchange typed messages, draw HUDs and maps, or implement gameplay features such as status effects and contract boards. Your mod can use any one of these features without installing an Alegacy mod.

[Install and write a first mod](docs/GettingStarted.md) · [API guide](https://dreadmob.github.io/ArcanumLib/) · [Examples](tests/Consumer) · [Changes in 1.0.0](CHANGELOG.md)

## Install

1. Download **ArcanumLib-1.0.0.zip** from the [mod page](https://mods.vintagestory.at/arcanumlib) when available, or [build it locally](#build-and-test). Verify the version in the ZIP's root `modinfo.json`.
2. Stop the game and server. Remove any older copy of ArcanumLib from the active data folder's `Mods/`. Put the unopened ZIP there on **both client and server**. Singleplayer uses the same installation for both sides.
3. Restart and check the mod list for **Arcanum Lib 1.0.0**. Server operators with the appropriate privileges can run `/arcanum diagnose`.

Target platform is Vintage Story **1.22.x**, minimum **1.22.1**, with the bundled game modules. CI checks the official Linux servers at 1.22.1 and 1.22.7. Later patches and 1.23 require separate validation. Mod authors need .NET 10.

- **[Schematics](docs/Schematics.md)** — incremental scans, palette storage, native schematic exchange, transforms, material planning, client highlights and resumable construction.

## Use it in a mod

Add `"arcanumlib": "1.0.0"` to the [dependencies object](tests/Consumer/modinfo.json) and reference `ArcanumLib.dll` with `Private="false"`. Ship the dependency separately. In a `ModSystem`, resolve a service from the API of the side you are running on.

```csharp
using ArcanumLib.Core;
using ArcanumLib.Events;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

public sealed class GreetingSystem : ModSystem
{
    public sealed record Greeting(string Text) : IEvent;

    public override void StartServerSide(ICoreServerAPI api)
    {
        var bus = ArcanumServices.GetFor<IEventBusService>(api);
        if (bus == null) return;
        using var subscription = bus.Subscribe<Greeting>(e => api.Logger.Notification(e.Text));
        bus.Publish(new Greeting("Hello from the server"));
    }
}
```

`Publish` invokes handlers synchronously on this side. The subscription above lasts for one call. Keep a field and release it in `Dispose()` for longer subscriptions. For networked messages, see the [welcome mod](tests/Consumer/WelcomeSystem.cs).

## Find an API

| Goal | Start here |
| --- | --- |
| Choose a side, share services, clean up | [Lifecycle](docs/ArcanumLibModSystem.md), [services](docs/ArcanumServices.md), [event bus](docs/EventBus.md), [cleanup](docs/CleanupScope.md) |
| Validate settings and migrate saves | [ModConfig](docs/ModConfig.md), [ModDataStore](docs/ModDataStore.md), [account transfer and passports](docs/PlayerTransfer.md) |
| Coordinate work and messages | [Deferred work](docs/DeferredWork.md), [game time](docs/GameTimeScheduler.md), [network channels](docs/TypedNetworkChannel.md), [block packets](docs/BlockEntityPackets.md), [access checks](docs/PacketSecurity.md) |
| Add gameplay rules | [Actions](docs/ActionRegistry.md), [effects](docs/StatusEffects.md), [contract goals and rewards](docs/ContractBoards.md), [loot](docs/LootTable.md), [pity](docs/PityTracker.md) |
| Draw an interface | [GUI](docs/ArcanumGui.md), [controls](docs/GuiControls.md), [HUDs](docs/Huds.md), [radial styles](docs/RadialMenu.md), [maps](docs/ChunkGrid.md), [holograms](docs/Holograms.md) |
| Work with game content | [Assets](docs/ModAssetLoader.md), [blocks](docs/Blocks.md), [vehicles](docs/Vehicles.md), [rendering](docs/Rendering.md), [animations](docs/PlayerAnimations.md), [particle effects](docs/ParticleEffects.md) |

The [full index](docs/index.md) covers the remaining modules. Some features have global effects, including multiblock reach, client atlas padding and the player behavior patch. See [compatibility and migration](docs/GettingStarted.md#compatibility-and-migration) before updating an existing server.

## Build and test

Use the SDK in [global.json](global.json), Python 3.10+ and an extracted game or dedicated server. Point `VINTAGE_STORY` at the directory containing `VintagestoryAPI.dll`, `Lib/` and `Mods/`.

```sh
export VINTAGE_STORY=/absolute/path/to/vintagestory
dotnet restore ArcanumLib.slnx --locked-mode
dotnet build ArcanumLib.csproj -c Release --no-restore -p:CreateReleasePackages=true
```

The installable ZIP and SHA-256 file land in `artifacts/`. Run `bash build/verify.sh` for the Linux release checks, including the example mod and real server. See [contributing and release checks](CONTRIBUTING.md) for commands, Windows setup and manual client checks.

## Community and licensing

Report reproducible issues on [GitHub](https://github.com/DreadMob/ArcanumLib/issues) or discuss ideas on [Discord](https://discord.gg/uvybdcAdV8). The mod manifest credits DreadMob and Flajakay.

ArcanumLib uses the [MIT license](LICENSE). The adapted MP3 decoder under `src/Audio/NLayer` is from [NLayer](https://github.com/naudio/NLayer) and carries its [own MIT notice](LICENSE.NLayer). Distribute both notices with the library. Game assemblies and test fixtures are excluded from the release ZIP.
