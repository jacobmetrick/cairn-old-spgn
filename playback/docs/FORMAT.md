# `.spgn` notes for the replayer

The full format (format 0.2, spirebird-recorder 0.8.0) is documented in section 1 of the research report
`ultimate-custom-run/artifacts/research/spirebird-and-run-stats.md`. Spirebird has no license, so this repo
re-implements the reader from that description and the observed files. It contains none of Spirebird's code.

This file records what the replayer relies on, and what was learned while building it.

## Container
`SPGN`, version bytes, u32 header length, CBOR header map, body profile `V`, u32 body length, a CBOR array of
records, then a trailing CRC-32C of all preceding bytes. `SpgnTape.Parse` checks the CRC (`CrcValid`).

## Producers (header key 6)
Header key 6 is `[recorder name, version]`. Confirmed on the test tapes: Spirebird writes `["spirebird-recorder",
"0.8.0"]`, our recorder `["spgn-recorder", "0.1.0"]`. The reader takes the producer from it before reading any record
(`TapeHeader.Producer`, `TapeProducers.FromName`, exact, case-sensitive match):
- **Ours:** `spgn-recorder` (every tape before the rename to Cairn Recorder) and `cairn-recorder` (recorder commit
  915dbc8 on, header and preamble key 6; its net-ID table title line also starts `# cairn-recorder`). Every extension
  below is read.
- **Spirebird** (`spirebird-recorder`) and **Unknown** (any other name, or no key 6): only Spirebird's format 0.2 is
  read. A number our recorder added means nothing from these producers, since Spirebird may later use it for
  something else: kind 13 is an unknown kind (a plain record, skipped by the script as information), result 3 reads as
  no result (`ResultValue` keeps the number), and integrity key 8, boundary key 12, the owner keys, aux keys 8–10 and
  action key 6 read as absent. Players still come from the per-player RNG counters (key 4).

Our extensions, by number: record kind 13; claims result 3 (`InProgress`); integrity key 8 (resume anchor); boundary
key 12; RewardClaim key 9, ShopBuy key 8, RestOption key 5 (owners); aux type `action_resumed` and aux keys 8–10;
action key 6 (game action ID). Also written by our recorder but not read here: reward type 7 (card upgrade) and run
params key 7 (custom-run flag). Tests: `ProducerTests`, on a co-op tape whose header name is rewritten.

