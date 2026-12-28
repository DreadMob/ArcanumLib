---
layout: default
title: Account transfer
nav_order: 43
---

# Account transfer

`ArcanumLib.PlayerTransfer` — moves all progress of one account onto another (a player changed accounts) through every mod that registered its data, merging into what the target already has.

## The command

`/arcanum transfer <from> <to> confirm` (privilege `controlserver`). Both accounts must have joined the server at least once. Without `confirm` it lists what would move; with it the transfer runs and cannot be undone. `/arcanum transfer status` lists transfers still waiting for an account to join.

1. Every registered participant moves its data at once (both accounts may be offline).
2. `ServerData.CustomPlayerData` keys under registered prefixes move.
3. Registered character data is captured from the online player or the saved character. The target receives it immediately if online or on the next login. If the old record cannot be read, the transfer stays queued for a login. The source loses the captured keys immediately if online or at the start of its next session.
4. After-transfer steps run for data outside the world (a website database).

When upgrading, an existing pending entry resumes on login without repeating the world or website steps. An empty status means no delivery is pending. Do not repeat an entire transfer to refresh a client. A pending source or an offline source awaiting cleanup cannot be debited again.

Only data covered by registered participants or keys moves. Review the report for failed or deferred steps.

## Extra land claim limits

A full account transfer includes extra claim areas and volume. Server bonuses and the matching character attributes represent the same credit. The larger copy on each account counts once, then the two accounts' bonuses add up. Base role limits, existing land ownership and separate chunk budgets are unchanged.

For an older, **completed** transfer with missing bonuses, use the following commands with the original and new player names or UIDs. Check that the preview matches what is missing, especially if the target has already had a manual adjustment.

1. `/arcanum transfer FROM TO claims` previews the remaining bonuses without changes.
2. `/arcanum transfer FROM TO claims confirm` moves only those bonuses and their registered one-time grant flags. It skips world participants, rewards and website steps. An offline recipient gets the bonuses on login.

An empty source has nothing to transfer. If a delivery is pending, check `/arcanum transfer status` before doing anything else.

## Registering your data

Any per-player store a mod keeps must register a participant next to its data, or it silently stays on the old account:

```csharp
using ArcanumLib.PlayerTransfer;

PlayerDataTransfer.Register("mymod-reputation", ctx =>
{
    if (PlayerDataMerge.MoveEntry(store.Data.ByUid, ctx.FromUid, ctx.ToUid))
    {
        store.MarkDirty();
        ctx.Note("mymod-reputation", "moved");
    }
});
```

| Registration | For |
|--------------|-----|
| `Register(id, ctx => …)` / `Register(IPlayerDataTransfer)` | Your own stores. Register in every `StartServerSide` (not once per process): the registry is emptied when the server stops. Order of registration = order of execution; same id replaces. A participant that throws lands in `ctx.Failures`, the rest continue. |
| `RegisterEntityAttributePrefix(prefix, fillOnly)` | Player watched attributes that are progress. This is an **allow-list**: most mod keys on a player are transient state. `fillOnly` copies only when the target has no such key (pending rewards), never merges. |
| `ExcludeEntityAttributePrefix(prefix)` | Transient keys under an allowed prefix (combat tags, bindings). |
| `RegisterEntityAttributeSelector(attrs => keys)` | Data-driven key names that no fixed prefix covers. |
| `RegisterPrivateAttributeKey(key)` | Exact server-only `Entity.Attributes` key. Account transfers only. |
| `OnAfterEntityLift(player => …)` | Invalidate caches and refresh the original account after removing captured data. |
| `OnBeforeEntityMerge((player, incoming, prepared) => …)` | Prepare incoming watched keys for an account transfer. Add a key to `prepared` when its value already includes the destination. |
| `OnAfterAccountMerge((player, incoming) => …)` | Process transferred rewards after account data is merged. Skipped for passports. |
| `RegisterWorldModdataKey(key)` | `IServerPlayer.WorldData` mod data; byte blobs cannot merge, the target keeps its own. |
| `RegisterCustomDataPrefix(prefix)`, `RegisterCustomDataMerger(key, merge)` | `ServerData.CustomPlayerData` keys; a merger for structured string values (`a=1;b=2`). |
| `OnAfterEntityMerge(player => …)` | Recount derived totals on the target after its attributes were merged. |
| `RegisterAfterTransfer(id, (ctx, reply) => …)` | Data outside the world. Runs on the server thread and must not block; `reply` may be called later from any thread. |

## Merge rules (`PlayerDataMerge`)

Shared by every participant, so "combine two accounts" means the same everywhere:

