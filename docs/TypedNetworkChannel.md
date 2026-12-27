---
layout: default
title: TypedNetworkChannel
nav_order: 110
has_children: true
---

# TypedNetworkChannel

## What is it for?

`ArcanumLib.Network.TypedNetworkChannel` wraps a Vintage Story `IClientNetworkChannel` or `IServerNetworkChannel` to reduce the boilerplate of registering message types, sending packets, and handling them.

## When to use it

- You need a server-to-client or client-to-server channel and want to avoid manual packet serialization setup.
- You want strongly-typed message handlers instead of raw byte arrays.
- You are sending small POCO messages that have a public parameterless constructor.

## Quick example

The compiled example in `tests/Consumer/WelcomeSystem.cs` sends the number of visits when a player joins. It uses a `[ProtoContract]` message with a public parameterless constructor and a stable `[ProtoMember(1)]` integer. Register message types in the same order on both sides. Run channel registration on the appropriate game thread.

```csharp
// StartServerSide
var server = ArcanumChannelHub.GetOrCreate(sapi, "arcanumexample-welcome")
    .AddMessageType<Welcome>();

// StartClientSide
ArcanumChannelHub.GetOrCreate(capi, "arcanumexample-welcome")
    .On<Welcome>(msg => capi.Logger.Notification("Visits {0}", msg.Visits));

// Server, once the receiving player is ready
server.SendToPlayer(new Welcome { Visits = 1 }, player);
```

For client requests use `OnServer<T>` and validate the sender, permitted actions and payload before changing the world. The typed wrapper handles transport. For block entities see [packet security](PacketSecurity.md).

## API overview

`TypedNetworkChannel` automatically detects whether the passed `ICoreAPI` is a client or server API and creates the correct underlying channel.

| Method | Side | Description |
|--------|------|-------------|
| `On<T>(Action<T> handler)` | Client | Register a handler for incoming messages of type `T`. |
| `OnServer<T>(Action<IServerPlayer, T> handler)` | Server | Register a handler for incoming messages of type `T` from a player. |
| `Send<T>(T message)` | Both | Send a message over the channel. On the server, broadcasts to all connected players. |
| `SendToPlayer<T>(T message, IServerPlayer player)` | Server | Send a message to one specific player. |
| `SendToPlayers<T>(T message, IEnumerable<IServerPlayer> players)` | Server | Send a message to a collection of players. |
| `SendToAllExcept<T>(T message, IServerPlayer? exceptPlayer)` | Server | Broadcast to all online players except the given one. |

## Sharing a channel: ArcanumChannelHub

Two mods (or two places in one mod) that want the same channel name on the same side get the same wrapper, so the Vintage Story channel is registered once:

```csharp
var ch = ArcanumChannelHub.GetOrCreate(api, "mymod:shared");   // TryGet(api, name, out ch) to only look
```

Extra message types through the shared channel add up. Vintage Story keeps **one** handler per packet type per channel, so if two consumers attach `On<T>`/`OnServer<T>` for the same type, the last one wins.

## Notes

- `OnServer<T>` requires `Action<IServerPlayer, T>`.
- `On<T>` is client-side and requires `Action<T>`.
- `SendToPlayer<T>`, `SendToPlayers<T>`, and `SendToAllExcept<T>` only work on a server channel.
- `Send<T>` on the server is broadcast; use `SendToPlayer` or `SendToPlayers` for targeted delivery.
- Message types must have a public parameterless constructor.
