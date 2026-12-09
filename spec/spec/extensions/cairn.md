# Cairn extensions to SPGN 0.2

Status: **proposed**. Every number in this document is used by Cairn Recorder today, but none is agreed with
Spirebird. Until it is, each one means what this document says **only on tapes whose header key 6 names Cairn**
([`../core.md`](../core.md), section 9.3).

The key words MUST, SHOULD and MAY are used as in [`../core.md`](../core.md).

## Producer

| | |
|---|---|
| Producer names (header key 6, preamble key 6) | `cairn-recorder` (current), `spgn-recorder` (former, tapes written before 2026-11-29) |
| Producer version | `0.5.9` added E14 part B (kind 17); `0.5.8` added E20; `0.5.5` added E19; `0.5.4` added E18; `0.5.1` added E17 (`0.5.0` wrote it as keys 34 and 35; it was never released); `0.4.6` added E16; `0.4.4` added built-in E13 part C declarations for popular mods; `0.4.3` added E13 part C (ModState key 4) and excluded mods in key 6; `0.4.2` added E1 keys 7 and 8 (mods' messages); `0.4.0` (E14 added); `0.3.0` added E12; `0.2.0` added E9–E11; `0.1.0` wrote E1–E8 |
| Reader | Cairn Playback (`cairn-playback`, formerly `spgn-replay`): E14 part B from 0.9.100; E20 from 0.9.95; E19 from 0.9.85; E18 from 0.9.73; E17 from 0.9.47 (0.9.44–0.9.46 read keys 34 and 35) (option "Show attention"); E1–E6 from branch `claude/v0114-codex-v9-826ae1` commit `f6dbae2`; E9 from 0.9.x; E10 from branch `claude/modifier-props`; E14 from 0.9.18 (branch `claude/console-commands`; refused commands go on from 0.9.98); E1 keys 7 and 8 from 0.9.28 |
| Source checked | Cairn Recorder (`cairn-recorder`), E1–E8 at `915dbc8`; E9–E11 on branch `claude/recorder-0.2.0`: `src/SpgnWriter/TapeRecords.cs`, `TapeBuilder.cs`, `TapeBranch.cs`, `src/CairnRecorder/GameFacts.cs`, `RecordingSession.cs`; E12 on branch `claude/distracted-fermi-fdccff`: `src/SpgnWriter/TapeClock.cs`, `src/Spgn/TapeTiming.cs`, `src/CairnRecorder/RecordingSession.cs`, `Patches.cs`, `FocusWatch.cs`; E14 on branch `claude/console-commands`: `src/CairnRecorder/ConsolePatches.cs`, `GameFacts.cs`, `src/SpgnWriter/TapeRecords.cs`, `TapeBuilder.cs`, `src/Spgn/ConsoleCommandRecord.cs` |

Both names mean the same producer. A reader that knows Cairn MUST accept both.

**Why the rename matters for the format:** readers decide what extension numbers mean from this name, so the
name is part of the format. The old name stays recognised for the tapes already written.

## Evidence labels

| Label | Meaning |
|---|---|
| **[source]** | Read in Cairn Recorder's writer code at the commit above. |
| **[tests]** | Covered by Cairn Recorder's or Cairn Playback's test suites. |
| **[co-op tapes]** | Seen on the three co-op tapes recorded in the game on v0.114.0 (two 2-player runs, one 3-player win), all recorded on the host's machine. |
| **[inferred]** | Reasoned, not yet seen in a played run. |

## Summary

| # | Number | Where | What | Without Cairn support a reader… |
|---|---|---|---|---|
| E1 | kind **13** | record | NetMessage: a teammate's network message, the game's or a mod's (keys 7, 8) | skips it (unknown kind) |
| E2 | key **9** | RewardClaim | owner net ID | sees a claim with no owner |
| E2 | key **8** | ShopBuy | buyer net ID | sees a purchase with no owner |
| E2 | key **5** | RestOption | player net ID | sees an option with no owner |
| E2 | key 3 (meaning) | aux `shop_purchase` | buyer, not always the local player | reads it as the owner, which is now right |
| E3 | key **12** | Boundary | state anchor per player | sees only the local player's state (key 9) |
| E4 | key **6** | Action | the game's `GameAction.Id` | ignores it |
| E5 | aux **`action_resumed`**, aux keys **8–10** | Aux | resumed actions; IDs on `hook_action` | ignores them |
| E6 | result **3**, integrity key **8** | header | in-progress tape and its resume anchor | sees an unknown result |
| E7 | reward type **7** | RewardClaim key 3 | card upgrade reward | sees an unknown reward type |
| E8 | key **7** | run params | custom-run flag | ignores it |
| E9 | header key **120**, preamble key **20**, session key **20** | header, preamble, Session | each player's own unlocks | has only the merged unlocks of keys 104–106 (core 4.5) |
| E10 | key **8** | run params | each modifier's saved settings | knows the modifiers but not their settings (core 4.1) |
| E11 | preamble key **21**, header key **121** | preamble, header | the replayed tape a branched tape starts with | reads the branched tape as an ordinary run |
| E12 | keys **22–28** | every record | decision timing: time since the previous record, think time, pauses, input lag, game speed | has no times; still reads every record |
| E13 | kinds **14** and **16**, preamble keys **30**, **31**, session key **30**, boundary key **30**, E11 key 21 key **7** | record, preamble, Session, Boundary | each mod's build and a summary of its Harmony patches (part A); the mod-owned parts of the run save and their digest at room entries (part B); config values a mod declares in its manifest (part C); picks on a mod's own screens (part E, kind 16) | has each mod's ID and version only, not its build; skips kind 14, and a replay starts each mod from its defaults |
| E14 | kinds **15** and **17**, preamble and session key **32**, header key **132** | record, preamble, Session, header | dev console commands, the full-console setting, the run's debug flag, a summary of console use (part A); the game's answer to each command: whether it ran, its message, the seed it gave an encounter (a seedless `fight`), the exception it threw (part B, kind 17) | skips the commands (unknown kind): a replay diverges at a run-changing one and the run looks clean. Without part B only: a seedless `fight` in 14 encounters cannot be replayed exactly, and refused commands are inferred |
| E16 | key **9** | run params | the run's start time (the game's `start_time`, which names its run-history file) | ignores it; finds the run-history file by seed and other run params, which can be ambiguous |
| E17 | keys **33**, **34** | every record | attention (screens, hovers, emotes, pings) and offers (card rewards, shops, relics, rewards screens, event options) in the gap before the record | ignores them; reads every record as before |
| E18 | aux **`action_cancelled`** | Aux | an action the game gave an ID and cancelled before it ran | ignores it; a replayer's action IDs run low after the cancellation |
| E19 | run params key **10**, session key **10** | header, preamble, Session | the run's act IDs in order | takes the acts from the run-history file or draws them again; a replay can get other acts |
| E20 | preamble key **36**, header key **122** | preamble, header | the platform the game ran on and its `main_assembly_hash`, which differs between platforms of one release | ignores it; compares game versions by header key 2, as it must anyway |

In every case a reader without the extension still reads the core of the tape correctly. That is the design rule
Cairn followed: **add, never repurpose** (the one change of meaning, E2's aux key 3, makes the value correct where it
was wrong).

---

## E1. Record kind 13: NetMessage

**What.** A network message from another player, recorded when the game hands it to its handlers.