- numbers add up (`NumberMerge.Sum`) unless the key names a time, level, tier, record or streak → the larger (`Max`), or a "first…" timestamp → the earlier non-zero (`MinNonZero`); `Classify(key)` picks the rule by the leaf name;
- bools OR, strings keep the target's value, arrays union, objects merge recursively.

Helpers: `MergeTree(target, source)` for tree attributes, `MergeValues(target, source)` for any serializable type, `MoveEntry(dict, from, to, merge?)`, `MoveEntryInEach(outer, from, to)` (per-encounter → per-player maps), `MoveMember(set, from, to)`.

Values where lower is better (best times) or that must not add (unlock times, lockouts, dialogue flags) need an explicit merge function.

## World-to-world passports (`/arcanum passport`)

The account transfer above works inside one world. For a **new world** the old world writes one passport file per
player and the new world reads them back (`ArcanumLib.PlayerTransfer.Passport`).

```
ModData/alegacy-transfer/<exportId>/manifest.json   list of players, source world, SHA-256 of each file
ModData/alegacy-transfer/<exportId>/<uid>.json      the passport: sections with id, category, version, data
ModData/alegacy-transfer/live/<world>/<uid>.json    refreshed at logout and world save (fallback copy)
ModConfig/alegacy-transfer-policy.json              mode per category + per-player overrides
```

The data folder is resolved by the server's `GetOrCreateDataPath("alegacy-transfer")`. Use the export report for the actual path. Treat passports as private player data. Import trusted exports only and take a backup first. A checksum detects accidental changes but cannot authenticate the author.

Set `"WriteLiveCopies": false` in the existing policy object to stop writing automatic character snapshots. It defaults to true. Existing copies remain available as fallbacks and explicit exports still work. A policy read error or unknown mode keeps the previous policy, suspends live writes and blocks imports including pending join work. Correct the file and run `/arcanum passport policy`. A failed ledger load also blocks imports until restored. Always review a dry run before using `confirm`.

| Command (controlserver) | What it does |
|---|---|
| `/arcanum passport export [player]` | Old world: passports of everyone who ever joined (or one). Reads only. The character of an offline player comes from the savegame record (`OfflinePlayerReader`), else from the live copy. |
| `/arcanum passport import <exportId> [player\|all]` | New world: dry run — per category, what would be applied, skipped, or was already applied. |
| `/arcanum passport import <exportId> [player\|all] confirm` | Applies. Mod sections and server-side player data at once; the character part (entity attributes, WorldData) now if the player is online, else at his next join. |
| `/arcanum passport status [exportId]` | Imported players, who still has to join, failures. |
| `/arcanum passport policy` | Re-reads and shows the policy, reports unknown mode words. |

What goes into a passport:

- every key registered for the account transfer (entity prefixes and selectors, WorldData keys, CustomPlayerData prefixes) — automatically, one section per category;
- world-level sections a mod registers: `PlayerPassports.Register<T>(id, category, version, export, import)` or `IPlayerPassportSection`. `export(ctx)` returns the player's data (or null); `import(ctx, data)` applies it with `ctx.Mode` (merge / import) and `ctx.FromVersion` for upgrades. Call it in every `StartServerSide`, like the transfer registrations.
- server-wide records that belong to no single player (who was first to earn a one-of-a-kind reward): `PlayerPassports.RegisterWorld<T>(…)`, kept in the manifest and applied once per export;
- stores keyed by uid in one line: `PlayerPassports.RegisterUidEntry(id, category, version, () => store, markDirty, merge?)`;
- `PlayerPassports.SetCategory(keyPrefix, category)` puts registered keys into a category (longest prefix wins, default `progress`); `RegisterEntityAttributeSelector(selector, category)` does the same for selected keys.
- `PlayerPassports.OnAfterImport((uid, player) => …)` runs once a player's passport is fully applied (player null when he is offline).

Policy modes: `merge` (shared merge rules above, fill-only keys only fill), `import` (the passport wins), `skip` (not
carried over). Server-side player data (`CustomPlayerData`) lives outside the world and normally survives a world change,
so for it `merge` only fills missing keys and `skip` **erases** the old world's keys (activity log). Default categories:
achievements, titles, quests-completed, reputation, runes, cosmetics, playtime, counters, progress → merge;
moderation, settings → import; records, activity-log, cooldowns, quests-active → skip.

Safety: the ledger in the new world (`arcanumlib/passportledger`) records every applied export/player/section, so running
an import twice changes nothing (merge would otherwise add numbers twice); a skipped section is not recorded, so a later
import with another policy can still apply it. A file whose checksum, uid or format does not match is refused. A section
that throws is recorded as failed and retried by the next import; the others are applied.
