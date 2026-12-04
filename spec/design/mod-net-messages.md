# A mod's own co-op network messages (gap G1)

Status: **investigated and built** (2026-12-04): Cairn Recorder 0.4.2, Cairn Playback 0.9.28, tests and a test vector; seen in a played co-op run with Downfall the same day ([`e1-mod-net-messages-results.md`](e1-mod-net-messages-results.md)). Answers `mod-representation-review.md` gap G1 and
`mod-declared-data.md` §10 question 5: can a co-op tape record the network messages a mod defines itself, through
E1 (record kind 13)? **Yes, but not through E1's existing patch.** E1 now has a second source, described in
`spec/extensions/cairn.md` E1, keys 7 and 8.

Sources read: the game's `sts2.dll` v0.114.0, decompiled with ilspycmd 9.1; Cairn Recorder `main` at `22911ab`;
Cairn Playback `main` at `b37277d`; Downfall `lamali292/Downfall`, Auto-Anthonyology `mewcodex/AutoAnthony`, ARAM:
Mayhem `s1f102500012/HextechRunes` and RitsuLib `BAKAOLC/STS2-RitsuLib` (shallow clones of their default branches on
2026-12-04).

Labels: **[decompile]** read in the game's code; **[mod source]** read in a mod's code; **[tests]** covered by a
test; **[inferred]** reasoned, not seen in a played run.

## 1. How a message reaches its handlers

- **Type IDs.** `MessageTypes.Initialize` builds one list: the game's own `INetMessageSubtypes.All`, then
  `ReflectionHelper.GetSubtypesInMods<INetMessage>()`. So a mod's message type gets an ID like any game type, after
  the game's, in an order that depends on the loaded mods. The bus writes it as one byte. **[decompile]**
- **Arrival.** `NetHostGameService.OnPacketReceived` and `NetClientGameService.OnPacketReceived` both deserialize the
  packet (`NetMessageBus.TryDeserializeMessage`) and call `NetMessageBus.SendMessageToAllHandlers(message, sender)`.
  The host first rebroadcasts a `ShouldBroadcast` message to the other clients, never back to the sender. Sending
  never calls the local handlers, so everything passing `SendMessageToAllHandlers` comes from a teammate.
  **[decompile]**
- **Bus buffering.** While `SetBufferMessages(true)` is on (set by `StartRunLobby` and `LoadRunLobby` when the run
  starts loading), a message whose `ShouldBuffer` is true is put aside, and `SendMessageToAllHandlers` is called
  again for it on release. `RunManager.Launch` releases them **before** it raises `RunStarted`. **[decompile]**
- **No handler.** A message type with no registered handler is logged and dropped. **[decompile]**
- **Run-location buffer.** `RunLocationTargetedMessageBuffer.RegisterMessageHandler<T>` (only for
  `IRunLocationTargetedMessage` types) registers its own `HandleMessage<T>` on the bus and calls the real handlers
  through the private `CallHandlersOfType`, at once or when the player reaches the message's location. **[decompile]**

E1 patches `CallHandlersOfType` (`NetMessagePatch`). It therefore sees only messages that a handler registered
through the run-location buffer: 19 game types, and a mod type only if it implements `IRunLocationTargetedMessage`
and registers there. **[source]**

## 2. What the mods do

| Mod | Messages | Registered on | On a co-op tape before this change |
|---|---|---|---|
| Downfall | `PrismaticConfigMessage` (owner net ID, `PrismaticMode`); `ShouldBroadcast`, `ShouldBuffer` true. Sent from a postfix on `RunManager.Launch` and again when a new owner's message arrives. | `RunManager.NetService` directly, in a postfix on `RunManager.InitializeShared` | **No.** It never passes the run-location buffer. |
| Auto-Anthonyology | `ChaosPoolPreparation*` messages (four types) | the lobby's `NetService`, in the character-select lobby | No, and no run tape exists yet: they are lobby messages. Their result is the host's pool snapshot, which the mod puts in the run save (E13 part B). |
| Auto-Anthonyology, Training Room | none of its own: it syncs the deck size and the edited cards through the game's `PlayerChoiceSynchronizer` (`ReserveChoiceId`, `SyncLocalChoice`, `WaitForRemoteChoice`) | the game's `PlayerChoiceMessage` | **Yes**, already: the recorder records `PlayerChoiceReceived` as Choice records. The review's G1 example was wrong on this. |
| ARAM: Mayhem | none | | |
| RitsuLib | its own sidecar messages; "message tails", extra bytes appended in `NetMessageBus.SerializeMessage` and read in `TryDeserializeMessage`, registered for three game messages (`InitialGameInfoMessage`, `StateDivergenceMessage`, `LobbyBeginRunMessage`) | its own transport (sidecar) | Sidecar messages: no (they bypass the bus). Tails: only on game lobby and divergence messages, which E1 does not record anyway. RitsuLib-based mods that send ordinary `INetMessage` types through the game's bus are caught by the new patch. **[inferred]** |

