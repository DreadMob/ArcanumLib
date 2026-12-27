---
layout: default
title: CategorizedLogger
nav_order: 40
---

# CategorizedLogger

File and console logger with per-category files, structured events, and throttled debug output.

## What is it for?

- Writing `INFO`/`WARN`/`DEBUG` logs into per-category files inside a mod subfolder.
- Mirroring important messages to the in-game console with a configurable prefix.
- Throttling repetitive debug messages to avoid per-tick log bloat.

## Give your mod its own logger

Keep this instance for the lifetime of your mod and dispose it on unload. Pass a unique folder name under the game's Logs directory. Choose a small set of stable categories because each file stays open until logging is disabled or the logger is disposed.

```csharp
using ArcanumLib.Logging;
using Vintagestory.API.Common;

static CategorizedLogger CreateLogger(ICoreAPI api)
    => new(api, new LogConfig
    {
        Mode = LogMode.Debug,
        FlushIntervalMs = 2000,
        DebugThrottleMs = 750,
        MaxDebugKeys = 512
    }, "arcanumexample");
```

With the returned instance, call `logger.Info("combat", $"Player hit target for {damage}")` or `logger.Debug("combat", "Waiting for target")`. Use `logger.FlushAll()` before reading the files.

| LogConfig property | Default | Behavior |
|---|---|---|
| `FlushIntervalMs` | 5000 | Flush when a write arrives after this interval. Zero flushes every write. |
| `DebugThrottleMs` | 1000 | Log the first debug message per category and text, then suppress repeats during this window. Zero disables throttling. |
| `MaxDebugKeys` | 4096 | Maximum active windows per instance. The oldest entry leaves first. Must be positive. |

Use `ICategorizedLogger.ApplyConfig` on your instance to apply a new configuration. This resets the debug windows. Disabling file output closes its writers. The static `CategorizedLogger.Init` replaces the shared logger registered in `ArcanumServices`, so use it only if you own that registration.
