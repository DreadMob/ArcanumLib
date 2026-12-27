# Contributing and releasing

Target the public API in `src/`. Preserve existing signatures, protobuf field numbers, save keys, asset IDs, channel names and default behavior. Prefer overloads when adding optional policies so previously compiled mods keep working. Add regression coverage for each fix and update the matching feature page. Keep generated files, local paths, game binaries and credentials out of commits.

## Reproduce verification

Install the .NET 10 SDK from [Microsoft](https://dotnet.microsoft.com/download/dotnet/10.0) matching [global.json](global.json), Python 3.10+ and the [Vintage Story server](https://www.vintagestory.at/). The [workflow](.github/workflows/verify.yml) records exact official archive URLs, checksums and game versions. Extract each into its own directory. Keep the API PDB, original Newtonsoft.Json, native libraries, assets and bundled mods. Use a fresh build directory when switching installations.

On Linux with Bash, unzip, sha256sum and libcairo2, run the following from the repository root with a free loopback port 42420. To run another standalone smoke test concurrently, set `ARCANUM_SMOKE_PORT` to a different free port for that run.

```sh
export VINTAGE_STORY=/absolute/path/to/server
bash build/verify.sh
```

On Windows, set `$env:VINTAGE_STORY` to the installation path before using the individual .NET commands. Set `-p:PythonExe=python` if needed. The end-to-end script targets Linux.

| Check | What it establishes |
| --- | --- |
| `dotnet restore ArcanumLib.slnx --locked-mode` | Resolves exact test dependencies. Review lockfile changes after an intentional update. |
| `dotnet build ArcanumLib.slnx -c Release --no-restore -warnaserror -p:CreateReleasePackages=true` | Compiles against real game assemblies and checks mod metadata, JSON keys, translations and archive contents. |
| `dotnet test tests/ArcanumLib.Tests -c Release --no-build` | Fast tests using pure data, real game types and NSubstitute doubles. The slot tests use real Cairo rasterization with a simulated client and texture API. Set `NATIVE_SLOT_PREVIEW` to an absolute PNG filename to generate the optional comparison. No server boot. |
| `tests/Consumer` and `python3 build/smoke.py` | The script in `build/verify.sh` extracts the actual release DLL, compiles a fresh consumer without a project reference and starts both ZIPs on a standalone server bound to localhost. Uses a temporary copy of the fixture, checks the event log and sends `/stop`. |
| `dotnet test tests/ArcanumLib.AtlasTests -c Release --no-build` | Atlas boots real in-process headless servers and exercises simulated players, commands, game objects and a world restart. Run both tests in the restart class together. |

`tests/ArcanumLib.AtlasFixture` authors the test save. Leave the checked-in fixture intact unless changing the test world intentionally. Run `git diff --check` and `dotnet format analyzers ArcanumLib.slnx --no-restore --verify-no-changes --severity warn` before submitting. Include game version, side, reproduction steps and redacted log excerpts in bug reports.

## Release checklist

1. Check [modinfo.json](resources/modinfo.json), project version, example dependency, README and changelog together. Confirm the previous public ModDB release and compare its DLL with the candidate using Microsoft ApiCompat. Keep both license files.
2. Verify on the two CI versions. Build the distributed ZIP against **1.22.1**. Repeat in a clean checkout with the same SDK, game archive and Python/zlib, then compare `artifacts/ArcanumLib-1.0.0.zip.sha256`. Only the ZIP belongs in `Mods/`. It contains the mod DLL, manifest, icon, three JSON assets and two license files.
3. Use a backed-up world for manual client checks. Join a matching dedicated server with the sample, reconnect and check the visit count. Open and close the same singleplayer world twice. Check hotkeys, map redraw, HUD, holograms, animation playback, ground storage and preview rendering. Reopen a clock after disabling all chimes. Check slot backgrounds and hover at two GUI scales. Try English and Russian. Check both logs for duplicate callbacks and stale textures.
4. Review changes with the maintainer. After approval, integrate the reviewed commit, create the agreed version tag and publish the verified ZIP, checksum, release notes and tested game versions. Never upload the game installation, test save, developer bundle or sample as part of the mod. Keep a rollback copy of the previous release.
