---
layout: default
title: ModConfig
parent: "ModDataStore"
nav_order: 1
---

# ModConfig

Typed configuration wrapper with load, save, validation, and defaults.

## Choose a file

Use `ArcanumLib.Persistence.ModConfig<T>` for settings in the active data directory's `ModConfig` folder. Server and client settings are separate. The library does not send them to players. For world-specific data see [ModDataStore](ModDataStore.md).

Use a mod-specific relative file name. Inside a system with a public `Settings` class and a positive default `Limit`, use the following calls.

```csharp
var config = new ModConfig<Settings>(api, "arcanumexample.json",
    validate: settings => settings.Limit > 0);
var result = config.Load();
if (result.Kind == ConfigResultKind.DefaultsUsed)
{
    var saved = config.Save();
    if (!saved.IsSuccess) api.Logger.Error("[Example] {0}", saved.Message);
}
```

`Settings` must be a reference type with a public parameterless constructor. Choose valid defaults because the validator runs on supplied values. An administrator can set `{ "Limit": 16 }`.

## Outcomes

| Operation | What to handle |
| --- | --- |
| `Load()` or `Reload()` | `Success` and `DefaultsUsed` have `IsSuccess == true`. A missing file resets to defaults. Call `Save()` explicitly to create it. |
| Parse or validation failure | `ParseFailed` or `ValidationFailed`. First load supplies defaults. A reload retains the live value. Inspect `Message`. |
| `onLoaded` throws during application | `CallbackFailed`. The previous reference is restored. Avoid irreversible side effects in callbacks. |
| `TryApplyJson(json)` | Validates and applies in memory. Returns false on parse, validation or callback failure. A successful call counts as a live value for later reloads. |
| `Save()` | Writes the current object. A failed backup or write returns `IOError`. |
| `ToJson()` | Serializes with the supplied Newtonsoft settings, indented by default. Disk reads use Vintage Story's typed config loader. |

Before overwriting an invalid file the wrapper attempts to preserve it as `<name>.broken.json`. Archive that copy before another repair. Do not save unconditionally after a failed load. See [passport policy](PlayerTransfer.md) for the library's own server settings.