## Facts confirmed while building the replayer (tests in `tests/CairnPlayback.Tests`)
- **Payloads decode with the game's own serializers.** Action payloads (`NetPlayCardAction`, `NetVoteForMapCoordAction`…) and choice payloads (`NetPlayerChoiceResult`) decode with v0.113.0's `PacketReader` and net types when the game's ID vocabulary is temporarily swapped for the tape's net-ID table (`TapeIdScope`). Every action and choice on V9MRG305JUHA, FNLLXR25XG54 and REWZXLEPV5VT decodes, with fewer than 8 unread bits (byte padding) each. This works outside the game in unit tests.
- **Action type IDs shift between builds.** For example, `NetPlayCardAction` is 6 on the tapes but 5 in v0.113.0's list. Type names are stable, so the replayer maps by name.
- **Payload layouts change between builds.** v0.114.0 added `roundIndex` (8 bits) to `NetPickRelicAction`, after the optional relic index, for Blitz chests with two pick rounds (`TreasureRoomRelicSynchronizer`, v0.114.0 decompile). Picks on earlier tapes are 1 or 9 bits, so the v0.114 reader runs past the end; `TapeDecoder` then reads the old layout. v0.114.0's net action list (11 types, `NetPlayCardAction` is 5) and `ActionQueueSynchronizer.RequestEnqueue`, `MerchantSynchronizer.PurchaseLocalEntry`, `NGame.StartNewSingleplayerRun` and the private fields the UI driver reads were checked in the v0.114.0 decompile; the mod builds with no changes beyond the relic pick.
- **The ID table has no property-name section.** Mutable-card choices that reference saved properties would fall back to the running build's property table (none seen on the test tapes).
- **Session records (kind 4).** Key 2 is the Unix time of the resume, not an index, and anchors restart at 1 after it. The game resumes a saved run at the room's entry save. So records between the last room-entry boundary and the session record were undone, and the run-start, combat-start and room-enter boundaries right after it are reload echoes. `ReplayScript` marks them `Discarded` and `ResumeEcho`. The undo is inferred from the game's save points.
- **Turn-start boundaries cover both sides.** V9MRG305JUHA has 223 turn starts against about 100 player turns.
- **Order inside a decision.** A rest-site Smith records its card choice before `rest_option`. A card reward records the choice before its `RewardClaim`. A skipped card reward's claim comes after the next map vote. The replayer starts the input that a choice belongs to before answering the choice.
- **Game mode numbering changed.** v0.111 tapes record standard runs as 1 and the Sealed Deck custom runs as 3. v0.113 has `None, Standard, Daily, Dread, Blitz` plus a separate custom flag. Reading 3 as "custom" on v0.111 is inferred from these tapes. Since 0.9.104 a Cairn tape's custom flag (run params key 7) also makes the replay a custom run: a standard-mode run with modifiers from the custom-run screen records game mode 1 and key 7 true, and was replayed as a non-custom run before (the re-record round trip's Recorder said custom `false`, 2026-12-06). The flag only decides achievements, epochs, metrics and the run history; the game's state is the same either way.
- **No act order on tapes before Cairn Recorder 0.5.5.** From 0.5.5 a Cairn tape records the run's act IDs (run params key 10, spgn-spec E19), and from 0.9.85 the replayer starts the run with them; an act this game does not have (a mod missing or at another version) is named in the replay log and the tape's acts are not used. Without the key the replayer reads the order from the matching run-history `.run` file (read-only, finished runs only) and otherwise falls back to the game's own embark generation, which depends on this profile, its unlocks and the mods' own settings.
- **Boundary events.** Spirebird writes boundaries from `RunManager.RunStarted/RoomEntered/RoomExited/ActEntered` and `CombatManager.CombatSetUp/CombatEnded/TurnStarted`. The replayer snapshots state inside the same events.

## Co-op tapes (spgn-recorder extensions)
spgn-recorder's co-op build (386346d, branch `claude/spgn-coop-capture-75c48f` of spgn-recorder, documented in its
`docs/FORMAT.md`, "Co-op") adds to the format. The reader here was ported from that commit by hand:
- **Kind 13, `NetMessageRecord`:** a teammate's network message: sender net ID (key 2), message class name (3), the
  message's own `PacketWriter` payload (4), the build's type ID (5, prefer the name), deferred flag (6). Cairn
  Recorder 0.4.2 adds, for a message type a mod declares (spgn-spec E1, `design/mod-net-messages.md`): the owning
  mod's manifest ID (7, `""` when unknown) and a before-the-run flag (8). Since 0.9.28 Playback looks the type up in
  that mod first, delivers the message to the mod's handlers like any teammate message, and reports (does not stop
  at) one that does not decode or that nothing handles; seen from the sender's own seat it is information, since
  their mod sends it itself.
- **Boundary key 12, `PlayerStates`:** a state anchor per player, keyed by net ID. Key 9 stays the local player's.
- **Owner keys:** RewardClaim key 9, ShopBuy key 8, RestOption key 5 (null on tapes without them).
- **Aux `action_resumed`** and aux keys 8–10 (game action ID, hook ID, action type).

Confirmed on XR89EH8MLT1J, 4G3Q4R4AM4TA and ULVJWWA3VLAL (tests in `CoopTapeTests`):
- Every action, choice, claim, purchase and rest option has an owner that is a player of the run.
- Every kind-13 record comes from a teammate, never from the local player. All 253 decode with the installed
  v0.114.0 game's own message types (`TapeDecoder.DecodeMessages`), by type name, with under 8 bits left over.
- Every boundary with a local anchor has a key-12 state for every player, and the local entry equals key 9.
  Turn starts have none.
- `SpgnTape.PlayerIds` takes the players in the order the first boundary lists them; on all three tapes that order
  matches the header's character list, so it is taken as the slot order (inferred). `LocalPlayerId` is the player
  whose key-12 state equals key 9 at every anchored boundary; on all three it is slot 0, the host.
- The replay script classifies kind 13 and `action_resumed` as information. A multiplayer tape is still refused at
  replay start; replaying co-op is planned in `docs/COOP-PLAN.md`.