**[mod source]** for every row.

## 3. The change

A second patch, a prefix on `NetMessageBus.SendMessageToAllHandlers`, writes a kind-13 record for a message when:

1. its type is not declared in `sts2.dll` (game types stay with the run-location patch; see §5);
2. the bus will hand it to handlers now: not (buffering and `ShouldBuffer`), and at least one handler is registered;
3. none of its handlers is a `RunLocationTargetedMessageBuffer`'s, since the run-location patch records those (with
   E1 key 6 when held). This keeps a mod type that does use the buffer from being recorded twice.

The record is E1's, with two new optional keys:

- **key 7**, text: the owning mod's manifest ID (`AssemblyInfo.ModForType`, else the loaded mod whose assemblies
  include the type's). Present on every mod-type message, `""` when no loaded mod owns it. Without it, two mods
  with a message class of the same name could not be told apart, and a replayer could not say which mod is missing.
- **key 8**, `true`: the game handed the message to its handlers before the run started (released from the lobby's
  buffer inside `RunManager.Launch`, before `RunStarted`). The recorder holds such messages and writes them right
  after the session's start records.

Size: a Downfall message is about 30 bytes of record (type name 22 bytes, payload 9, key 7 `"Downfall"` 9) plus E12
timing; a co-op run sends it a few times. Nothing changes for game messages.

## 4. Replay

Cairn Playback already decodes a kind-13 payload by class name, looking through the game's types and mods'
(`ReflectionHelper.GetSubtypesInMods`), and delivers it to the handlers registered on its replay net service as a
teammate input. A mod message therefore replays with no new code once the record exists. Changes made:

- the type lookup prefers a type owned by the mod named in key 7, so two mods' classes of the same name do not clash;
- a mod message whose mod is not loaded, whose type is missing, or which nothing handles is **reported** and skipped,
  not a stop: a mod's own message is information the mod needs, not a game decision Playback can check;
- replayed from the seat of the player who sent it, a mod message is information: that player's own mod sends it;
- key 8 messages are delivered as the first steps of the replay. They cannot go before the run starts in a replay;
  for Downfall that is equivalent, since its `Launch` postfix clears what such a message set and asks the teammate
  to send it again. **[inferred]**

## 5. Not covered

- **The recording player's own mod messages** are sent, never received, so they are not recorded, just as their
  game messages are not. Their content is the local player's mod config: part C of E13 (declared config).
- **Lobby messages** (Auto-Anthonyology's pool preparation) come before any run tape. Their effect must be in the run
  save (E13 part B) or declared config.
- **Game message types outside the run-location buffer** are still not recorded by E1. The game has 34 such types
  in v0.114.0. Most are lobby, connection, heartbeat or cosmetic (map drawings, pings, reactions); `PlayerChoiceMessage`
  is recorded as Choice records and `PeerInputMessage` is input sync. `SyncPlayerDataMessage`, `SyncRngMessage`,
  `ChecksumDataMessage`, `StateDivergenceMessage` and `RunAbandonedMessage` are not on a tape; none is a teammate
  decision. Not part of G1.
- **A mod using its own transport** (RitsuLib's sidecar) bypasses the bus and is not recorded. Bytes a mod appends in
  the bus's own serialization (RitsuLib's tails) are not in key 4, which is the message's own `Serialize` output.
- **Seen in a game** (2026-12-04): key 7 on both seats' tapes and key 8 on the host's, replayed clean from both seats; see [`e1-mod-net-messages-results.md`](e1-mod-net-messages-results.md).