| Key | Type | Content |
|---|---|---|
| 1 | uint | Anchor. |
| 2 | uint | Sender net ID. |
| 3 | text | Message class name, e.g. `RewardSelectedMessage`. |
| 4 | bytes | The message's own `PacketWriter` serialization, without the message bus header (type byte and sender). |
| 5 | uint | The recording build's message type ID. Shifts between builds; readers SHOULD use key 3. |
| 6 | bool | *opt*, present only when `true`: the game held the message until the local player reached the message's location. |
| 7 | text | *opt* The owning mod's manifest ID, on a message type a mod declares (not in `sts2.dll`); `""` when no loaded mod owns it. Absent on the game's own messages. |
| 8 | bool | *opt*, present only when `true`: the game handed the message to its handlers before the run started (released from the lobby's message buffer inside `RunManager.Launch`). Written right after the session's start records. |

**Why.** A tape is recorded on one player's machine, and in co-op the teammates' out-of-combat decisions never pass
through the hooks Spirebird records: they arrive as network messages that target a run location (reward picks and
skips, shop purchases, event options and shared-event votes, rest-site skips, chest openings, Crystal Sphere). Without
them a replayer cannot drive the teammates. Recording the game's own message, rather than inventing a record per
decision, keeps the recorder small and lets a replayer hand the message straight back to the game. **[source]**

**Which messages.** Everything that passes through the game's `RunLocationTargetedMessageBuffer`, except hover
highlights (`Messages.Game.Flavor`) and the six action-queue messages, whose effect is already recorded as Action,
`hook_action`, `action_resumed` and Choice records. The local player's own messages never reach that buffer, so every
kind-13 record is a teammate's. A kind-13 record comes **before** whatever its handlers then record (for example the
teammate's RewardClaim). **[source]**, **[co-op tapes]**: 253 messages, all from teammates, all decode with the
v0.114.0 game's types by name; 17 matched field by field against an independent journal of the same run.

**Mods' messages (keys 7, 8).** A message type a mod declares gets a type ID after the game's
(`MessageTypes.Initialize`) and passes the game's `NetMessageBus.SendMessageToAllHandlers` like any other, but it
reaches the run-location buffer only if it implements `IRunLocationTargetedMessage` and registers there. Downfall's
`PrismaticConfigMessage`, for one, registers on the net service directly. So the recorder also records, from
`SendMessageToAllHandlers`, every message whose type is not in `sts2.dll`, when the bus hands it to handlers then (not
put aside by the bus's own buffering, at least one handler) and no handler of it is a run-location buffer's (those
the first rule records, so nothing is recorded twice). Such a record carries key 7. Messages the bus releases inside
`RunManager.Launch`, before the recording starts, are held and written with key 8. **[source]**, **[tests]**; the
findings and the mods checked are in [`../../design/mod-net-messages.md`](../../design/mod-net-messages.md).

**Seen in a played run** (2026-12-04, [`../../design/e1-mod-net-messages-results.md`](../../design/e1-mod-net-messages-results.md)): a joiner-side tape, and Downfall's `PrismaticConfigMessage` with key 7 on both seats' tapes and key 8 on the host's; Cairn Playback replayed both from both seats clean. **Not yet seen:** a deferred message (key 6). Test vector:
`vectors/cairn-mod-netmessage.spgn` (see `vectors/README.md`). **[inferred]**: a `RewardSelectedMessage` can
arrive before the teammate's reward set exists, so its record can come well before the matching RewardClaim.

**Without it.** A reader skips kind 13 as an unknown kind (core 9.1). A replayer SHOULD treat it as information,
never as an input of the local player. A replayer that has no type for a message with key 7 (the mod is missing or
changed), or nothing that handles it, SHOULD report it and go on: the mod's own state may then differ.

## E2. Owners on teammate decisions

**What.**

| Record | Key | Content |
|---|---|---|
| RewardClaim (8) | 9 | Reward owner's net ID. |
| ShopBuy (9) | 8 | Buyer's net ID. |
| RestOption (10) | 5 | Player's net ID. |
| aux `shop_purchase` | 3 | Now the buyer. Core key 3 is the owner; Spirebird always writes `players[0]` (the host) here, even for a joiner's purchase (core 7.2). |

Cairn also **writes teammates' reward claims** (from the game's `SelectRewardForPlayer`), which Spirebird does not.
Teammates' skips and purchases were already on co-op tapes, without an owner (and purchases labelled as player 0's,
the host's). **[source]**, **[co-op tapes]**

**Why.** In the core format, RewardClaim, ShopBuy and RestOption have no owner, because Spirebird assumes they are
the local player's. In co-op that is false: the game reports teammates' purchases, skips and rest-site options through
the same code paths, so a Spirebird co-op tape mixes them with the local player's and a replayer cannot tell whose
they are. Action and Choice already had owners (core key 3); these keys bring the other decisions in line.
**[co-op tapes]**: every claim, purchase and rest option has an owner that is a player of the run.

**Without it.** The owner reads as absent. A single-player reader is unaffected (the owner is the only player). A
co-op reader without E2 MUST NOT assume every claim is the local player's on a Cairn tape, since Cairn writes
teammates' claims too.

Cairn writes these keys on every tape, single-player included. Records written without them keep Spirebird's key
layout exactly. **[tests]**

## E3. Boundary key 12: per-player state

**What.** A map from player net ID to a state anchor (core 8.1, same layout as boundary key 9, relic IDs at run end).
Written on the same boundaries as key 9 (all but turn start), in multiplayer runs only. Key 9 stays the local
player's anchor, as core 7.2 defines it; the local player's entry in key 12 equals key 9. **[source]**, **[co-op tapes]**

This differs from Spirebird on a joiner's tape: Spirebird writes `players[0]` (the host) in key 9 (core 7.2). Cairn
keeps the local player there because the rest of a tape is the local player's (inputs, choices, reward claims), and
because a reader finds who recorded a Cairn tape as the only key-12 entry equal to key 9. Nothing is lost: the host's
anchor is in key 12. To compare a joiner's Spirebird tape with a Cairn tape of the same run, compare Spirebird's key 9
with Cairn's key 12 entry for the host. `spgn-diff` does this. **[co-op tapes]**

At the start of a run two players of the same character can have identical anchors, so a reader inferring the local
player MUST use a boundary where exactly one key-12 entry equals key 9.

**Why.** Key 9 holds only the local player's HP, gold and deck checksum, so a co-op replay could detect divergence for
one player only. With key 12 every room boundary checks every player.

**Without it.** Ignored (unknown key, core 9.2). Key 9 still works as before.

## E4. Action key 6: game action ID

**What.** The game's `GameAction.Id` (uint) of the action. Absent on auto-play records, which have no game action of
their own. **[source]**

**Why.** `action_resumed` aux records (E5) and the game's own combat replay events refer to actions by this ID. Without
it, a resumed action cannot be matched to the action it resumes.

**Without it.** Ignored.

## E5. Aux `action_resumed`; aux keys 8–10

**What.**

- New aux type `action_resumed`: an action resumed after a player choice (the game's `ActionQueueSet.ActionResumed`).
  Key 3 is the resumed action's owner, key 8 its game action ID.
- On `hook_action`: key 8 = game action ID, key 9 = the hook ID (`GenericHookGameAction.HookId`, absent for other
  unrecordable actions), key 10 = the `GameActionType` name (text).

**Why.** The game's own multiplayer replay drives hook actions by hook ID and resumes by action ID. With these the
action stream matches the game's own replay stream, which a co-op replayer needs to drive every player's combat.

**Without it.** A reader ignores the unknown aux type and keys (core 9.2). A replayer SHOULD classify
`action_resumed` as information.

## E6. In-progress tapes: result 3 and integrity key 8

**What.** A tape of a run that has not ended, so it can be replayed up to the point where the run can be resumed.

- Claims key 1 (result) = **3**, in progress. Floor (7.2) and act (7.4) are those of the resume point; score is 0.
- Integrity key **8** = the **resume anchor**: the anchor of the last room-entry boundary. Absent before the first room
  entry. Because anchors are not unique (core 5.1), a reader finds the resume point as the **last** boundary of type
  room-enter with that anchor. After a resume it is the room entry the game echoes while reloading.
- Records: everything in the journal so far, nothing cut. Records after the resume point are kept as context: a resume
  would undo them, and a replayer MUST NOT replay them. A record that was still being appended is left out, without
  marking the tape incomplete.
- Other integrity values are counted as for final tapes.

**When written.** After every room-entry boundary and on save and quit, off the game thread, written to a `.partial`
file and moved over the old one. Removed when the run's journal is finalized; the final tape takes its place. Off with
the recorder config `write_in_progress_tapes: false`. **[source]**

**Where.** `%APPDATA%\SlayTheSpire2\spgn-recorder\tapes\<journal name>_inprogress.spgn`, for example
`SEED_NECROBINDER_Standard_0_v0_114_0_inprogress.spgn` (seed, character of the first player, game mode, ascension,
game version). The name stays the same for the whole run. This is Cairn's own folder, apart from Spirebird's
`spirebird/outbox`, so Spirebird's uploader never sees an in-progress tape. (The folder still carries the old name.)

**Why.** A save-and-quit run had no tape at all until it ended. Result 3 is a new value rather than "abandoned", because
an abandoned run is over and an in-progress one is not; the resume anchor is what lets a replayer stop at the game's
save point. **[inferred]**: that the game saves on room entry and resumes from there, from its save points and every
resume on the test tapes.

**Without it.** Result 3 is an unknown result (core 9.2): a reader MUST NOT read it as victory, defeat or abandoned.
Integrity key 8 is ignored. A reader that ignores both and replays the whole tape would replay records a resume
undoes, which is why producers SHOULD keep in-progress tapes out of other producers' folders.

**Not yet exercised** in the game: writing and removing the file. Covered by **[tests]**, including real journals.

## E7. Reward type 7: card upgrade

**What.** RewardClaim key 3 = **7**, for the `CardUpgradeReward` added in game v0.113 (reward set index 8). Written once
the deck pick arrives, with the picked deck indices in key 8, like card removal. Skips are written too. **[source]**

**Why.** The core reward types 1–6 predate this reward; mapping it to card removal (5) would be wrong.

**Without it.** An unknown reward type (core 9.2). Cairn Playback does not yet read it either.

## E8. Run params key 7: custom-run flag

**What.** Bool, the game's `RunState.IsCustomGame` (v0.113 and later); on v0.111, `GameMode == Custom`. In header key 5
and preamble key 5. **[source]**

**Why.** From v0.113 the game keeps the custom flag apart from `GameMode` (`None, Standard, Daily, Dread, Blitz`), so the
core run params can no longer say whether a run was custom.

**Without it.** Ignored.

## E9. Each player's own unlocks

**What.** A map from player net ID to the unlocks that player entered the run with: the game's `Player.UnlockState`,
in the shape of its `SerializableUnlockState`.

| Key | Type | Content |
|---|---|---|
| 1 | array of text | Unlocked epoch IDs. |
| 2 | array of text | Seen encounter IDs. |
| 3 | uint | Number of runs. |

Written in preamble key **20** and header key **120** (the header copies the preamble), and in Session (kind 4) key
**20** on every resume, from the resumed save. Every player of the run has an entry, single player included (one
entry). A player whose state could not be read is left out. **[source]**, **[tests]**

**Why.** Card offers use the owning player's own unlocks, and keys 104–106 hold only the run's merged state, which in
co-op is the union of every player's (core 4.5). Without each player's state a co-op replay can offer a player
different cards from the recorded run. Writing the game's own unlocked and seen lists, rather than the locked and
unseen lists of keys 104–105, lets a replayer rebuild each player's state with `UnlockState.FromSerializable`, with no
need for the recording build's full epoch and encounter lists. The unlocks do not change during a run; the Session
copy lets a reader of a resumed journal check that.

**Where the data comes from.** The game fills every player's state from that player's own profile through the lobby
(`StartRunLobbyPlayer.unlockState`), keeps it in the run save (`SerializablePlayer.UnlockState`), and restores it on
resume. Every machine in a co-op run has every player's state, so a joiner's tape carries the same map as the host's.
**[inferred]** from the v0.114.0 game code; not yet seen on a tape.

**Number of runs and seen encounters.** Key 3 is what turns on the game's first-run rules for each player (core 4.5,
"The first run"); a value of 0 marks a first-run tape more exactly than header key 106, which has only the run's
merged count. Key 2 also chooses each act's boss in a standard, non-custom run: the first boss in the act's discovery
order that the run's merged state has not seen (`ActModel.ApplyDiscoveryOrderModifications`). **[decompile]**

**Without it.** Ignored (unknown key, core 9.2). The reader is left with core 4.5's gap.

## E10. Run params key 8: modifier settings

**What.** An array with the same length and order as run params key 4 (the modifier IDs). Entry *i* holds the saved
settings of modifier *i*, or `null` when that modifier has none. Written in header key 5 and preamble key 5, only when
at least one modifier has settings; a run without such a modifier has no key 8, so its run params are unchanged.

Each entry is the game's `SavedProperties` for the modifier (`ModifierModel.ToSerializable().Props`), grouped by
type as the game groups them, each group a map from the property's name (the game's member name, compared exactly)
to its value:

