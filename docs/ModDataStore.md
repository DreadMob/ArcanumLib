---
layout: default
title: ModDataStore
nav_order: 40
has_children: true
---

# ModDataStore

Versioned per-savegame data persistence.

## What is it for?

Use `ModDataStore` when your mod needs to save data that belongs to the current world/save, not to a global config:

- Player progression counters.
- World state, territorial ownership, faction treasuries.
- Item/effect cooldowns and status state.
- Any data that must survive server restarts but is tied to a save.

It is server-side only and serializes to JSON inside the savegame.

## Quick example

```csharp
using ArcanumLib.Persistence;

var store = ModDataStore.GetOrCreate<MySaveData>(sapi, "mymod", "state", 1);
store.Data.Counter++;
store.MarkDirty();
store.Save();
```

## Usage

### Create a store

```csharp
var store = ModDataStore.GetOrCreate<MySaveData>(sapi, "mymod", "state", dataVersion: 1);
```

`MySaveData` must have a parameterless constructor. `dataVersion` starts at `1` and is incremented when the data shape changes.

### Read and write

```csharp
store.Load();
if (store.LoadFailed) return;
store.Data.Counter++;
store.MarkDirty();
store.Save();
```

`Data` is created lazily. If no save exists, a fresh instance is returned.

### Use a custom root type

Useful when the root object is a dictionary:

```csharp
var store = ModDataStore.GetOrCreate(
    sapi, "mymod", "counters", 1,
    () => new Dictionary<string, int>());

store.Data["players"] = store.Data.GetValueOrDefault("players") + 1;
store.MarkDirty();
store.Save();
```

### Global API

On the server (`ArcanumDataModSystem` registers the store registry), you can omit `sapi`:

```csharp
var store = ModDataStore.GetOrCreate<MySaveData>("mymod", "state", 1);
```

## ModSystem integration

Register a store in `StartServerSide` after `ArcanumDataModSystem` starts. Add migrations before first accessing `Data`. Mutate the live object on the server thread after the save is ready. Call `MarkDirty()` after each change. The library saves dirty stores on world saves and graceful shutdown. See the compiled `tests/Consumer/WelcomeSystem.cs` example.

## Notes

- `ModDataStore` is **server-side only**.
- Both facade overloads require a registered `ModDataStoreRegistry`. In isolated tests you can instantiate the registry and call its `GetOrCreate` overload with a test API.
- Increment `dataVersion` when the data shape changes; future migrations can check this value.
- `MarkDirty()` must be called when `Data` is modified, otherwise `Save()` is a no-op.
- `IsDirty` returns `true` if the store has been modified since the last successful `Save()`.
- `ArcanumDataModSystem` loads every registered store when the savegame is loaded or created and saves them on world save. A store already loaded from the current savegame is not loaded again, so unsaved changes survive repeated lifecycle events; `Load()` always reloads.

## Load failures

A load fails when the stored entry cannot be parsed, its version is newer than `dataVersion`, or a migration is missing, returns null or throws. A missing entry is not a failure. After a failure:

- `LoadFailed` is `true` and `Data` holds factory defaults;
- `Save()` writes nothing, so the stored entry stays as it was, and logs that once;
- the stored bytes are copied to `<StoreKey>.loadfailed` in the savegame (`ModDataStoreInstance.BackupKey`).

The next successful `Load()` clears the state. `IModDataStore<T>.LoadFailed` defaults to `false` for other implementations.

## Migrations

When you bump `dataVersion`, register a migration from each old version to transform the loaded JSON before it is assigned to `Data`. A migration registered for version `n` turns version `n` into `n + 1`:

```csharp
store.RegisterMigration(1, old =>
{
    var data = old.ToObject<MySaveData>();
    data.NewField = data.OldField;
    data.OldField = default;
    return JToken.FromObject(data);
});
```
