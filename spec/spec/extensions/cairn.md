# Cairn extensions to SPGN 0.2

Status: **proposed**. Every number in this document is used by Cairn Recorder today, but none is agreed with
Spirebird. Until it is, each one means what this document says **only on tapes whose header key 6 names Cairn**
([`../core.md`](../core.md), section 9.3).

The key words MUST, SHOULD and MAY are used as in [`../core.md`](../core.md).

## Producer

| | |
|---|---|
| Producer names (header key 6, preamble key 6) | `cairn-recorder` (current), `spgn-recorder` (former, tapes written before 2026-11-29) |
| Producer version | `0.1.0` |
| Reader | Cairn Playback (`spgn-replay`), from branch `claude/v0114-codex-v9-826ae1` commit `f6dbae2` |
| Source checked | Cairn Recorder (`spgn-recorder`), branch `claude/spgn-coop-capture-75c48f` at `915dbc8`: `src/SpgnWriter/TapeRecords.cs`, `TapeBuilder.cs`, `src/SpgnRecorder/RecordingSession.cs` |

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
| E1 | kind **13** | record | NetMessage: a teammate's network message | skips it (unknown kind) |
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

**Not yet seen:** a deferred message (key 6), a joiner-side tape. **[inferred]**: a `RewardSelectedMessage` can
arrive before the teammate's reward set exists, so its record can come well before the matching RewardClaim.

**Without it.** A reader skips kind 13 as an unknown kind (core 9.1). A replayer SHOULD treat it as information,
never as an input of the local player.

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

**Without it.** Ignored (unknown key, core 9.2). The reader is left with core 4.5's gap.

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
- **Checksum dumps** (kind 7 keys 5 and 6) are off by default, because they make tapes many times larger.
- Runs that do not save (for example replays started by Cairn Playback) are not recorded by default.
- **No `spirebird-reset-policy` entry** in header key 3 ([`../core.md`](../core.md) 4.0.1): it comes from Spirebird
  Stats' own run-reset feature, which Cairn does not have, so Cairn's key 3 is the loaded mods only. A Cairn tape of a
  run played with Spirebird Stats also installed lists `spirebird_stats` as a mod but carries no policy entry.

## How Cairn Playback reads these

Confirmed in Cairn Playback's reader (`f6dbae2`, `ProducerTests`): the producer is taken from header key 6 first. On
`spgn-recorder` and `cairn-recorder` tapes E1–E6 are read. On `spirebird-recorder` tapes and tapes from unknown
producers, kind 13 is an unknown record, result 3 reads as no result, and the E2–E6 keys read as absent. E7, E8 and E9 are
written but not yet read.