| Key | Type | Content | Run-history `props` field |
|---|---|---|---|
| 1 | map text → int | int properties (enum values included, as the game converts them) | `ints` |
| 2 | map text → bool | bool properties | `bools` |
| 3 | map text → text | string properties | `strings` |
| 4 | map text → array of int | int-array properties | `int_arrays` |
| 5 | map text → text | model-ID properties, as `CATEGORY.ENTRY` (e.g. `"CHARACTER.REGENT"`) | `model_ids` |
| 6 | array of text | *opt*: names of properties that were left out because their type is not in keys 1–5 (the game's card and card-array properties) | `cards`, `card_arrays` |

A group with no properties is left out. An entry is never an empty map: a modifier with no saved properties gets `null`.

Example (a custom run with Sealed Deck and the Regent's cards):

```
5: { 4: ["MODIFIER.SEALED_DECK", "MODIFIER.CHARACTER_CARDS"],
     8: [null, { 5: { "CharacterModel": "CHARACTER.REGENT" } }], ... }
```

**Why.** Key 4 names a modifier but not its settings (core 4.1). In v0.114.0 the custom-run "character cards" modifier
cannot be set up without the character it names, which only the game's run-history file held, so a replay of such a
tape needed that file from the recording computer. **[decompile]**, **[source]**, **[tests]**.

- *An array beside key 4, not a map by modifier ID:* a custom run can hold the same modifier more than once with
  different settings (the game's `CharacterCards.IsEquivalent` compares the character), so position, not ID, says
  which settings belong to which modifier. Key 4 stays exactly as it was.
- *Typed groups, not one map of name to value:* string and model-ID properties are both text in CBOR. Keeping the game's
  own grouping keeps them apart and maps one to one onto the run-history file's `props`, so a reader can fill the
  game's `SavedProperties` (and apply it with `SavedProperties.Fill`) the same way from either source.
- *No card properties:* their value is a whole `SerializableCard`, no v0.114.0 modifier has one, and spelling out a card
  here would make a second card encoding. Key 6 says when one was left out, so a reader knows the settings are
  incomplete instead of guessing.

**Where the data comes from.** `RunState.Modifiers` at run start and on resume (the resumed save restores the settings
through `ModifierModel.FromSerializable`). Every machine in a co-op run has the same modifiers with the same settings
(they travel in the lobby's `SerializableModifier`). **[inferred]** for co-op from the game code.
It includes what a mod adds to `Props` in a postfix on `ToSerializable` (Ultimate Custom Run 1.99.0 adds its slider
values to the game's own modifiers that way); Cairn Recorder before 0.4.1 read `SavedProperties.From` and missed
those. A replayer restores them through `ModifierModel.FromSerializable`, where such a mod reads them back.

**Without it.** Ignored (unknown key, core 9.2). The reader has core 4.1's gap. A reader that knows E10 SHOULD prefer
key 8 to the run-history file, and MAY fall back to that file for tapes without key 8.

## E11. Branched tapes: preamble key 21, header key 121

**What.** A tape that starts with records copied from a replayed tape and goes on with a player's own play, after the
replayer handed the run over (the player took over, or a replay of an in-progress tape reached its resume point).
Preamble key **21** (the header copies it to key **121**) says where the copied records came from:

| Key | Type | Content |
|---|---|---|
| 1 | text | Source file name (no folder). |
| 2 | uint | Source CRC-32C, as stored in its last four bytes; 0 when the source was not an `.spgn` tape. |
| 3 | int | Index of the last source record copied; -1 when none was. |
| 4 | int | Index of the last source record the replayer reported performed. |
| 5 | text | The replayer's reason for the hand-off, e.g. `"the player took over"`. |
| 6 | uint | Branch time, Unix seconds (UTC). |

**Records.** Source records 0 to key 4, copied byte for byte, except that the preamble (record 0) gains key 21 and
trailing records the source itself marks undone (after its last resume point, E6) are left out; key 3 says where
copying stopped. Then the player's own records. **No boundary or session record is written at the hand-off**: the game
reloads nothing, so the copied records stay valid, and a session record would make a reader treat the room so far as
undone. Anchors go on from the highest anchor since the copied records' last session record. A source with no preamble
gets the live run's preamble (marked resumed) and a fault record; a source that is not an `.spgn` tape (a Spire Codex
journal) contributes no records, so the branched tape starts with the live preamble and a fault record and is marked
incomplete. A branch of a branch keeps only the latest source. **[source]**, **[tests]**

**Why.** Before E11, a run a replay handed over was either not recorded or recorded only from the hand-off on, which
no replayer can start. Copying the replayed records makes the branched tape one replayable run from floor 0, and key
21 lets a reader tell it from an ordinary run and find the tape it came from. A replay itself writes nothing: replays
of a saved run share its journal key, and recording one would have finalized the real run's journal as abandoned.

**Not yet seen in the game:** a branched tape. **[inferred]**: that the state at the hand-off is exactly what the copied
records produce, which holds when the replay had not diverged. Taking over in the middle of a room loses the room's
pending context (an open card reward, removal or shop purchase), so a claim completed after the hand-off has no
RewardClaim or ShopBuy record.

**Without it.** A reader sees an ordinary run. That is correct for replaying: the records are one consistent run.

**The game's run after a hand-off.** A replayer drives the run with saving off, and a hand-off does not turn it on,
so the game writes no run save, run history or progress for a branched run (v0.114.0 `RunManager.OnEnded` and
`RunSaveManager` write only when `ShouldSave`) **[decompile]**: a branch cannot overwrite the source run's history
file. The live run's start time is the replayer's own (a new run's set-up time, or "now" in a save Cairn Playback's
engine wrote for seek by simulation), not the source's (**[decompile]**; the engine's `save.rs`). Its run timer would show the replay's wall
time, fast-forward included; Cairn Playback 0.9.43 sets it at the hand-off to the source's play time up to the last
performed record (E12: key 23 summed within segments, less key 25), so the game's timer and score count the original
player's time plus the new player's **[run]** (`sts2-envs` `runtime-handoff`; Cairn Playback `docs/RUN-TIME.md`).
Run params key 9 (E16) of a branched tape is the source run's start time, because the preamble is copied: it names
the source run's history file, which holds the floors before the hand-off **[source]**. A branched tape's own run time,
for a reader, is its E12 segments: the copied ones and the one from the hand-off.

## E12. Decision timing: record keys 22–28

**What.** How long the player took over each decision, and when every record was written. From Cairn Recorder 0.3.0
every record carries the time since the record before it, and every decision of the local player carries how long the
game had been waiting for it.

| Key | Type | On | Content |
|---|---|---|---|
| 22 | uint | the local player's decisions | **Think time**: active ms from the moment the game was last ready for an input to the input. Absent when no ready moment is known yet in the segment. |
| 23 | uint | every record | Ms since the previous record of the segment; on a segment's first record, ms since the segment's clock started. |
| 24 | uint | a segment's first record | When the segment's clock started, Unix ms (UTC), from the recording computer's wall clock. |
| 25 | uint | *opt*, when > 0 | Of the key-23 gap, ms with the game paused (the game's own pause flag, `RunManager.IsPaused`, set by the pause menu). |
| 26 | uint | *opt*, when > 0 | Of the key-23 gap, ms with the game window unfocused and the game not paused. |
| 27 | uint | *opt*, when > 0 | Ms from the input this record stands for to the record (an action queued behind others; a purchase that completes after it started; a teammate's action from its arrival in the local queue). |
| 28 | map | a segment's first record, and the first record after a change | Game speed: 1 = the game's fast-mode setting by name (`Normal`, `Fast`, `Instant`; `PrefsSave.FastMode`), 2 = the engine time scale in thousandths (1000 = normal). |

Keys are added after the record's own keys, in ascending order. The preamble gets keys 23, 24 and 28 only. All times
are whole milliseconds from a monotonic clock (`Stopwatch`), never adjusted for the wall clock. **[source]**, **[tests]**

Example (from the vector `cairn-timing.spgn`): a card play written 4.3 s after the record before it, after 4.2 s of
thought, then a second play clicked 350 ms later while the first still resolved, started 720 ms after the click:

```
{0: 1, 1: 6, 2: 5, 3: 1, 4: h'0107', 5: "NetPlayCardAction", 6: 7, 22: 4200, 23: 4300}
{0: 7, 1: 6, ..., 23: 650}
{0: 1, 1: 7, 2: 5, 3: 1, 4: h'0108', 5: "NetPlayCardAction", 6: 8, 22: 350, 23: 420, 27: 720}
```

### Reading the times

**Segments.** One clock runs per play session. A segment starts with the preamble (a new run), a session record (a
resume) or the first record after a replay's hand-off (E11), and that record carries key 24. Walking the records in
order, a record's time in its segment is the sum of key 23 from the segment's first record to it, and its wall-clock
time is key 24 plus that sum. **A record without key 23 is untimed and ends the segment it is in**; the next record
with key 24 starts a new one. Records with key 23 but no key 24 before them in an unbroken run are untimed too.

That rule covers every mix of producers: a journal started by Cairn 0.2 and resumed by 0.3 (untimed, then a segment
from the session record), the reverse (a segment, then untimed records from the older recorder's session record on),
and a branch of a branch (each hand-off by 0.3 starts its own segment, so earlier seams stay visible even though key
21 keeps only the latest source).

**Decisions.** Which records are the local player's decisions is the reader's own classification (Cairn Playback's
replay script, for example). Key 22 is on: Action records the local player asked for, Choice records of the local
player, their RewardClaim records for gold, relics, potions and special cards and for skips, their ShopBuy records,
and their aux `event_option`, `rest_option` and `crystal_sphere_click`. Records that follow from another decision
carry no key 22: a card reward's RewardClaim (its Choice carries the pick), a card removal or upgrade reward's
RewardClaim, the RestOption record after its aux, the aux `shop_purchase` summary.

### Design

**1. Where the time goes: a delta on every record, think time on decisions.**

- *Every record, not only inputs.* Animations, enemy turns, room transitions and a teammate's play are all time the
  player spent in the run; a reader that wants "how long did floor 12 take" or "how long did the enemy turn last" needs
  times on boundaries and checksums too. Having key 23 everywhere also makes the rule for segments simple: a record
  without it breaks the chain.
- *Deltas, not offsets.* An offset since the segment start grows past 65.5 s within a minute and costs 5 bytes
  (CBOR uint32) for the rest of the session. A delta is usually one or three bytes: 0–23 ms fits the key's own
  byte, under 256 ms two bytes, under 65.5 s three. Deltas also survive copying: a branched tape copies the source's
  records byte for byte (E11), and their deltas still mean what they meant.
- *Always written, even when 0.* Leaving key 23 out for 0 would save two bytes on records written in the same
  millisecond, but a missing key 23 must mean "untimed", or a resume by an older recorder would read as a run of
  zero-length gaps.
- *Keys 22–28, the same on every kind.* No record kind uses 22–28, so one number means the same on every record.
  Keys 22 and 23, the frequent ones, encode in one byte (CBOR keys 0–23); the rare ones (24–28) take two. Spirebird's
  own keys stop at 14, so the low twenties are less likely to collide than the next free numbers would be (see
  open-questions 1).

**2. When a decision was offered: key 22.** Without it, "how long it took" is only the gap since the previous record,
which mixes thinking with animations and with whatever the game recorded in between (checksums, triggered
actions). The recorder keeps a *ready* moment, the last time the game started waiting on the local player, and key
22 is the active time from it to the input. The game becomes ready when:

- any boundary is written (a turn starts, a room is entered, a combat ends and rewards appear, …);
- an action of the local player, or of no player (the game's own), finishes executing (`ActionExecutor.AfterActionExecuted`);
- an action of the local player pauses for their choice (`ActionQueueSet.PauseActionForPlayerChoice`): the choice is offered;
- an overlay screen opens or closes (`NOverlayStack.Push`/`Remove`: rewards, card rewards, card and grid selections);
- the map opens for the next move (`NMapScreen.Open`, not when the player opens it from the top bar);
- the local player makes an input: the next decision's clock starts from there (the player can act again).

So the think time of a card play within a turn is from the later of the previous play and the end of whatever
it triggered, to the click. A play queued while the previous one still resolves has a think time measured from the
previous click, and key 27 says how long it waited in the queue.

The input moment of an action is the player's request (`ActionQueueSynchronizer.RequestEnqueue`), not its execution:
on a co-op client the action reaches the local queue only after the host's echo, so the request is the only moment
the click is seen. A request the game holds during the enemy turn counts from the first request. For other decisions
the input moment is when the game reports the decision (the hooks the recorder already uses); for a purchase it is
the purchase's start, and key 27 covers the rest.

Not ready moments: capstone screens (deck view, card piles, settings), which the player opens to think, and a
teammate's actions finishing, which do not wait on the local player.

*Why a derived number, not "offered" records.* Recording each offer as its own record would add records (and so shift
record indices that replayers report, as in E11) and would need a hook per screen type. Key 22 needs none of that,
and the gap since the previous record (key 23) is still there for readers who define think time differently.

**3. Save and quit, resumes, pauses.**

- *Save and quit and resume*: the time away from the run is between two segments. Key 23 never spans it: the session
  record starts a new segment with its own key 24. A reader that wants the wall-clock gap subtracts the end of the
  last segment from the next one's key 24; the recording computer's clock may have changed in between, so that gap is
  only as good as that clock. Records a resume undoes (core 6.5) keep their times: the time was spent, but their
  decisions do not stand, so per-decision statistics should use the decisions a replay script keeps.
- *Pause menu*: key 25. It follows the game's own pause flag, which the game also uses to stop its run timer in single
  player (`RunManager.IsPaused`). In co-op the pause menu does not stop the game, but it still means the local
  player is not deciding, so it is counted the same way.
- *Window unfocused*: key 26, from the root window's focus signals (`focus_exited`/`focus_entered`), counted only
  while not paused so the two never overlap. Whether the player was thinking (a wiki open in another window) or away is
  not knowable; the key lets a reader choose. The clock assumes the window is focused when a segment starts.
  **[inferred]**: that Godot raises these signals for the operating system's focus changes; not yet seen in a played
  run. A headless game reports no focus changes.
- *Think time leaves both out*: key 22 counts active time only. Key 23 stays wall-clock time, so summing key 23 still
  gives the real length of a segment, and key 23 minus keys 25 and 26 gives its active time.

**4. Co-op.** Times are the recording machine's. A teammate's decisions are timed by when they arrived:

- A teammate's action: its Action record's key 27 is the time since it entered the local queue (`ActionQueueSet.ActionEnqueued`,
  raised when the host enqueues it, or when the host's message reaches a client). No key 22: the recorder cannot see
  when the teammate's screen was ready.
- A teammate's out-of-combat decision: its kind-13 record's time is when the game handed the message to its handlers.
  For a message held until the local player reached its location (E1 key 6), that is the release, not the arrival.
- **Accuracy**: arrival = the teammate's click + their network latency (one way, host relay included for a
  client-to-client message), typically tens of milliseconds, up to a few hundred on a poor connection, plus up to a
  frame. A reader can estimate a teammate's think time from shared ready moments (turn starts, room entries are
  the same events for every player, give or take that latency) to their arrival. A teammate's pauses and focus are
  not visible. The local player's own think time does not depend on the network: their clicks are timed at the
  request, even on a client.
- On a client, the local player's own actions run only after the host's echo, so their key 27 includes the round
  trip.

**5. In-progress tapes (E6) and branched tapes (E11).**

- *E6*: an in-progress tape is the journal so far, so its records carry the same times as the final tape will. The
  records after the resume point keep theirs.
- *E11*: copied records keep their bytes and so their times and segments. The player's own play after the hand-off is
  a new segment: its first record carries key 24 (the hand-off moment's wall clock). No ready moment is known at the
  hand-off, so the first decision after it has no key 22: with Cairn Playback's deferred Take over the hand-off is the
  player's first move itself, and how long they looked before it is not observable.
- *Branched preamble*: E11 re-encodes the preamble to add key 21 and keeps every other key, so the source's first
  segment keeps its key 24.

### Size

Measured on four real single-player tapes of 155–163 KB (about 1,950 records and 800 decision records each, 40–59
minute runs), re-encoded with keys 22–28 using the record gaps and think times of the same runs' Spire Codex
journals: **+6.7 to +8.1 KB, 4.2 % to 5.2 %**. The range is the gap model for records Spire Codex has no row for
(clustered next to the previous timed record, or spread evenly between). By the record counts, key 23 is roughly two thirds of it and key 22 the
rest (estimated, not measured apart); segments, pauses and speed changes are negligible. **[tests]** (a probe, not kept in the suite), not yet
confirmed on a recorded tape.

### Without it

A reader ignores keys 22–28 (unknown keys, core 9.2) and reads every record as before. It has no times except
preamble key 8 and session key 2, in whole seconds. Two tapes of the same run always differ in these keys; a tool
comparing tapes (`spgn-diff`) treats them as expected differences.

**Not yet seen in the game:** a tape recorded with E12. The hooks exist in v0.111.0 and v0.114.0 and the mod builds
for both; the times have been tested only with a simulated clock and on re-encoded real tapes.

---

## E13. Mods: record kinds 14 and 16, preamble keys 30, 31, session and boundary key 30

E13 is "mod builds and mod state" ([`../../design/mod-declared-data.md`](../../design/mod-declared-data.md)). Part A,
the inventory, and part B, the mod-owned parts of the run save (record kind **14**, ModState, and boundary key
**30**, its digest), and part C, the config a mod declares in its manifest (ModState key 4), are built and described
here. Part D (the code contract, key 5) is not built; its key is reserved. Part E, picks on a mod's own screens (record
kind **16**, ModChoice), is built and described below; it was first designed as a separate
experiment, E15 ([`../../design/mod-screen-choices.md`](../../design/mod-screen-choices.md)), and belongs here because
it covers the same question: what mods did that the game's own records miss. Numbers were checked against E12 (keys
22–28, no record kind) and E14 (kinds 15 and 17, key 32, header key 132), which use none of them.

**Mod key block.** On every record kind, keys 30 and 31 belong to E13 (narrowed from 30–39 on 2026-12-05: E14 uses key 32 and E17 keys 33 and 34): preamble and session key 30 is the inventory,
preamble key 31 the unattributed patches, boundary key 30 the mod-state digest. The header holds no copy of keys 30
and 31 (header key 3 already lists each mod's ID and version for tools that only read the header); earlier drafts
named header keys 130 and 131 for copies, which are no longer written.

### Part A: mod builds, preamble keys 30 and 31

**What.** Preamble key **30**: an array in the order of preamble key 4 (the
loaded mods), entry *i* describing mod *i*. Header key 3 is not used for the order, since producers append metadata
entries to it (core 4.0.1).

| Key | Type | Content |
|---|---|---|
| 1 | uint | Source, the game's `ModSource`: 1 = `mods` folder, 2 = Steam Workshop (0 = unknown). |
| 2 | uint | *opt* Workshop item ID (Workshop mods only). |
| 3 | bool | *opt*, present only when `false`: the manifest's `affects_gameplay`. |
| 4 | bytes (16) | *opt* First 16 bytes of SHA-256 of `<id>.dll`, the file the game loaded. Absent when the manifest has no DLL. |
| 5 | bytes (16) | *opt* The same for `<id>.pck`. |
| 6 | uint | *opt* Registered assemblies (`Mod.assemblies`) with no file in the mod's folder, e.g. generated at run time; present when above 0. |
| 7 | `[uint, uint, bytes (8)]` | *opt* Patch summary: methods the mod patches with Harmony, how many of them are outside UI code, digest. Absent when it patches none. |
| 8 | array of bytes (16) | *opt* Hashes of other DLLs loaded from inside the mod's folder, sorted bytewise. |

- **Patch attribution.** Every Harmony patch (`Harmony.GetAllPatchedMethods`, `GetPatchInfo`) belongs to the mod
  whose assembly declares the patch method: one of the mod's registered assemblies, an assembly loaded from a file
  inside the mod's folder, or else the game's `AssemblyInfo.ModForType`. Harmony owner IDs are free-form and are not
  used for mods.
- **Digest.** One line per patch: `<declaring type full name>.<method name>(<parameter type full names joined by
  ",">)` + tab + `prefix`, `postfix`, `transpiler` or `finalizer`. The lines are sorted by ordinal comparison, joined
  with `\n`, encoded as UTF-8; the digest is the first 8 bytes of their SHA-256. A method counts once per mod.
- **UI code** (the second count): methods declared in `MegaCrit.Sts2.Core.Nodes`, `MegaCrit.Sts2.Core.Audio`,
  `MegaCrit.Sts2.Core.Animation`, `MegaCrit.Sts2.Core.Bindings.MegaSpine`, `MegaCrit.Sts2.Core.Localization`,
  `MegaCrit.Nodes`, `Godot` or their sub-namespaces, or in a namespace containing "vfx" (any case). A heuristic.
- **Preamble key 31:** patches whose patch method belongs to no loaded mod, grouped by Harmony
  owner ID and sorted by it: `[[owner, methods, outside UI, digest], …]`. Absent when there are none.
- **Session key 30:** the resumed game's inventory, only when it differs from the preamble's (a mod updated, added or
  removed between sessions). **E11 key 21 key 7:** the live game's inventory on a branched tape, only when it differs
  from the copied preamble's key 30 (a source without key 30 counts as different).
- **Run end:** if a mod's or unattributed owner's patch summary differs from the one at the session's start, the
  recorder writes a Fault record before the run-end boundary naming them (owners as `harmony:<id>`). Like any fault it
  marks the tape incomplete.
- **When:** files are hashed once per game launch, off the game thread, once the game has loaded every mod; patches are
  summarized at run start, resume and branch. No folder paths are written. **[source]**, **[tests]**

**Why.** The version string is whatever the author typed and local builds often keep it, so the hash names the exact
build. ARAM: Mayhem's `<id>.dll` is a loader that loads its real code from a variant DLL in its folder, which key 8
pins. The patch summary says what the code did to the game in this session: the same build patches differently
depending on its config and the other mods present, and the non-UI count is a zero-work signal of which mods change
gameplay, better than the self-declared `affects_gameplay`. Key 31 catches code that patches the game without being a
loaded mod.

**Not yet seen in the game:** a tape with key 30. **[inferred]**: the hashing finishes long before the first run starts
(the recorder waits at most two seconds and hashes what is left itself).

**Without it.** A reader has each mod's ID and version (header key 3) but cannot tell two builds of the same version
apart, nor which mods patch gameplay code.

### Part B: record kind 14, ModState, and boundary key 30

**What.** The parts of the game's run save that mods own, so a replay can give mods back the state they kept in the
run. Kind 14 is Cairn's only on tapes whose header key 6 names cairn-recorder; from any other producer it is an
unknown kind.

| Key | Type | Content |
|---|---|---|
| 1 | uint | Anchor. |
| 2 | uint | Occasion: 1 = run start, 2 = resume, 3 = changes since the state built up from earlier ModState records. |
| 3 | array of save-entry | *opt* The mod-owned parts of the run save. In occasion 3, only what changed (see Occasion 3). |
| 4 | map text → map text → any | *opt*, occasions 1 and 2 only: part C, the declared (and scanned) config values, by mod ID, then by entry (see Part C below). |
| 5 | | *reserved* (part D, code contract). Not written. |
| 6 | array of text | *opt* What was left out, by location only, never by value: `"<pointer>: private name"`, `"<pointer>: local path"`, `"<pointer>: too large (<n> bytes)"`; for part C, `"<mod ID> config <entry>: <reason>"` with the same reasons; and, in occasions 1 and 2, `"<mod ID>: excluded"` for each loaded mod the recorder config `mod_state_exclude` names. |
| 7 | array of removed-member | *opt*, occasion 3 only: what disappeared since the built-up state. `[pointer]` = the whole entry; `[pointer, member]` = one member; `[pointer, "props", name]` = one saved property. |
| 8 | array of text | *opt*, occasions 1 and 2 only, with key 4 or 6: the mod IDs (preamble key 4 order) whose settings were scanned from BaseLib's config registry, so that their key 4 entries are all of their settings, not only the declared ones (see Part C, scanned settings). |

A save-entry is a map: **1** a JSON Pointer (RFC 6901) to the object in the save (`""` for the run), **2** *opt* the
owning mod's manifest ID (only for a mod-added model), **3** the object's mod-owned members, JSON as CBOR by RFC 8949
section 6.2 (text-keyed maps in the save's member order, integers, 64-bit floats for other numbers). A record is
written only when key 3, 4, 6 or 7 is non-empty. Records also carry E12's keys 22–28.

- **Source.** The run save as the game wrote it: after `RunSaveManager.SaveRun` writes `current_run.save`
  (`current_run_mp.save` when hosting co-op) and raises `SaveManager.Saved`, the recorder reads the file back through
  the game's save store. A co-op client writes no run save and records no mod state. Config files are never read.
  **[decompile]**
- **Mod-owned.** The JSON is walked along the game's own type metadata (`JsonSerializationUtility.DefaultResolver`,
  without resolvers that mods add). For each object it keeps (1) every `props` entry of a model (card, relic,
  enchantment, modifier) whose type is not in `sts2.dll` (`ModelDb`, `AssemblyInfo.ModForType`); (2) every `props`
  entry of a game model whose name is not a `[SavedProperty]` member `sts2.dll` declares on the model's type or its
  base types; (3) every JSON member the object's `sts2.dll` type does not declare by `[JsonPropertyName]` or as a
  public property or field without `[JsonIgnore]`. Saved properties are not walked into (a card inside a mod relic's
  props belongs to the relic's entry). **[tests]**
- **Occasion 1:** the first save of a new run that has mod state, declared config (part C) or an excluded loaded
  mod. Not always the first room's save: ARAM: Mayhem adds
  its modifier after the run's first save. An entry `/modifiers/<i>` whose only member is `props` equal to what E10
  wrote for that modifier (run params key 8, same encoding) is left out of this record, not stored twice. The same
  skip applies to occasion 2.
- **Occasion 2:** on a resume, from the save the game loaded, written right after the reload's room-entry boundary.
- **Built-up state.** The state of the last occasion 1 or 2 record, with every later occasion 3 record applied in
  order. Occasions 1 and 2 are complete and stand alone; occasion 3 is not, so a reader that starts mid-tape applies
  the changes from the last occasion 1 or 2 record forward.
- **Occasion 3**, on by default: after any run save, at a room entry or in the middle of a room, whose mod state
  differs from the built-up state. It holds only the difference: in key 3, each save-entry that is new or changed,
  with only its new or changed members, and inside `props` only the new or changed saved properties; in key 7, what
  disappeared. A save that changes nothing writes nothing. There is no size threshold; the size cap and privacy
  rules apply as for any record. Applying the record to the built-up state gives the save's mod state, except what
  key 6 names. Occasion 3 records are how a replay gets back state a mod changes without an input on the tape
  (Auto-Anthonyology's Training Room); some of them repeat what a replay rebuilds by itself (ARAM: Mayhem's act state),
  which a replayer finds already equal. Measurements: [`../../design/mid-room-saves.md`](../../design/mid-room-saves.md)
  (about 4 KB per ARAM: Mayhem run).
- **Branched tapes (E11):** no ModState is written at the hand-off; the copied records keep theirs.
- **Boundary key 30**, room-entry boundaries only: uint32, CRC-32C of one line per save-entry,
  `<pointer>` + tab + the members as compact JSON with the game's escaping (`JavaScriptEncoder.UnsafeRelaxedJsonEscaping`,
  as `JsonSerializationUtility.Options`), sorted by ordinal comparison, joined with `\n`, UTF-8. Present when the game
  saved since the last room entry and that save had mod state; the game saves on the way into each room
  (`RunManager.EnterMapPointInternal`), and on a reload's room entry, which does not save, the resumed save stands in.
  The digest covers the entries after the privacy rules and `mod_state_exclude`, **before** the size cap and the E10
  skip, so a replayer computes it from its own save the same way.
- **Privacy.** A member, object key or saved-property name matching, case ignored and anywhere in the name,
  `token|secret|password|passwd|api_?key|auth|cookie|credential|session_?id|email|steam_?id|user_?name` is dropped (a
  saved property with such a name is dropped whole); a string containing the user's home, AppData or game user-data
  folder is dropped. Both are named in key 6.
- **Size cap.** Each kept member, and each saved property inside `props`, whose CBOR is over 4,096 bytes is left out
  and named in key 6. The cap is per member and per property, not per entry as the design first said, so a modifier
  with many saved properties keeps those that fit (the same rule as E10).
- **Recorder config:** `mod_state` (default on) turns parts B and C off, digest included; `mod_state_exclude` lists
  mod IDs whose entries and declared config are left out (and out of the digest); each such mod that is loaded is
  named in key 6 of the occasion 1 and 2 records as `"<mod ID>: excluded"`, so a reader can tell "not recorded on
  purpose" from "no state", and leaves that mod's entries out of its own digest the same way. A loaded mod whose
  ID is excluded makes those records be written even when nothing else is in them. `mod_state_changes` (default on) set
  to false turns occasion 3 off. A failure while reading mod
  state writes one Fault record and stops mod state for that session; the rest is recorded.

**Seen so far.** On a run save written by v0.114.0 with ARAM: Mayhem 0.10.3 (test environment), the walker finds
exactly one entry, the mod's modifier `/modifiers/1`, and nothing in the game's own data: a 2,852-byte record with
nothing left out. **[tests]** In a running game (2026-12-03, two played runs in that environment, one with a save and
quit and Continue, tape `BC4CTTQ7JP0D`): occasion 1 at the run's first save with mod state, in the Neow room;
occasion 2 right after the reload's room entry, equal to the walker's output on the save the game loaded; boundary key
30 on every later room entry, equal to that save's digest; no faults. The modifier was `/modifiers/0` in these runs.
Occasion 3 (changes only, on by default, since 2026-12-04) is built in Cairn Recorder 0.4.5 and Cairn Playback 0.9.32, and so far seen only in their tests. **[inferred]**: `Saved` runs on the game thread, after the awaited file write.

**Why.** A mod that survives save and quit has already put its state in the run save, so recording the mod-owned parts
of that save needs no work from the mod and no registry of IDs. Reading the file the game wrote, not serializing the
run again, catches what libraries add at write time (RitsuLib's `_ritsulib`). The digest at each room entry lets a
replayer find the first room where mod state went wrong at 5–6 bytes a room, without full records there.

**Without it.** A reader skips kind 14 and ignores boundary key 30; a replay starts each mod from its defaults.

### Part C: declared config, ModState key 4

**What.** Config values that change a run but live in a config file rather than the run save, listed by the mod's
author in the mod's own manifest under one key the game ignores:

```json
{ "id": "Downfall", "version": "0.1.28", "has_dll": true,
  "spgn": { "config": ["PrismaticOption"] } }
```

Each entry is one of:

- **A BaseLib config property name.** The recorder reads `ModConfigRegistry.Get(<mod ID>)`, the public static property
  of that name on the returned config's type, and writes it as BaseLib writes it to its `.cfg` file: the invariant
  string of the property type's `TypeDescriptor` converter (text, for example `"DownfallOnly"`).
- **`mod:<file>#<pointer>`** or **`user:<file>#<pointer>`**: a JSON file in the mod's own folder or under the game's
  user data folder (`OS.GetUserDataDir()`), and an RFC 6901 pointer into it (`#` and the pointer may be left out for
  the whole file). The value is written as JSON in CBOR, as part B's members. A path that is empty, rooted, holds a
  `:` or has a `..` segment is refused.

Key 4 maps each mod ID, in the order of preamble key 4, to a map from each entry, as the manifest spells it and in its
order, to the value. Duplicate entries count once.

- **When:** read once as each play session starts (a new run, or a resume), before the run-start boundary is
  written, and written in the occasion 1 record (the run's first save) and the occasion 2 record (after a resume's
  room entry). Never in occasion 3 or on a branch hand-off. Mods read such values when the run launches (Downfall's
  `PrismaticOption` in a `RunManager.Launch` postfix), so the values at session start are the ones the run uses.
- **Manifest:** the `.json` file in the mod's folder whose `id` is the mod's, `<id>.json` first. Read once per game
  launch. **[decompile]** The game's manifest parser (`ModManifest.ReadFromStream`, `UnmappedMemberHandling = Skip`)
  ignores the `spgn` key; in a running game a mod whose manifest has it loads as before
  ([`../../design/mod-declared-data.md`](../../design/mod-declared-data.md) section 10, prototype 4).
- **Privacy and size:** an entry whose name (or file path and pointer) matches part B's name pattern, or whose value
  has a member of such a name or a string with a local folder, is left out whole; so is a value over 4,096 bytes of
  CBOR. Each is named in key 6 as `"<mod ID> config <entry>: private name"`, `"… local path"` or `"… too large (<n>
  bytes)"`. An entry that cannot be read (no BaseLib, no such property, file or pointer, a refused path) is logged by
  the recorder and not written.
- **Excluded mods** (`mod_state_exclude`) have no key 4 entry; they are named in key 6 instead.
- **No `spgn` key, no change:** a mod without it adds nothing, so a tape of mods none of which declares config is the
  same as before part C, except for the built-in declarations below.
- **Built-in declarations:** a recorder MAY carry declarations of its own for mods whose manifest has no `spgn` key, in
  the same form, so popular mods are covered before their authors add the key. A manifest with an `spgn` key, even an
  empty one, always wins. The tape does not say where a declaration came from; it holds only the values. Cairn
  Recorder 0.4.4 carries them in `src/CairnRecorder/ModDeclarations.json` (Downfall: `PrismaticOption`), together with
  the other changes it asks of each mod's author; its `docs/MOD-AUTHORS.md` is the guide for mod authors.
- **Scanned settings (key 8):** a recorder MAY also list, for each loaded mod, every setting the mod registers with
  BaseLib's config registry, without any declaration. These are the public static properties BaseLib saves to the
  mod's `.cfg` file: the config's own `ConfigProperties` list, or, when it has none, its public static read-write
  properties without `[ConfigIgnore]`, in declaration order. Each one is a bare entry in key 4, read and written exactly
  as a declared BaseLib entry. They come after the mod's declared entries, and a name already declared counts once.
  The rules are these:
  - A mod whose manifest says `"affects_gameplay": false` is not scanned. That leaves out BaseLib's own config.
  - Privacy, size and key 6 apply unchanged.
  - Key 8 names the mods whose settings were scanned. A reader learns from it that a mod's key 4 map is complete,
    against a declared subset.
  - The registry is found by reflection only (`BaseLib.Config.ModConfigRegistry.Get(string)`). With BaseLib absent,
    or a version without that method, nothing is scanned and nothing fails.
  - **Built:** Cairn Recorder 0.5.7, on by default, with the recorder config `config_scan: false` to turn it off.
    Design and survey: cairn-recorder `docs/BASELIB-SETTINGS-SCAN.md`.

**Why.** A config value that is read live and never saved into the run (Downfall's `PrismaticOption` filters which
characters' cards some effects offer) is invisible to part B, and changes the run. Config files hold tokens, names
and paths, so nothing is read unless the author lists it, and listing it in the manifest needs no code and no
reference to Cairn. Scanned settings exist for the settings nobody declared. Tape `D666EULNXUTP` (Act Toggler 2's act
weights live in its BaseLib config) replayed only in an environment with the recording player's `ActToggler2.cfg`.
Many mods keep their settings in BaseLib's registry, so a scan covers them all with no work from their authors. Its
values are only what BaseLib already writes to the user's config files, after part C's privacy rules. Whole configs
are a few hundred bytes each.

**Replaying.** A replayer applies the first key 4 it finds before the run starts, in memory only: a BaseLib property
is set from the recorded string through the same converter. It puts the player's own values back when the replay
ends and before the game quits, ahead of BaseLib's quit-time config save (`NGameQuitModConfigSavePatch`), so the
replayed values never reach the player's file. A file value is compared with the live file and reported, never
written. Key 4 holds the recording player's config: a replayer that shows a co-op run from another player's seat
does not apply it to the local game, whose player is then that teammate (their own config is not on the tape), and
says so. Scanned entries are applied the same way.
- **When they cannot be applied:** BaseLib is not loaded, or the mod's config has no such property (another
  version). The replayer warns once with the count of values it could not apply, and does not refuse.
- **When applied values differ from the player's:** it says so per mod.
- **Settings a mod reads only at launch:** setting such a value in memory may not change the replay, and a replayer
  cannot tell which ones they are.

**Seen in the game** (2026-12-04, v0.114.0, Downfall 0.1.28 with `"spgn": {"config": ["PrismaticOption"]}` added to
its manifest in the test environment, the part C code of Recorder 0.4.3 and Playback 0.9.29, built before their version labels were settled): a played run (tape `R0JWRL121DGQ`, to floor 5,
then save and quit) has key 4 `{"Downfall": {"PrismaticOption": "DownfallOnly"}}` in its occasion 1 record, next to
part B's entries. Replayed headless in a second environment whose config says `All`: the value was applied before
the run, the check was clean (33/33 steps, 5 of 5 digests equal), the player's `All` was put back at the end of the
tape, and the config file still said `All` afterwards. Not yet seen: the quit-time ordering against BaseLib's save
(here the value was already put back when the tape ended), a resume record with key 4, and file entries.

**Without it.** A reader skips key 4; a replay uses the player's own config, and a run that depended on a declared
value may diverge.

### Part E: record kind 16, ModChoice

**Built:** Cairn Recorder 0.5.2 writes it; Cairn Playback 0.9.48 answers it (0.9.51 for the order and resume rules below). **[source]** Neither knows any mod by name:
the screen is found through `NOverlayStack.Push` and a reflection scan for `TaskCompletionSource<>` fields, and replay
completes the same task. **[game]** headless (game v0.114.0): Downfall replays clean (83/83 steps), its screens still
covered by Choice records. An ARAM: Mayhem tape recorded before Recorder 0.5.2 (one rune pick, with rerolls) replays
past the pick to its end, but its mod-state digest and later checksums differ: the mod keeps the screen's history
(rerolls, options shown, enemy hexes) in saved properties and saves the run right after the pick **[source]**, and that
tape has no ModState change records (part B, occasion 3). **[run]** Two ARAM: Mayhem runs played with Recorder 0.5.2 (with
the Extra Expansion Pack) replay clean with Playback 0.9.51: every checksum (260) and mod-state digest (19) matches, through
a pick after three rerolls, a pick on a screen a shop relic opens, and a pick made just before a save and exit.

**Order and resumes.** A pick is written when the screen's task completes, which can be before the record of the input
that opened the screen (a shop purchase). A replayer that finds no such screen waiting holds the pick and answers the
screen when a later input opens it; if the tape has no input left, or the next is a map vote, it leaves the room for the
map. A mod may save the run itself right after the pick: the ModState change record (part B, occasion 3) that follows
marks that save, so a save and exit after it does not undo the pick. **Not yet seen:** Auto-Anthonyology (its Card Tinkering has no task, so part E does not cover it **[source]**).

**What.** The result of a screen a mod shows itself, when the pick never reaches the game's
`PlayerChoiceSynchronizer` and so never becomes a Choice record (kind 2): ARAM: Mayhem's rune picks in single player,
Auto-Anthonyology's Card Tinkering. Kind 16 is Cairn's only on tapes whose header key 6 names cairn-recorder; from any
other producer it is an unknown kind.

| Key | Type | Content |
|---|---|---|
| 1 | uint | Anchor. |
| 2 | net ID | Owner: the player who made the pick. |
| 5 | text | Full type name of the screen. |
| 6 | text | *opt* Name of the screen's `TaskCompletionSource` field that was completed. Present only when the screen has more than one such field. |
| 8 | map | *opt* Result, below. Absent unless the outcome is "completed". |
| 9 | run-rng | *opt* Run RNG counters after the pick (core 8.2 shape), only the streams that moved while the screen was open. |
| 10 | uint | *opt* Outcome: absent = completed, 1 = cancelled, 2 = faulted, 3 = no task found. |
| 11 | player-rng | *opt* Player RNG counters after the pick (core 8.2 shape), only the streams that moved. |

Records also carry E12's keys 22–28. Keys 3, 4 and 7 are not used: the mod is the screen type's assembly (matched to
the inventory), the call site is diagnostic only, and the order of picks is the order of the records. A recorder MAY
write the call site (`Namespace.Type.Method` of the first mod frame) as key 4 when a debug option asks for it.

**Result (key 8)**, a map. Key 1 is the value type; key 2 the value:

| Value type | Meaning | Key 2 |
|---|---|---|
| 0 | none or empty list | absent |
| 1 | models by ID (relics, potions, powers, canonical cards) | array of ModelId text |
| 2 | deck cards | array of indexes into the owner's deck, in its order before the pick |
| 3 | combat cards | array of `[pile type, index]` |
| 4 | int | int |
| 5 | bool | bool |
| 6 | text | text |
| 7 | list of int | array of int |
| 99 | unsupported | the result type's full name; key 3: its `ToString()` |

A `CardModel` in a result is looked up in the owner's deck, then the combat piles; a card in neither is canonical (value
type 1).

- **When.** When the screen's task completes, from a postfix on `NOverlayStack.Push` that watches every
  `TaskCompletionSource<>` field of the pushed screen. The screen must belong to a mod: the call site's first mod frame
  maps to a loaded mod (part A's attribution rule).
- **Not written when a Choice covers it.** If a Choice record (kind 2) from the same owner is written while the screen
  is open (the mod syncs the pick itself, as Downfall does, or ARAM: Mayhem in co-op), no ModChoice is written for that
  screen. A replayer that finds both for one screen uses the Choice.
- **Replay.** Wait for a screen of the type in key 5 on the overlay stack, then complete its task (the field in key 6,
  or its only one) with the result. **[prototype]** (`design/mod-screen-choices.md` §7): completing ARAM: Mayhem's
  rune screen this way makes the mod apply the pick and close the screen.

**Why.** The pick is an input: a replay cannot continue past the screen without it. A Choice record's payload is the
game's own network encoding, which nothing on a mod's screen produces, and an Aux record's slots are untyped
information, not input.

**Without it.** A reader skips kind 16; a replay of such a run stops at the first mod screen whose pick it does not
have.

### Replaying a modded run without the mods

A replayer that models the base game only (a simulator, not the game with the same mods loaded) decides from the
tape alone whether mods changed the run, and refuses the tape when they may have. It names no mod; it reads:

- **The build inventory** (part A). A loaded mod whose preamble key 30 entry has no key 3, that is, whose manifest
  does not declare `affects_gameplay: false`, may have changed the run; so may one in a resumed session's inventory
  (session key 30). Mods that declare `false` (libraries, stats and recording tools, the recorder and replayer
  themselves) do not count. The patch summary's non-UI count is not used: libraries patch gameplay code without
  changing a run by themselves.
- **Mod records.** Any record of kind 16 (ModChoice): a mod showed its own screen, and its picks can move the run's
  RNG. A record of kind 14 (ModState) refuses the tape only when there is no key 30 to say what its mods did. With
  key 30 and no mod affecting gameplay (in the preamble or a resumed session), the state belongs to mods that declare
  `affects_gameplay: false`, which never block a replay (`design/mod-declared-data.md` 7.1): a library's own saved
  properties, for example.

A tape without key 30 (another producer, or Cairn Recorder before 0.4.0) lists its mods by ID only (header key 3),
which says nothing about what they did; such a tape is not refused on that ground, and a mod that changed the run
shows as a divergence. `affects_gameplay` is the mod author's claim: a mod that declares `false` and still changes
the run is caught only by its mod choice records or as a divergence.

**Where.** Cairn's simulator, `cairn-sim` (Spire Mentor fork), applies this in its tape check and in seek by
simulation, reporting "modded run (N mods affect gameplay: …)"; Cairn Playback then fast-forwards in the game.
Measured 2026-12-06: none of the 126 tapes of the simulator's golden set is refused (none has key 30 or mod records);
of 594 test-environment tapes, 23 are, each with a mod that does not declare `affects_gameplay: false`.

## E14. Dev console commands: record kinds 15 and 17, preamble and session key 32, header key 132

E14 is unrelated to mods and uses none of E13's numbers (kinds 14 and 16, keys 30 and 31).

E14 has two parts. Part A, everything below up to part B, records the commands (kind 15) and the console settings
(preamble, session and header keys); Cairn Recorder 0.4.0. Part B records the game's answer to each command (kind
17), including the seed a seedless `fight` rolled; Cairn Recorder 0.5.9. A tape can have part A without part B.

**What.** Each command the game's dev console runs becomes one record, written before the command's effects, so a
replayer can run it at the same point. The preamble and each session record say whether the full console was on and
whether the run was already marked as having used a debug command; the header sums up the whole tape, so a tool can
label a run without reading its body. **[source]** Cairn Recorder 0.4.0, branch `claude/console-commands`. That branch starts from 0.2.2, without E12 (0.3.0, a separate branch); the two touch different keys and merge in either order.

**Why.** A run where someone typed `gold 999` or `relic …` either diverges on replay or, read without the command,
looks like a clean run. Before E14 nothing on a Cairn tape showed it.

### How the game runs a command (v0.114.0, from the decompile)

- The private `DevConsole.ProcessCommand(Player, string cmdName, string[] args)` runs every command. It drops blank
  arguments, matches the name case-insensitively, answers `help` itself, and runs the command's `Process`. Two public
  paths reach it: a typed line (`ProcessCommand(string)`, split on spaces, the player is the local one) and a line
  received for a player (`ProcessNetCommand(Player, string)`). `clear` and `exit` are handled by the console window
  and never reach it.
- Each command has `IsNetworked` and `DebugOnly`. In a real multiplayer run a typed command with `IsNetworked` is not
  run at once: the game enqueues a `ConsoleCmdGameAction(player, line, inCombat)` (net form
  `NetConsoleCmdGameAction {cmd, inCombat}`), which every peer runs through the action queue by calling
  `ProcessNetCommand` for the issuing player. In single player, and for commands without `IsNetworked`, the command
  runs at once, on the typing player's machine only.
- **Which commands change the run:** exactly those with `IsNetworked` (act, afflict, ancient, block, card, damage, die,
  draw, enchant, energy, event, fight, godmode, gold, heal, kill, potion, power, relic, remove_card, room, stars,
  travel, upgrade, win). The rest act on the machine, not the run: the profile (`unlock`, `achievement`,
  `unsee-popup`), Steam (`cloud` deletes cloud saves, `leaderboard` uploads scores), settings (`instant`) and the UI or
  logs.
- **RNG.** Read in the command files only: `act` generates its rooms from `Rng.UpFront`, a run stream that replaying
  the command through the game reproduces; `fight` without a seed argument seeds its encounter from
  `Rng.CreateChaoticSeed()`, which cannot be reproduced; part B records it. **[inferred]** Commands that add cards, relics, potions or
  powers may use run RNG through the hooks those items trigger, as the same items do in normal play.
- **What enables the commands.** Only `cloud`, `getlogs`, `log` and `open` are not `DebugOnly`. The others are
  available when the game runs modded (`ModManager.IsRunningModded()`), on a development branch, or with the setting
  `SettingsSave.FullConsole`. A Cairn tape is always recorded with a mod loaded, so every command was available
  whatever key 32.1 says; the setting records what the player chose.
- **The game's own flag.** Running a `DebugOnly` command calls `RunState.ExtraFields.MarkDebugToolUsed()`. The flag
  (`UsedDebugCommand`) is kept in the run save, so it survives a save and quit.

### Record kind 15: ConsoleCommand

| Key | Type | Meaning |
|---|---|---|
| 2 | tstr | The command name as typed. |
| 3 | array of tstr | The arguments, blanks removed, as the command receives them. Absent when there are none. |
| 4 | uint | The issuing player's net ID. Absent when the game passed no player. |
| 5 | uint | The game action ID (E4) of the `ConsoleCmdGameAction` that ran the command. Co-op only; absent when the command ran directly. |
| 6 | bool | The command's `IsNetworked`. **True means the command changes the run.** |
| 7 | bool | The command's `DebugOnly`. |

Keys 6 and 7 are both absent when the game has no command of that name (a typo, or `help`): such a record changed
nothing. The record's anchor is the next anchor, like any input. In co-op the action record (kind 1) of the
`ConsoleCmdGameAction` comes first, when the action starts; the command record follows when the action runs the
command, with key 5 naming it; every peer's tape gets both, whoever typed the command. **[source]**

**Replaying.** Joining the name and arguments with single spaces gives back a line that the game splits into the same
command and arguments. A replayer:

- MUST run a record with key 6 true and no key 5 at its place in the record order, once the game has finished the
  actions of the records before it (the console runs a command at once, outside the action queue), for the player in key 4, through
  the game's own console path (`ProcessNetCommand(Player, line)` in v0.114.0), and wait for the command's task;
- MUST NOT run a record with key 5: its action record is the input, and running both would apply the command twice;
- MUST NOT run a record with key 6 false or absent: those commands act on the replaying machine (they could unlock its
  profile, upload scores or delete its cloud saves) and do not change the run;
- SHOULD show every record to the viewer, run or not.

**Refused commands.** The record keeps no outcome; part B (kind 17) adds it, and where a tape has it a replayer follows part B instead. The game refuses some commands while recording too, and the run
goes on: a card ID that does not exist (`card THE_HUNT+`: "Card 'THE_HUNT+' not found"), a pile the command does not
support (`remove_card HEADBUTT discard`: "Unsupported pile."), or a command that throws (`card SURVIVOR` out of combat threw a
`NullReferenceException` in the game's `CardConsoleCmd.Process`). A replayer SHOULD therefore take a command the game
refuses, or that throws or whose task fails, as having done the same when it was recorded: note it and go on. The
game refuses before it acts and a command that throws does the same part of its work both times, so the state
checksums still catch a command that worked when recorded and not in the replay; the replayer SHOULD name the refused
command in a divergence that follows it before the next boundary passes. **[source]** Cairn Playback 0.9.98;
**[tests]**; seen on a played custom run (2026-12-08, L865GRZWSP5A, 546 steps, 201 commands: 5 refused, 4 of them refusals and 1 a throw, and the replay went on past all 5 with no state checksum differing).

A record between a room's entry and a later save and quit is undone by the reload like any other input (core 6.5, Session).

### Preamble key 32, session key 32

A map: key 1 = `SettingsSave.FullConsole` (bool), key 2 = the run's `ExtraFields.UsedDebugCommand` (bool). Either is
absent when the recorder could not read it; the key is absent when neither could be read. The session record's key 2
shows a flag set in a session nobody recorded. **[source]**

### Header key 132

A map, written by recorders that write preamble key 32 or saw a command: key 1 = preamble key 32.1; key 2 = the debug
flag, true when preamble key 32.2 or any session key 32.2 is true or any kind-15 record has key 7 true; key 3 = the
number of kind-15 records; key 4 = how many of them have key 6 true. All four are computed from the records, so a
tape finalized from a journal after a crash has the same header. **[source]** **[tests]**

**A tape used the console when key 132.3 > 0 or key 132.2 is true. The console changed the run when key 132.4 > 0**,
or when key 132.2 is true for a command the tape did not record. A tape without key 132 comes from a recorder before
E14 and says nothing either way.

### Size

A command record is 30–40 bytes (most of it the 8-byte net ID and the anchor; E12 keys add a few more). Preamble key
32 and header key 132 add about 12 bytes to every tape. A run without console use pays only those. **[source]**
(counted from the encoding, not measured on a played run).

### Without it

A reader skips kind 15 as an unknown kind (core 9.1) and ignores preamble, session and header keys 32 and 132 (core
9.2). It reads the rest of the run, but a replay of a tape with run-changing commands diverges at the first one, and
the tape reads as a clean run.

### Test vector

`vectors/cairn-console.spgn`: single player, Cairn 0.4.0. Preamble key 32 = {1: false, 2: false}. In an event room on
floor 1: `gold 99` (keys 6 and 7 true), `unlock all` (6 false, 7 true), `log Generic Debug` (both false), `gld 5`
(no keys 6 and 7). The room exit's state anchor has 198 gold, 99 more than at the room entry. Header key 132 =
{1: false, 2: true, 3: 4, 4: 1}. A conforming reader MUST read 9 records with a valid CRC, find exactly one command
to run (record 4, `gold 99`, player 1), and label the tape as having used the console.

**Seen in the game** (2026-12-03, v0.114.0, Cairn Recorder 0.4.0, single player, seed SAVFMT3ADC5Z, a defeat on floor 7): 11
commands typed in a played run (gold, relic, potion, log, a typo, card to hand, energy, draw, card to deck, heal, gold)
were all recorded with the keys above; header key 132 = {1: false, 2: true, 3: 11, 4: 9}. Cairn Playback 0.9.18 replayed
the tape headless with no divergence (70/70 steps, every boundary and state checksum), running the 9 run-changing
commands and showing the other 2. A first try that ran `draw 1` without waiting for the previous card play to finish
diverged at that play's state checksum, hence the waiting rule above. **Not yet seen:** a co-op command record (key 5).

### Part B: command results, record kind 17

**What.** After each dev console command (part A), what the game answered: whether it ran the command, its message, the
RNG seed it gave an encounter, and the exception when the command threw. One kind-17 record follows each kind-15
record. Cairn Recorder 0.5.9. **[source]**, **[tests]**; **not yet seen in a played run.**

**Why.** A kind-15 record says what was typed, not what the game did. Two things a replayer needs are only in the game's
answer:

- **The seed of `fight <id>` without a seed.** The command gives the encounter a seed from
  `Rng.CreateChaoticSeed()`, which reads the operating system's cryptographic random source
  (`RandomNumberGenerator.GetBytes(8)`, v0.114.0). No game state predicts it, so a replayer cannot work it out from
  the run, however faithfully it replays. The game shows it only in its answer ("Jumped to encounter: 'X' (rng seed N)").
  It is the only run-changing command that draws randomness outside the run's own RNG streams (checked in every
  `DevConsole.ConsoleCommands/*ConsoleCmd.cs` of v0.114.0: `act` uses `Rng.UpFront`; `leaderboard` also uses
  `Rng.Chaotic` but does not change the run).
- **Refused commands.** Without the answer a replayer cannot tell a command the game refused (a bad ID, a full hand,
  a command out of combat) from one that ran. It has to re-derive the game's refusal rules, and part A tells it to take
  every refusal in the replay as a refusal in the recording.

#### How the seed is used (v0.114.0, from the decompile)

A normal fight seeds its encounter's RNG from the run: `Seed + TotalFloor + GetDeterministicHashCode(Id.Entry)`
(`EncounterModel.GenerateMonstersWithSlots`). `fight` sets the RNG first (`DebugRandomizeRng`, or `DebugSetRng` with a
seed argument), so the run's seed is not used. Only 14 of the 91 encounters draw from that RNG when they build their
monsters (`GenerateMonsters`): BOWLBUGS_NORMAL, BOWLBUGS_WEAK, CORPSE_SLUGS_NORMAL, CORPSE_SLUGS_WEAK,
DECIMILLIPEDE_ELITE, FLYCONID_NORMAL, PUNCH_OFF_EVENT_ENCOUNTER, RUBY_RAIDERS_NORMAL, SCROLLS_OF_BITING_NORMAL,
SCROLLS_OF_BITING_WEAK, SLIMES_NORMAL, SLIMES_WEAK, SLITHERING_STRANGLER_NORMAL and TWO_TAILED_RATS_NORMAL (which
monsters, a starting move, starting HP). In the others the RNG picks only the combat's background. So a seedless
`fight` on a tape without part B replays exactly when its encounter is not one of the 14, and any seed does.
**[decompile]**

#### Record kind 17: ConsoleResult

| Key | Type | Meaning |
|---|---|---|
| 2 | bool | The command's `CmdResult.success`: false when the game refused it. Absent when the command threw. |
| 3 | tstr | The command's `CmdResult.msg`, trimmed, at most 200 characters (a longer message is cut). Absent when empty. |
| 4 | uint | The seed the command gave an encounter's RNG (`EncounterModel.DebugRandomizeRng`'s result or `DebugSetRng`'s argument), the last one when it gave several. Absent when it gave none. In v0.114.0 only `fight` does. |
| 5 | tstr | The full type name of the exception, when the command threw (key 2 is then absent). |

The record answers the nearest kind-15 record before it. The recorder writes it when the game's
`DevConsole.ProcessCommand(Player, string, string[])` returns or throws, so records of the command's own effects can
come between the two (a `fight` leaves the room and enters the fight). A command with a task (`fight`, `room`, `event`,
`act`, …) has done the part before its first wait; the record says nothing of how the task ends. Its anchor is the
next anchor, like the command record's. In co-op every peer's tape gets one, after the command record; in a co-op run a
seedless `fight` rolls its seed on each machine. **[source]**

A tape from a recorder with part B has one kind-17 record after each kind-15 record. A kind-15 record with no
kind-17 record after it (before the next kind-15 record) has no recorded result: the tape is older, or the recorder
could not write it.

**Replaying.** A replayer that runs a command (part A):

- SHOULD give the encounter the seed in key 4 when there is one, in place of the one the game would roll. Cairn
  Playback runs the command through the game's console as before and, while it runs, makes `DebugRandomizeRng` set the
  recorded seed and return it;
- SHOULD take a refusal in the replay as matching when key 2 is false or key 5 is present, and report a divergence at
  the command when the game refuses or throws in the replay and key 2 is true, or runs it when key 2 is false;
- falls back to part A's rule (a refusal in the replay is taken as one in the recording) when there is no kind-17 record.

A simulator SHOULD take a command with key 2 false as having done nothing; with key 5 present the command did the part
of its work before the throw.

#### Size

About 15 bytes plus the message: `gold 99` answers "Gold added: 99"-like messages of 20–60 bytes; a `fight` result
with its seed is about 70 bytes. A tape without console use pays nothing. **[source]** (counted from the encoding).

#### Without it

A reader skips kind 17 as an unknown kind (core 9.1). The tape reads as a part-A-only tape: a seedless `fight` in one of the
14 encounters above cannot be replayed exactly, and refusals are inferred.

#### Test vector

`vectors/cairn-console-result.spgn`: single player, Cairn 0.5.9. In the floor-1 event room: `card SURVIVOR`, which
threw (kind 17 {5: "System.NullReferenceException"}); `card THE_HUNT+`, refused ({2: false, 3: "Card 'THE_HUNT+' not
found"}); `fight SLIMES_WEAK`, followed by the room exit, then its result ({2: true, 3: "Jumped to encounter:
'SLIMES_WEAK' (rng seed 12345678901234567890)", 4: 12345678901234567890}), then the floor-2 room entry; in the fight,
`energy 3` ({2: true, 3: "Added '3' energy."}). Header key 132 = {1: false, 2: true, 3: 4, 4: 4}. A conforming reader
MUST read 14 records with a valid CRC, pair each kind-17 record with the kind-15 record before it, read the `fight`
seed as 12345678901234567890 (above 2^63: an unsigned integer), and take `card SURVIVOR` and `card THE_HUNT+` as
refused in the recording and the other two as run.


---

## E16. Run params key 9: run start time

(No E15: that number was the draft of mod-screen choices, which became E13 part E, record kind 16. It is not reused.)

**What.** Uint, Unix seconds: the run's start time as the game keeps it (`RunManager._startTime`), the value the run
save and the run-history file write as `start_time`. The game names the history file of a finished run
`saves/history/<start_time>.run`. In header key 5 and preamble key 5; left out when the producer cannot read it. A
reader ignores it on tapes from other producers. **[decompile]** of v0.111.0 and v0.114.0, **[tests]**.

**Where the data comes from.** `RunManager.InitializeShared` sets the field before `RunStarted`, which starts the
recording: to the current time for a new run, and to the save's `start_time` for a continued save (single player, a
co-op host, and a co-op client, which loads the host's save from the lobby). So a tape recorded from a continued save
carries the original run's start time, not the time of the resume. `RunHistoryUtilities` copies the save's
`StartTime` into the history, and `RunHistorySaveManager` names the file from it. **[decompile]**; a played resume
has not been recorded with it yet (**[inferred]** for that path).

**Why.** A tape recorded from a continued save starts at a later floor. A replayer that simulates the earlier floors
(Cairn Playback's seek by simulation) needs the run's history file. Before E16 it could only match by seed, build,
ascension and characters, and pick among several matches by time, which can choose the wrong run when one seed was
played more than once.

**Cost.** The key byte and a 5-byte uint: 6 bytes in the preamble and 6 in the header, 12 per tape.

**Replays and branches.** The start time of a run a replayer drives is not the tape's key 9: a replay is a new run
(start time at its set-up) or starts from a save the replayer chose. On a branched tape (E11) key 9 stays the source
run's, copied with the preamble. Neither collides with the source's history file: a replay, and a run it hands over,
saves nothing (E11) **[decompile]**.

**Without it.** Ignored (unknown key, core 9.2). A reader that knows E16 SHOULD pick the history file whose
`start_time` equals key 9 (normally the file `<key 9>.run`), and MAY fall back to matching by run params for tapes
without key 9 or when no file has that start time.

## E17. Attention and offers: record keys 33 and 34

**What.** What the players looked at and signalled (key 33), and what the game offered the recording player (key 34),
between one record and the next. Neither changes the run. Cairn Recorder 0.5.1. **[source]**, **[tests]**; **not
yet seen in a played run.** The design, the hooks and the size estimates are in
[`../../design/more-data.md`](../../design/more-data.md).

Both keys **ride on the next record written**, of any kind, and describe the gap before it: they add no records, so
record indices, anchors and E12's record times stay what they would be without them. A record carries key 33 only
when something ended in the gap, key 34 only when something was offered. Key 33 was once proposed for kind 14 (E15) and
for E13's patch map; both were dropped before any tape used it, and E17 takes it.

### Key 33: attention

An array of entries, each an array `[type, ago, ...]`. `ago` is the ms from the start of the entry's event to the
record that carries it, on E12's clock: the event started at the record's segment time (E12) minus `ago`, which can
be before the previous record. A **slot** is the player's position in the run's player list (the order of the
boundaries' player maps, core 7, E3); null, or left out at the end of the entry, means the recording player.

| Type | Entry | What |
|---|---|---|
| 0 | `[0, 0, n]` | Overflow: n more entries ended in the gap than one record keeps (64). |
| 1 | `[1, ago, duration, slot, screen, detail?]` | A screen open for `duration` ms. |
| 2 | `[2, ago, duration, slot, kind, what]` | A hover of at least the recorder's threshold (250 ms by default). Kind 1 card, 2 relic, 3 potion (`what` = model); 4 rest-site option (`what` = its index in the room entry's key 11). |
| 3 | `[3, ago, slot, reaction, x, y]` | An emote from the reaction wheel, at the game's normalized screen position × 1000. |
| 4 | `[4, ago, slot]` | An end-turn ping. |
| 5 | `[5, ago, slot, col, row]` | A map ping on node (col, row). |

**Screens** (the game's `NetScreenType`, numbered in v0.114.0's order): 1 Room, 2 Map, 3 Settings, 4 Compendium, 5
DeckView, 6 CardPile, 7 SimpleCardsView, 8 CardSelection, 9 GameOver, 10 PauseMenu, 11 Rewards, 12 Feedback, 13
SharedRelicPicking, 14 RemotePlayerExpandedState (a teammate's deck, relics and potions); Cairn's own: 20 InspectCard,
21 InspectRelic. Detail: on 6 the pile (the game's `PileType`: 1 Draw, 2 Hand, 3 Discard, 4 Exhaust, 5 Play, 6 Deck);
on 14 the slot of the player viewed; on 20 and 21 the model.

- *The recording player's screens* come from the screens the game opens: capstones (`NCapstoneContainer.Open`/`Close`:
  deck, piles, settings, a teammate's state), the inspect screens, and the map (`NMapScreen.Open`/`Close`, whether
  opened to travel or from the top bar). One is open at a time: an inspect screen, else a capstone, else the map.
- *A teammate's screen* is the one their game sends with their cursor (`PeerInputMessage.screenType`), on every change.
  It names overlays too (rewards, card selection), not which pile. `Room` and `None` close it.
- **Reactions** (the game's `ReactionType`): 1 Exclamation, 2 Skull, 3 ThumbDown, 4 SadSlime, 5 QuestionMark, 6
  Heart, 7 ThumbUp, 8 HappyCultist.
- A game name these tables lack (a later build) is written as text in place of the number.

### Key 34: offers

An array of entries, each `[type, ...]`, for the recording player's own screens. A **model** is its entry net ID,
resolved against the tape's own net-ID table (core 6.2, section `ENTRIES`), or the entry name as text when the table
lacks it. A **card** is a model, or `[model, upgrades]` when upgraded.

| Type | Entry | Shown by |
|---|---|---|
| 1 | `[1, card...]` | A card reward (`NCardRewardSelectionScreen.ShowScreen`), after relics changed it. |
| 2 | `[2, canSkip, card...]` | A choose-a-card screen: Discover and the like, in or out of combat. |
| 3 | `[3, relic...]` | A choose-a-relic screen. |
| 4 | `[4, relic...]` | A treasure chest's relics (`TreasureRoomRelicSynchronizer.CurrentRelics`). |
| 5 | `[5, reward...]` | A rewards screen. A reward is `[type]` or `[type, value]`: the reward type of core 6.9 (E7's 7 included), then the gold amount, the relic or potion, or the special card. |
| 6 | `[6, entry...]` | A shop's stock as it opens. An entry is `[kind, model, price]` (kind as ShopBuy key 2, model null for card removal), plus `1` when on sale or `2` when already sold out. |
| 7 | `[7, option...]` | An event page's options (`EventModel.SetEventState`). An option is its text key, or `[key, relic, true?]` when it shows a relic or is locked (`true`). The usual key `EVENT.pages.PAGE.options.OPTION` of the room's event (boundary key 10) is written `PAGE.OPTION`; any other key in full. |

### Reading

A reader MUST NOT treat either key as an input: a replay is correct without them. They describe the recording machine:
a teammate's screens and hovers arrive with network latency (E12, 4), and an offer to a teammate is not recorded.
A record that is copied into a branched tape (E11) keeps its keys. Two recordings of the same run differ in key 33
and may carry key 34 on different records; a tool comparing tapes treats both as expected differences.

### Size

Bytes per entry, measured with the recorder's encoder: a screen or hover 13–16, an emote 15, a ping 9; a card reward
16, a rewards screen 15, a shop about 100, an event page 60–100. On a typical single-player tape (about 2,000 records,
155–165 KB) the offers add about 2 KB (measured counts of rewards, shops and events on six tapes) and attention an
estimated 6 KB (assumed rates: 150 screens and 350 hovers a run), **+5 % in all**; co-op adds about 6 KB per teammate.
Hovers are the largest part; the recorder's `min_hover_ms` trades them for space. **[tests]** for the per-entry sizes,
**[inferred]** for the rates.

### Without it

A reader ignores keys 33 and 34 (unknown keys, core 9.2) and reads every record as before.

## E18. Aux `action_cancelled`

**What.** New aux type `action_cancelled`: an action the game enqueued, and so gave an action ID, that it cancelled
before the action ran. Cairn Recorder 0.5.4. **[source]**, **[tests]**; **not yet seen in a played run.**

| Key | Type | Content |
|---|---|---|
| 3 | uint | The action's owner net ID (`GameAction.OwnerId`). |
| 4 | text | The action's class name, e.g. `PlayCardAction`. For diagnosis only. |
| 8 | uint | The action's game action ID (`GameAction.Id`), as in E4 and E5. |
| 10 | text | The action's `GameActionType` name, as on `hook_action` (E5). |

Written when the game cancels the action (`GameAction.BeforeCancelled`), only for an action that never started: an
action cancelled while it waits on a choice already ran, and its ID is on its Action or `hook_action` record.

**Why.** The game hands out the next action ID (`ActionQueueSet.GetAndIncrementActionId`) as it enqueues an action,
before it decides whether to cancel it, and it cancels queued actions later as well (confirmed in the decompiled
v0.111.0, v0.113.1 and v0.114.0 code, `ActionQueueSet`):

- at enqueue: a card play while a choice cancels card plays, a player's combat action after the end of their turn, a
  combat action after the combat's end;
- later: `CombatEnded` (every queued combat action), `StartCancellingAllPlayerDrivenCombatActions` (end of turn),
  `PauseActionForPlayerChoice` with `CancelPlayCardActions`, `CancelNonExecutingActionsForPlayer`.

A cancelled action never runs, so no Action or `hook_action` record holds its ID, yet the ID is gone, and every
state checksum holds the action ID counter (`NetFullCombatState.lastExecutedActionId`). A replayer that issues each
recorded action once the game is idle cancels none of these, so without this record its action IDs run low from the
cancellation on, and every later checksum differs (Spirebird tape LND1ENVLW35P, v0.111.0: 57 checksums at floor 46
differ only in that field, 816 recorded and 814 replayed, after a fight that ended on a quick chain of card plays).

**Reading.** A replayer SHOULD classify `action_cancelled` as information, and SHOULD make its game skip the action ID
when the game would next hand it out. Action IDs start again at 0 after a resume (Session record), so an ID counts only
in its own session. A reader counting the action IDs a save does not hold counts this one too.

**Without it.** A reader ignores the unknown aux type (core 9.2). Older Cairn tapes have no such record: on them an ID
that no Action, `hook_action` or resume accounts for is a cancelled action's, but where it fell is not known.

## E19. Run params key 10, session key 10: the run's acts

**What.** Array of text: the run's act model IDs in act order (`RunState.Acts`, e.g. `["ACT.OVERGROWTH", "ACT.HIVE",
"ACT.GLORY"]`), as the game holds them when recording starts. In header key 5 and preamble key 5 (run params key 10),
and in each Session record (session key 10), read from the resumed run. Left out when the producer cannot read them.
Cairn Recorder 0.5.5. **[source]**, **[tests]**; **seen in a played run**: tape F575183ZBYHX (v0.114.0, Cairn Recorder
0.5.8, 2026-12-07; acts changed by two mods, one save and quit) has the three acts in run params key 10 and the same
list in its Session record's key 10, and replays clean in Cairn Playback 0.9.96 with the mods' act settings left at
their defaults.

**Where the data comes from.** The lobby draws the acts once at embark (`ActModel.GetRandomList` with the
`act_selection` RNG, every player's unlocks merged, and in single player the profile's discovered acts) and passes
them to `RunState.CreateForNewRun`; a continued save restores them from the save's `acts` (`ActModel.FromSave`). Each
act's rooms are then drawn from the run's seed, so the IDs alone fix the acts. The game changes the list later only
through the dev console's `act` command (`RunState.SetActDebug`, recorded by E14) or a mod. **[decompile]** of v0.111.0
and v0.114.0.

**Why.** The act draw depends on more than the seed: the profile's discovered acts, every player's unlocks, and any mod
that changes the draw or adds acts, with whatever settings it reads from its own config file. A mod's own config file
is not declared in its manifest, so E13 part C does not record it. Before E19 a replayer could take the order only
from the game's run-history file, which exists only for a finished run and only on the recording machine, or draw the
acts again with its own profile, mods and settings. Seen on a played tape with two act-changing mods (`D666EULNXUTP`,
v0.114.0, Cairn Recorder 0.5.4): it replayed with the recorded acts only because the replaying environment had the
same mod settings.

**Session key 10.** The same array, read from the resumed run's `RunState.Acts`. It equals run params key 10 unless the
acts changed between the start and the resume. **[source]**

**Cost.** About 15 bytes per act ID: some 50 bytes in the preamble, 50 in the header and 50 per Session record.

**Reading.** A replayer SHOULD start the run with these acts, in this order, ahead of a run-history file and of drawing
them again, and SHOULD report it when an ID names an act its game does not have (a mod missing or at another
version). A session key 10 that differs from run params key 10 means the acts changed during the run.

**Without it.** Ignored (unknown key, core 9.2). A reader takes the order from the run-history file (E16 finds it) or
draws the acts again the way the game does at embark. That matches the recording only when the replaying profile, mods
and mod settings draw the same acts.

---

## E20. Preamble key 36, header key 122: the game's build (platform and main assembly hash)

**What.** A map: key 1 = the platform the game ran on, Godot's `OS.GetName()` (`"Windows"`, `"Linux"`, `"macOS"`, ...);
key 2 = `main_assembly_hash` from the game's `release_info.json` (`ReleaseInfo.MainAssemblyHash`, a signed 32-bit
integer). Either key is absent when the recorder could not read it; the map is absent when neither could be read.
Written in the preamble (key 36) when recording starts, and copied into the header (key 122), so a tape finalized from
its journal after a crash has the same header. Preamble key 35 is not used: Cairn Recorder 0.5.0, never released,
wrote a draft of E17 there. Cairn Recorder 0.5.8. **[source]**, **[tests]**; **not yet seen in a played run.**

**Which build a tape is from.** The game version a tape was recorded on is header key 2, with the build's commit in
key 101. Both are the same on every platform's build of one release: the Windows and native Linux builds of v0.114.0
both say `v0.114.0` and commit `a7b9a9c0` in `release_info.json` (checked 2026-12-07). `main_assembly_hash` is not: it
is a build-time hash of the game's main assembly, and the platforms' assemblies differ (v0.114.0: −1918903744 on
Windows, −18123171 on Linux). The game itself uses it only to tag crash reports (`SentryService`). Key 100, the
content-ID fingerprint, is what the game's co-op handshake compares (`PeerVersionInfo`), so it is the same on every
platform of a release **[decompile]** of v0.114.0; **[inferred]** for a Linux tape, not yet seen on one.

**Reading.** Tapes with the same key 2 are from the same game version, whatever key 122 says. A reader MUST NOT refuse
a tape, warn about it, or fall back to another way of replaying it (for example from seek by simulation to
fast-forwarding) because its platform or main assembly hash differs from the replaying game's. A reader MAY show the
platform. A replay that diverges on another platform is reported like any other divergence; the platform in the report
is what would show a platform difference in the game.

**Why.** The native Linux build replays a Windows-recorded tape cleanly (v0.114.0, headless, 200 of 200 steps, on
2026-12-07), so a platform check would only refuse good replays. Recording the platform and hash costs a few bytes and
says which build made a tape if a platform difference is ever found.

**Cost.** About 20 bytes per tape.

**Without it.** Ignored (unknown key, core 9.2). The tape says nothing about the platform; a reader compares game
versions by key 2, as before.

**Test vector.** `vectors/cairn-linux-build.spgn`: single player, Cairn 0.5.8, v0.114.0, preamble key 36 and header key 122 =
{1: `"Linux"`, 2: −18123171}. A conforming reader MUST read 5 records with a valid CRC and treat the tape as from game
v0.114.0, the same version as a Windows tape of v0.114.0.

---

## Differences in values (no new numbers)

These use core numbers with values that differ from Spirebird's on the same run. Readers comparing producers should
know them. **[source]**

- **Rollbacks (integrity 2)** are counted: a session record whose run RNG counter for any stream is below the highest
  seen at an earlier boundary. Spirebird writes 0 on every tape (one tape with 2 rollbacks by this count says 0). A
  rollback is a normal save and quit, so Cairn does not mark the tape incomplete for it.
- **Discarded decisions (integrity 3)** are counted: inputs and choices between the last room entry and a session
  record. Spirebird always writes 0.
- **Unaudited version (integrity 7)** uses Cairn's own list (v0.111.0, v0.113.0, v0.113.1, v0.114.0), so it is `false`
  on builds where Spirebird writes `true`.
- **Checksum dumps** (kind 7 keys 5 and 6) are off by default; `dump_combat_states` in Cairn Recorder's config turns
  them on, and the records are then written as core 6.8 describes. Both keys are optional in the core, and Spirebird
  can turn them off too, so a tape without them is a valid tape. They are off for space: a typical Cairn tape is
  about 150 KB, a typical Spirebird tape with dumps about 8 MB. They are mainly for debugging: the checksum alone shows
  *where* a replay or emulator diverges from the game, and the dump shows *what* differs. That makes them worth turning
  on when checking a replayer or a simulator against the game, and not for everyday recording.
- Runs that do not save are not recorded by default. From 0.2.0 a Cairn Playback replay is never recorded, whatever
  the setting; a run it hands over becomes a branched tape (E11).
- **No `spirebird-reset-policy` entry** in header key 3 ([`../core.md`](../core.md) 4.0.1): it comes from Spirebird
  Stats' own run-reset feature, which Cairn does not have, so Cairn's key 3 is the loaded mods only. A Cairn tape of a
  run played with Spirebird Stats also installed lists `spirebird_stats` as a mod but carries no policy entry.

## How Cairn Playback reads these

Confirmed in Cairn Playback's reader (`f6dbae2`, `ProducerTests`): the producer is taken from header key 6 first. On
`spgn-recorder` and `cairn-recorder` tapes E1–E6 are read. On `spirebird-recorder` tapes and tapes from unknown
producers, kind 13 is an unknown record, result 3 reads as no result, and the E2–E6 keys read as absent. E9 is read
(each player starts with their recorded unlocks). E10 is read on branch `claude/modifier-props`: the settings are
applied to each modifier, before the run-history file is consulted. E7 and E8 are written but not yet read. E11 needs
no reader support: a branched tape replays as an ordinary run. E12 is read by Cairn Playback 0.9.43 only for the run timer at a hand-off (E11, `HandOffRunTimeTests`); the shared
reader library (`src/Spgn/TapeTiming.cs`, the same file in both mods) exposes each record's time,
segment, think time, pauses, lag and game speed, and reads the keys only on Cairn tapes.

E14 is read on Cairn Playback branch `claude/console-commands` (0.9.18): kind 15 only on Cairn tapes; a record with
key 6 true and no key 5 is an input, run through `DevConsole.ProcessNetCommand` for the player in key 4; every other
kind-15 record is logged at its step and not run; the replay log opens with a note when header key 132 shows console
use.

E16 is written by Cairn Recorder 0.4.6 and read by Cairn Playback 0.9.37 (`RunHistoryLookupTests`): seek by
simulation takes the history file whose `start_time` equals key 9, and falls back to the seed match when there is none.

E20 is written by Cairn Recorder 0.5.8 and read by Cairn Playback 0.9.95 (`GameBuildTests`, and `SpecVectorTests` on
`vectors/cairn-linux-build.spgn`): the platform is shown in the replay's opening line ("recorded on v0.114.0
(a7b9a9c0, Linux)") and nowhere compared. Playback's only game-version check, seek by simulation's, compares key 2
alone, so a Linux tape seeks on Windows and a Windows tape on Linux. No Cairn tool compared `main_assembly_hash` before
E20 either.

E13 part B is read by Cairn Playback 0.9.21 (`ModStateTests`): kind 14 only on Cairn tapes.
- **Refusal:** a tape whose ModState names a mod the game has not loaded is refused.
- **Applying a record:** each record is applied at its place. An entry's `props` are put back with the game's
  `SavedProperties.Fill` on the live model its pointer names (`/modifiers/i`, `/players/p/relics/i`,
  `/players/p/deck/i` and its `/enchantment`), unless the model already holds the recorded values. Other members are
  logged as not applied.
- **Digest check:** at each room entry, the replay (which runs with saving off) computes the digest from the run's
  `ToSave()` at the game's last save point and compares it with key 30; a difference is a divergence.
- **Excluded mods** (0.9.29): the mods key 6 names as `"<mod ID>: excluded"` are reported as not recorded on purpose,
  and their entries are left out of the replay's digests as they were out of the recorded ones.
- **Part C** (0.9.29, `DeclaredConfigTests`): the first key 4 is applied before the run starts, a later one (a resume)
  at its place; BaseLib properties are set in memory and the player's values put back when the tape ends, the replay
  stops, or the game quits (a `NGame.Quit` prefix that runs before BaseLib's). A value the player changed during the
  replay is left as they set it. File values are compared and reported, not applied. From 0.9.31, a co-op tape
  watched from a teammate's seat applies no key 4 value: one log line says the config belongs to the recording
  player and was not applied (`E0TVEN98PAA9` replayed as player 2).
- **Not tried, the full resume-path restore:** reloading the run from its own patched save (design 7.1 step 4).
- **In the game** (ARAM: Mayhem tape `BC4CTTQ7JP0D`, headless): the run-start record found the modifier already as
  recorded. The replay stops at floor 1, because ARAM's act-1 rune choice happens in the mod's own screen and leaves no
  record. So the digest has been compared only in tests: Playback's digest of the resumed save equals the recorded
  key 30.
- **Attention and offers, E17** (0.9.47, `AttentionTests` on `vectors/cairn-attention.spgn`): keys 33 and 34 are read
  by `src/Spgn/TapeSideData.cs` and never become steps. The option "Show attention" (off by default) shows them before
  each step: the recording player's pile and deck views open as the game's own screens for their recorded time scaled
  by the replay speed (at most 3 s) and close before the step; the rest are panel and log lines. Checked headless on
  two v0.114 tapes with injected keys (6 of 6 replays clean); not yet on a played tape.
- **Cancelled actions, E18** (0.9.73, `CancelledActionIdsTests`): `action_cancelled` is information. While a replay
  runs, the game's action ID counter skips each ID the tape's current session names (`CancelledActionIds`, a prefix on
  `ActionQueueSet.EnqueueWithoutSynchronizing` and `ResumeActionWithoutSynchronizing`, the two callers of
  `GetAndIncrementActionId`); a resume switches to the next session's IDs. Not yet checked on a played tape.
