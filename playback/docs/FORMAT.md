# `.spgn` notes for the replayer

The full format (format 0.2, spirebird-recorder 0.8.0) is documented in section 1 of the research report
`ultimate-custom-run/artifacts/research/spirebird-and-run-stats.md`. Spirebird has no license, so this repo
re-implements the reader from that description and the observed files. It contains none of Spirebird's code.

This file records what the replayer relies on, and what was learned while building it.

## Container
`SPGN`, version bytes, u32 header length, CBOR header map, body profile `V`, u32 body length, a CBOR array of
records, then a trailing CRC-32C of all preceding bytes. `SpgnTape.Parse` checks the CRC (`CrcValid`).

## Facts confirmed while building the replayer (tests in `tests/SpgnReplay.Tests`)
- **Payloads decode with the game's own serializers.** Action payloads (`NetPlayCardAction`, `NetVoteForMapCoordAction`…) and choice payloads (`NetPlayerChoiceResult`) decode with v0.113.0's `PacketReader` and net types when the game's ID vocabulary is temporarily swapped for the tape's net-ID table (`TapeIdScope`). Every action and choice on V9MRG305JUHA, FNLLXR25XG54 and REWZXLEPV5VT decodes, with fewer than 8 unread bits (byte padding) each. This works outside the game in unit tests.
- **Action type IDs shift between builds.** For example, `NetPlayCardAction` is 6 on the tapes but 5 in v0.113.0's list. Type names are stable, so the replayer maps by name.
- **Payload layouts change between builds.** v0.114.0 added `roundIndex` (8 bits) to `NetPickRelicAction`, after the optional relic index, for Blitz chests with two pick rounds (`TreasureRoomRelicSynchronizer`, v0.114.0 decompile). Picks on earlier tapes are 1 or 9 bits, so the v0.114 reader runs past the end; `TapeDecoder` then reads the old layout. v0.114.0's net action list (11 types, `NetPlayCardAction` is 5) and `ActionQueueSynchronizer.RequestEnqueue`, `MerchantSynchronizer.PurchaseLocalEntry`, `NGame.StartNewSingleplayerRun` and the private fields the UI driver reads were checked in the v0.114.0 decompile; the mod builds with no changes beyond the relic pick.
- **The ID table has no property-name section.** Mutable-card choices that reference saved properties would fall back to the running build's property table (none seen on the test tapes).
- **Session records (kind 4).** Key 2 is the Unix time of the resume, not an index, and anchors restart at 1 after it. The game resumes a saved run at the room's entry save. So records between the last room-entry boundary and the session record were undone, and the run-start, combat-start and room-enter boundaries right after it are reload echoes. `ReplayScript` marks them `Discarded` and `ResumeEcho`. The undo is inferred from the game's save points.
- **Turn-start boundaries cover both sides.** V9MRG305JUHA has 223 turn starts against about 100 player turns.
- **Order inside a decision.** A rest-site Smith records its card choice before `rest_option`. A card reward records the choice before its `RewardClaim`. A skipped card reward's claim comes after the next map vote. The replayer starts the input that a choice belongs to before answering the choice.
- **Game mode numbering changed.** v0.111 tapes record standard runs as 1 and the Sealed Deck custom runs as 3. v0.113 has `None, Standard, Daily, Dread, Blitz` plus a separate custom flag. Reading 3 as "custom" on v0.111 is inferred from these tapes.
- **No act order on tapes.** The replayer reads it from the matching run-history `.run` file (read-only) and otherwise falls back to the game's own embark generation.
- **Boundary events.** Spirebird writes boundaries from `RunManager.RunStarted/RoomEntered/RoomExited/ActEntered` and `CombatManager.CombatSetUp/CombatEnded/TurnStarted`. The replayer snapshots state inside the same events.
