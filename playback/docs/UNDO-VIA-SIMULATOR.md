# Undo and step-back on top of simulator seek (design, 2026-12-03)

Status: design only. Nothing here is built. It extends `PLAN.md` §1 (stepping backwards) and §4 (fast seek), and it is
written alongside the simulator-backed seek being built in `mentor-accuracy` (Spire Mentor's Rust engine drives a tape to
a point, then exports a game save the game loads).

**Update 2026-12-05.** The seek this builds on now ships (Playback 0.9.34–0.9.39), which changes some premises below:
- **Where the engine runs:** in-process, through `cairn_sim.dll` (Rust crate `cairn-sim` in the spire-mentor fork).
  `save_export` and the Python driver are gone; read "`save_export`" below as cairn-sim's save writer, and "Python
  `copy`/`deepcopy`" (§5.2) as a Rust `clone()` inside `cairn-sim`. The per-room cache (§5.2) belongs in that crate, held
  in the game's memory between calls.
- **Speed:** a whole 48-floor tape takes about 0.3 s in the Rust driver (measured), so the tables' "ms to ~1 s, inferred" estimate holds.
- **§5.4 is out of date:**
  - Modifiers: Flight, Terminal, All Star and Deadly Events, dailies and SealedDeck are now modelled.
  - Export gaps: card and relic props, `max_energy` and per-floor stats are now written. What's left (relic skins, some
    relics' contents, floor-history choices) is listed in each start file.
  - Builds: v0.111 saves are written in v0.111's format. Mid-run tapes seek from the game's run history.
- **Fixed in 0.9.40:** the first state checksum after loading an engine save used to differ in about two thirds of
  hand-offs. §8 re-checks every room of three tapes.
- **Measured 2026-12-05 (§8):** whether a state for every decision of a run is affordable, and what a state inside a
  room can be. §6 now follows those numbers.

Undo itself is still not built.

**Marks used below.**
- **Confirmed (code):** read in the v0.114.0 `sts2.dll` decompile (ilspycmd 9.1, 2026-12-03), in this repo, in Cairn
  Recorder, or in the Spire Mentor clone at `mentor-accuracy/.cache/spire-mentor`.
- **Confirmed (run):** seen in a game or engine run that someone in this project wrote up (PLAN.md, mentor-accuracy README).
- **Reported:** taken from another mod's write-up or from the brief for this doc, not re-checked here.
- **Inferred:** reasoned, not tested. Each one names the prototype that would settle it.

---

## 0. The one idea

Every kind of step-back is the same three moves:

1. **Pick an anchor**: the nearest stored state at or before the target position.
2. **Load it** into the game.
3. **Re-feed** the tape records from the anchor to the target in the game, fast, with the UI hidden.

The kinds of step-back differ only in which anchor is nearest and how many records are left to re-feed. A position is
always a **tape record index**, the same number `PlaybackStatus.HandedOff` already reports and that Cairn Recorder's
branch tapes cut at. So undo, seek and branching all use one coordinate.

Anchors, cheapest to load first:

| Anchor | Where it comes from | Load cost | Fidelity | Exists when |
|---|---|---|---|---|
| **M** In-game memento (live object graph copy) | Taken by Playback before a decision | ~1 ms restore + `NCombatRoom` rebuild ~0.1 s (reported, UndoAndRedo) | Exact, if the copy is complete | Only for positions this session has played through |
| **G** Game room-entry save (`RunManager.ToSave(null)`) | Taken by Playback at each room entry, in memory | One room load (inferred: ~1 to 2 s with fades skipped) | Exact at room entry (this is the game's own resume path) | Only for rooms this session has entered |
| **E** Engine room-entry save | Simulator to the room's map move, then `save_export` | Engine time + one room load | Good, with known gaps (§5.4) | Any map-move floor of a run the engine can model |
| **S** Run start | `RunSetup.Start` | One run start, then the whole prefix re-fed | Exact | Always |

Two things follow at once:
- **G beats E wherever both exist.** A save the game wrote itself has no export gaps. So the simulator is needed for
  rooms this session never entered: everything a seek jumped over, and everything after a fresh launch.
- **No anchor is mid-combat except M.** The game resumes only at room boundaries (§2). Everything after the room's
  entry is re-fed in the game.

---

## 1. Step-back by granularity

"Re-feed" below means the in-game fast replay that exists today (`FastSeek`: Instant fast mode, game time x4, uncapped
frames, overlay hidden), restricted to the records between the anchor and the target.

### Options compared

| | Latency | Fidelity | Memory | Code risk |
|---|---|---|---|---|
| **A. Simulator to target → export → load** | Engine time (ms to ~1 s, inferred) + one room load. Only lands on room entries. | Export gaps (§5.4); validated by the boundary check after load | Engine state cache (§5.2) | Low on our side; the risk sits in `save_export` |
| **B. Room-entry anchor (G or E) + in-game re-feed (Rewind style)** | Room load + re-feed of this room's records: a few seconds for a late turn of a long fight (inferred from 0.9.x step timings: card play ~2.6 frames, turn start ~4.6, at 10–20 ms a frame headless) | Exact: the game re-executes the actions, and every boundary and RNG check runs | One `SerializableRun` per room (tens to low hundreds of KB, reported by Rewind's findings) | Medium: reload path (§1.3) and id-counter fast-forward |
| **C. In-game mementos only** | ~0.1 s | Exact if complete; a missed field is a silent desync | One object-graph copy per decision; large (inferred: MBs per combat) | High: every model type, every game patch, every mod |
| **D. Hybrid: G/E room anchors + re-feed, later M as a cache in front** | B's latency at first, C's for recent steps once M exists | B's, with M checked against the re-feed result | B's + a small ring of recent mementos | B's first; C's risk taken only for the hot path |

### Recommendation per granularity (option D, built in stages)

| Target | Anchor | Re-feed | Notes |
|---|---|---|---|
| **One action / one decision back** | G of the current room (E if this session never entered it) | This room's records up to target | The common case. Later: M ring of the last ~20 decisions makes it instant. |
| **To the start of a turn** | Same | Up to the turn's first record | Same as Rewind's turn rewind; turns are only a nicer UI label for a record index. |
| **To a room's entry** | G or E | None | One load. |
| **To a floor (any room, far back)** | G if cached, else E from the engine cache | None | This is where the simulator earns its place. |
| **Forward again (redo)** | Same as any target | Same | Undo and seek are the same operation; redo needs no stack, only the tape. |

Why not A alone for in-room targets: the engine cannot hand a mid-combat state to the game (§2), so A only covers room
entries. Why not C alone: no game-side checkpoint exists for positions the session never played, and C is the
highest-risk code by far. Why B first: it is the path the game itself trusts (save and resume), it is what Rewind ships,
and it runs every check Playback already has.

### 1.1 What a step-back does, concretely

1. Resolve the target record index. For "back one", it is the previous decision record before the cursor.
2. Choose the anchor: the latest G at or before it; else the engine's E for that room; else S.
3. Tear down: `ActionQueueSet.Reset()`, `RunManager.CleanUp()` (as Rewind does; reported).
4. Load the anchor through the **no-save reload path** (§1.3), then `NGame.LoadRun(state, PreFinishedRoom)`.
5. Restore the `ReplayController` cursor state saved with the anchor: `Cursor`, `_consumedBoundaries`,
   `_observedActionCursor`, `_snapshots`, `_preExecuted` (confirmed: all plain fields, `ReplayController.cs:39-77, 499`).
   An E anchor has no saved cursor state, so it needs a way to derive it from a record index. That is a pure function of
   the script, and seek needs it too.
6. Re-feed from the anchor's record to the target with `FastSeek`, then pause with the player's settings restored. This is
   the existing "seek to floor" end state, with a record index in place of a floor.

### 1.2 Id counters after a reload

Rewind fast-forwards `ActionQueueSet.FastForwardNextActionId`, `ActionQueueSynchronizer.FastForwardHookId` and
`PlayerChoiceSynchronizer.FastForwardChoiceIds` right after the load (reported, Rewind FINDINGS §1 step 7).
`NetFullCombatState` includes `nextChoiceIds`, `nextRewardIds`, `lastExecutedHookId` and `lastExecutedActionId`
(confirmed, `NetFullCombatState.FromRun`). PLAN §4 found that every state checksum after a resume differs from the tape
(run D, run A).
- **Inferred:** those id counters are what differs after a reload, so fast-forwarding them would make post-reload
  checksums comparable again.
- **Prototype:** load a room-entry save mid-tape, fast-forward the three counters to the tape's values, and compare the
  kind-7 checksums for that room. If they match, undo keeps full per-action checking. If they don't, `ChecksumCheck`'s
  "not compared after a resume" rule must also apply after every undo.

### 1.3 The reload must not touch the profile (confirmed risk)

PLAN §1 listed `IncrementNumReloads` as an inferred risk. It is now **confirmed (code)**:
- `RunManager.SetUpSavedSingleplayer` calls `SaveManager.IncrementNumReloads(save, Singleplayer)`.
- That increments `NumReloads` and **writes the save through `RunSaveManager.SaveRun`** whenever the game is not in test
  mode.
- It then calls `InitializeShared(..., shouldSave: true, ...)`.

Through that path, a step-back would overwrite the player's own current-run save with the replayed run, and the reloaded
run would save on every room after.

Replays today start with `shouldSave: false`: `NGame.StartNewSingleplayerRun`, and for co-op `SetUpTest` under
`ReplayHostService` (confirmed, `RunSetup.cs:296-322`). The reload needs the same treatment. It should mirror
`SetUpTest`, with `InitializeSavedRun(save)` in place of `InitializeNewRun()`:
- `InitializeShared(service, ..., shouldSave: false, save.*)`
- `InitializeRunLobby`
- `InitializeSavedRun`

All three are private, so this needs reflection, which is what `RunSetup.StartCoop` already does for `NGame.StartRun`.
`SetUpReplay` (confirmed, `RunManager.cs:466`) is the other ready-made template: it skips `IncrementNumReloads`, but
passes `shouldSave: true` and binds a `NetReplayGameService`. Rewind calls `SetUpSavedSingleplayer` as is (reported),
which is fine for a mod that plays the player's own run, and wrong for Playback.

The 2026-12-02 engine-save load test went through the main menu's Continue, so it took the saving path. That was
acceptable in a test environment and must not reach the user's profile.

---

## 2. Mid-combat targets

**Question:** can the engine's state be handed to the game mid-combat, or must the last stretch always be re-fed?

**Answer: re-fed, for now and probably for good.** What is known:

- **Confirmed (code):** the game has no code that applies a `NetFullCombatState` to live models.
  - The type is written by `NetFullCombatState.FromRun`, and read by the checksum tracker, `StateDivergenceMessage`,
    `CombatReplayWriter` and `ClientRejoinResponseMessage`.
  - The rejoin message carries one, but nothing consumes it: `NMultiplayerTest` throws "Run re-joining has yet to be
    implemented!" on a run in progress, and `NJoinFriendScreen` handles only lobby and load-lobby joins.
  - So there is no game-side "load combat state" to reuse.
- **Confirmed (code):** `NetFullCombatState` is not a full combat state.
  - Creatures carry only `monsterId`, `playerId`, HP, max HP, block and `(power id, amount)` pairs. That leaves out the
    monster's move state machine and next intent, and every power's private fields.
  - Cards are `SerializableCard` plus affliction, energy cost and keywords.
  - The type's own comment says it leaves out rarity odds, and `FromRun` strips the Rewards and Shops player RNG.
  - It is a checksum payload, not a save.
- **Confirmed (code):** the `CombatReplay` path (`RunManager.SetUpReplay(state, replay, playerId)`) starts from
  `replay.serializableRun`, the room-entry save, and re-executes the events. It is a re-feed path too, not a mid-combat
  load.
- **Reported:** UndoAndRedo's in-place memento is the only known way to stand in the middle of a combat without
  re-feeding. It restores the game's own model objects, which it captured itself, not a foreign state.

What a mid-combat hand-off would take: writing engine state (Rust structs) into the game's model graph. That needs every
creature, power, card, monster move state, orb, pile order and combat history counter, mapped by hand across two
codebases that are each still changing. That is a second save format with no game-side reader to check it against.
**Not recommended.**

What re-feeding costs: one room's records. The worst case is the last turn of a long boss fight, around 100 to 200
actions. At the measured per-step frame counts that is a few seconds (inferred).

**Prototype to settle it:** time "load room-entry save + re-feed to turn N" on the longest fight in 0VSKKWZQY9D2. If it
stays under ~3 s headless or windowed, mid-combat hand-off is not worth pursuing at all. If not, the Rewind animation
suppression set (PLAN §4, "not taken yet") is the next lever before any memento work.

---

## 3. Undo after Take over

After Take over, the player makes moves that are in no tape, and the simulator knows only recorded inputs.

**Confirmed (code):** Cairn Recorder already records the takeover.
- `RecordingSession` subscribes to `PlaybackStatus.HandedOff`.
- It starts a **branch tape** (`<key>_branch_<time>.journal`), whose prefix is the replayed tape's records up to the
  hand-off index (`TapeBranch.FromTape`).
- It then records the player's own moves as normal.
- This is on Recorder `main` (0.2.1, "stay off during replays and branch on hand-off").
- During the replay itself the recorder stays off (`PlaybackStatus.IsReplaying`).

So nothing new needs recording. Undo after Take over is undo on the branch tape:

- **Target before the hand-off:** the original tape's anchors apply unchanged. The branch prefix is the same records.
- **Target after the hand-off:**
  - G anchors keep working, because Playback can keep taking `ToSave(null)` at room entry after Take over. That is not
    done today (the replay controller stops at hand-off), so it is new work, but small.
  - For the re-feed, Playback needs the branch tape's records since the room entry. Cairn Recorder holds them in memory
    and on disk (`_inprogress` / branch journal). Playback can read the in-progress branch file (a copy, per the tape
    rules), or the two mods can share an in-memory view by reflection as they already do for `PlaybackStatus`.
  - The simulator covers the branch too: the engine replays a branch tape like any other, as long as the run stays
    modellable.
- **After an undo that lands after the hand-off, the player plays on.**
  - That is a new branch from the branch. Recorder's branch mechanism already handles "prefix up to record N, then
    live", and only needs to accept a branch tape as its source.
  - **Inferred:** `TapeBranch.FromTape` works on a branch tape unchanged, because a branch tape is a tape. Check with a
    unit test in Cairn Recorder.
  - Without this, undo after Take over would silently lose the recording of everything played after the undo.
- **In-game mementos alone do not cover it.** They would give step-back within this session only. They would not survive
  a restart, cannot be shared, and cannot be checked by the simulator. Mementos are a cache in front of the tape, never a
  replacement for recording.

**The risk this adds:** Recorder must be told that an undo happened. Otherwise the branch tape would contain the undone
moves followed by the redone ones, as if both were played.

Proposed contract:
- Playback raises a new `PlaybackStatus` event, `Rewound(tapePath, recordIndex)`.
- Recorder closes the current branch (marked "abandoned at #N by an undo").
- Recorder starts a new branch whose prefix is the old branch up to `recordIndex`.

This keeps "a tape is a straight line of what happened" true, and keeps every abandoned line on disk.

---

## 4. Co-op

### 4.1 Co-op replays (one person watching, any seat)

- **Confirmed (code):** a co-op replay runs as host of an empty lobby under `ReplayHostService`, with combat state sync
  off and no saving (`RunSetup.StartCoop`). There are no peers, so a step-back is the same local reload as in single
  player. The anchor's `SerializableRun` simply holds every player.
- **Confirmed (code):** the reload in §1.3 must keep using `ReplayHostService`, not `NetSingleplayerGameService`.
  Rewind's `InitializeNetworking(new NetSingleplayerGameService())` would break the seat model.
- G anchors work as-is, because `ToSave(null)` serializes all players.
- E anchors need the engine to model the co-op run (§5.4). It doesn't today, so co-op seek and undo fall back to G
  and S.
- **Confirmed (code):** Take over is disabled for co-op (`CanTakeOver => !Script.IsCoop`), so §3 does not arise there.

### 4.2 Shared replay mode (backlog: two people, host holds the controls)

Here the second player's game is a real network client, so a step-back must reload on both machines.
- **Reported:** QuickLink shows the working pattern. Everyone goes back to the menu, the host loads the save as a
  multiplayer load lobby, the clients rejoin through `JoinFlow`, and a SHA-256 of the run identity, map path and room
  is used to check that both loaded the same room.
- **Confirmed (code):** the game has no path for a client to join a run in progress mid-combat (§2), so the reload is
  always at a room boundary, as in QuickLink.

So shared mode needs:
- **The anchor at the host only.** Clients never seek. They load what the host sends.
- **Room-level reload as the transport.** The host sends the anchor's `SerializableRun` through the game's own
  load-lobby join (`ClientLoadJoinResponseMessage`). Both sides then re-feed the room's records in lockstep, the host
  driving and the client receiving the actions through normal network sync, so there is no separate client re-feed.
- **An identity check like QuickLink's.** Also compare the tape's boundary rows on both sides after the re-feed. That
  catches more than a room digest does.
- **Inferred:** re-feeding in lockstep at seek speed may outrun the network sync. Shared mode may need to re-feed at 1x
  to 2x, or to re-feed host-side only, ending in a second room-boundary reload. This needs a two-instance test; the
  sts2-envs README covers running two environments.

None of this changes the single-player design. It only requires that the anchor be a `SerializableRun` (true for G and
E), and that the reload path take an `INetGameService` parameter.

---

## 5. What this changes in the seek design

### 5.1 The hand-off interface

Seek and undo should share one interface. What the game side needs from the simulator:

```
SeekRequest  { tape (copy path), target: record index | floor, run fingerprint (seed, build, model hash, mods) }
SeekResult   {
  anchor_record_index,        // the tape record the save corresponds to (room entry of the map move)
  save: SerializableRun JSON (schema 22),
  cursor_state,               // or enough to derive it: boundary counts per type, observed-action cursor
  expected_next_boundary,     // the tape's next room-enter / combat-start row, for the post-load check
  gaps: [...],                // export gaps that apply to this save (relic props, max_energy, ...)
  engine_version, engine_patches
}
```

Changes from a floor-only design:
1. **Address by record index, not floor.** A floor is one way of picking a record index. Undo needs "the room entry at or
   before record N", and seek needs "floor F". Both reduce to the same lookup: `room_entry_at_or_before(N)`.
2. **Return the anchor's record index explicitly.** Playback re-feeds from there. It is also the number the recorder's
   branch logic uses.
3. **Return cursor state, or make Playback derive it.** Without it, the replay controller cannot resume mid-script.
   Deriving it in Playback (a pure walk over the script up to the index) is the simpler contract, and it works for G
   anchors too. Recommendation: Playback derives it, and the result carries only the index.
4. **The load path belongs to Playback, not the export.** Writing `current_run.save` into the profile and pressing
   Continue (the 2026-12-02 test) saves to the profile (§1.3). The seek result should be bytes that Playback loads in
   memory through the no-save reload. It must never be a file in the profile's `saves/` folder.

### 5.2 Caching engine states

- **Confirmed (code):** the engine's `RunManager` is `#[derive(Clone)]`, and Python's `copy`/`deepcopy` call that
  `clone()`. A snapshot is one struct clone, with no serialization needed.
- Cache one engine clone per room entry (map-move floor) the first time the engine passes it. About 50 per run, or
  around 80 with Ancients and events.
- Then:
  - "seek to floor F" is a cache lookup plus one export;
  - "step back to any earlier room" is the same, and never re-simulates;
  - a seek past the furthest cached room continues from the last clone, not from floor 1.
- Better still: export every room's `SerializableRun` once, in one engine pass over the whole tape (bulk, at load time
  or in the background), and keep the JSON. Then E anchors are just G anchors that came from the engine, and the engine
  is off the hot path. A run's saves total a few MB (inferred from Rewind's per-file estimate). Keep them in memory, or
  in Playback's own cache folder keyed by tape hash and engine version, never in the profile.
- Invalidate on: tape content hash, engine commit and patch set, export schema, game build.

### 5.3 Determinism checks

Every anchor load is checked before the replay trusts it:
1. **Immediately after load:** compare the live state with the tape's next boundary row (room enter / combat start):
   - every RNG counter;
   - HP, max HP and gold;
   - deck checksum, potions and relic count.
   This is the 2026-12-02 test, built into Playback, and `StateCheck` already does it per boundary.
   Known benign difference: `shuffle`/`niche` are one lower before the combat room is built (confirmed run, mentor
   README).
2. **During the re-feed:** all boundary checks and, if §1.2's prototype passes, the per-action checksums.
3. **On a failed check:** discard that anchor and fall back to the next earlier one.
   - E failing → the nearest earlier G, then S.
   - Log it as an engine/export divergence with the record index; that is a bug report for the export.
   - Never show the player a state that failed its check as if it were the tape.
4. **Engine self-check during the seek:** the driver already checks thousands of tape rows per run (19 of 20 tapes match to
   the end). A seek that hits a driver divergence before the target stops there, and returns the last room entry
   before it.

Rewind checks only the turn, phase and number of choices consumed (reported). Playback should keep its stricter checks;
they are what make undo trustworthy.

### 5.4 What the engine must model

Today (confirmed in mentor-accuracy unless marked):
- **Builds:** v0.107.1, v0.111.0, v0.113.0 (hotfixes map down), v0.114.0. The game can only load saves for its own build
  (v0.114.0 installed). So E anchors are usable only for tapes of the installed build until old-build installs (PLAN §2)
  exist.
- **Modes:** standard, dread, blitz. **Modifiers: none.** No custom, daily or sealed-deck modifier exists in `sts2-rs`.
  About 40 of 56 Codex journals and every recent single-player v0.114.0 run carry modifiers. **This is the biggest gap
  for the user's own recent runs.**
- **Co-op:**
  - **Confirmed (code):** the engine has a multi-seat combat model (`sts2-cli/src/bin/coop_fight.rs`, 2–4 seats).
  - Not shown: whole co-op runs in `RunManager`, or a co-op save export. Not modelled for our purposes.
- **Export gaps:**
  - relic and card `props` (for example Happy Flower's `TurnsSeen`);
  - minimal history stats;
  - `max_energy` fixed at 3.

  Each act's Ancient floor is no longer a gap (engine `b9206cdc`, 2026-12-05). The game saves there, after the boss
  (`EnterMapCoord` -> `EnterMapPointInternal` -> `SaveRun`, before the Ancient's room is entered). `seek --all` now
  writes that save too:
  - **Confirmed (code):** the engine already stands on the Ancient's screen at that move. It has healed, rolled the
    options (Dusty Tome's Rewards read) and fired the room-entered hooks (Maw Bank, Terminal), but has not yet
    advanced the act. So the save is built from a copy of the run taken when the boss rewards close, advanced into
    the new act without those entry effects. The potion belt comes from the live run, because the engine resolves the
    boss reward's potion swaps on the Ancient screen.
  - **Confirmed (run):** floors 18 and 34 of 0VSKKWZQY9D2, ER0ZY92QYFGU and LHDBKP9JATAT (v0.114.0), each loaded in a
    fresh game (env `undo-ancients`, `undo-ancients-2`), replayed to the end with every check clean. Every other
    floor's save is unchanged.
  - Playback 0.9.54 ships engine `b9206cdc`. **Confirmed (run):** an in-game sim seek to floor 34 then replays
    0VSKKWZQY9D2 and ER0ZY92QYFGU clean to the end (env `simseek-0954`).
  - **Blitz** differs. `EnterAct` moves to the Ancient itself, so the tape has no map move there, and it records
    `ActEnter` after the Ancient's room entry. Seek saves at the act vote. Playback must drop that `ActEnter` on a
    start (Playback 0.9.53).
  - **Blitz reward-set IDs** (Playback 0.9.58). A Blitz chest has two relic pick rounds, so the tape has two
    `treasure_relic` records for it. **Confirmed (code):** the game offers one reward set per player and chest
    (`TreasureRoom.DoExtraRewardsIfNeeded`), and the second round only repeats the vote. `RunCounters` counted each
    pick, so every start after a Blitz chest set `nextRewardIds` too high (15 where the game had 13). **Confirmed
    (run):** with 0.9.58, BHZSEBQ0SHYG starts at floors 9, 10, 17 and 18 replay clean to the end, as do the full
    tape and the standard checks (env `blitz-reward-ids`).
  A save with an applicable gap fails or skews the post-load check. So the gap list in the seek result must be checked
  against the run's relics. For example, any relic with props means "load, but expect differences in that relic's
  counter", or "don't use E here".
- **Mods** (Ultimate Custom Run and others): not modelled.

### 5.5 Fallback when the engine can't model a run

The fallback chain is the same for seek and undo, and it is decided per anchor, not per run:

1. **E** where the engine models the run and the build matches;
2. otherwise **G** captured by this session;
3. otherwise **S** plus in-game re-feed (today's `FastSeek`, about 10 to 12x real time headless; confirmed run).

How each case plays out:
- **Modifier and co-op runs:** the first seek always costs an S re-feed, but every later step-back in the session is a
  G load, because the first pass captured a G at every room. Undo works the same either way; only the first jump is slow.
- **A run the engine models only up to some point** (a known divergence): E anchors up to the last room entry before the
  divergence, then G and S.
- Optional, later: persist G anchors per tape (Playback's own folder, keyed by tape hash and build), so the second session
  on a modifier run is fast too. This is the "room saves stored" trade-off the user ruled out for **tapes**. It would be
  a local cache outside the tape, deletable at any time. Ask before building it.

---

## 6. Recommended order of work

Revised 2026-12-05 from the measurements in §8. The design is: **a room save for every room, made by the engine when
the tape opens, plus an in-memory copy (M) at every decision of the room the cursor is in.** Moving to any room is one
load; moving inside the room is a swap. Nothing goes to disk.

1. **No-save reload path from a running replay** (§1.3, §1.2). `RunSetup.StartFromSave` already loads without touching
   the profile, but only from the main menu. Add the tear-down from a live run, and never start it while a room entry
   is still running (§8.5: a pending room entry leaked into the next run). **Do first.**
2. **Room saves for the whole tape at open.** One `cairn-sim seek --all` pass through the C ABI (0.5–1.2 s for 45 rooms,
   §8.3), kept in memory: about 1.1 MB, or 0.25 MB gzipped. Replace a room's engine save with the game's own
   `ToSave(null)` when the replay enters that room (0.7 ms, §8.1). Fall back to G and S where the engine refuses
   (modifier and co-op runs, mods the engine does not model).
3. **Step to any room** (back or forward): load that room's save, then pause before its first decision. Measured: load
   p50 1.6 s, p95 4.6 s headless (§8.4).
4. **M for the current room.** Before each decision of the room the cursor is in, take an in-place copy of the model
   graph (§8.2: p50 2–6 ms, about 1–2 MB). Stepping inside the room restores a copy (p50 0.3–1 ms) and rebuilds the
   combat screen, as UndoAndRedo does. A room the cursor jumps into gets its copies by one fast re-feed from its save
   (p50 1.4 s, worst 7.3 s measured, §8.4). Drop the copies when the cursor leaves the room; keep only its save.
   Still to prototype: the screen rebuild, and replaying on from a restored copy (§8.6).
5. **Seek by record index** (§5.1): steps 2–4 give it at no extra cost. A floor is one way to pick an index.
6. **Undo after Take over** (§3): keep taking G after the hand-off, read the branch tape for the re-feed, and add the
   `Rewound` event so Recorder starts a new branch. M works unchanged.
7. **Shared replay mode** (§4.2), after the two-instance test.

**Not recommended: M for every decision of the run.** It needs one in-game replay of the whole run first (the engine
can't make it), costs 0.7–1.4 GB of managed heap per run, made that replay 3–4x slower through garbage collection,
and can't be written to disk (§8.2). The room-save-plus-current-room design reaches every decision for about 1 MB of
saves and at most about 150 MB of copies.

Engine-side work that would widen E coverage for the user's own runs: co-op runs. Single-player base-game runs have
a save for every room after the run start, each act's Ancient floor included (§5.4, engine `b9206cdc`).

Runs the engine can't model (unsupported mods) keep the non-sim path: S, then G for every room the replay enters,
and M for the current room. Reaching a room not yet played means a fast replay forward from the last G.

---

## 7. Claims checked for this doc

| Claim | How |
|---|---|
| `SetUpSavedSingleplayer` → `IncrementNumReloads` → `RunSaveManager.SaveRun`, `shouldSave: true` | Decompile v0.114.0, `RunManager.cs:407-420`, `SaveManager.cs:336` |
| `SetUpReplay` skips `IncrementNumReloads`, uses `NetReplayGameService`, `shouldSave: true`, starts from `replay.serializableRun` | Decompile, `RunManager.cs:466-486` |
| `SetUpTest` = `InitializeShared` + `InitializeRunLobby` + `InitializeNewRun`, `shouldSave` parameter | Decompile, `RunManager.cs:500-515` |
| `NetFullCombatState` fields; nothing applies it to live models; run-in-progress rejoin not implemented | Decompile, `NetFullCombatState.cs`, `NMultiplayerTest.cs:417-420`, `NJoinFriendScreen.cs:301-360`, grep for readers |
| Replays start unsaved; co-op via `SetUpTest` + `ReplayHostService` | This repo, `RunSetup.cs:296-322` |
| Replay cursor state in plain fields; Take over single-player only | This repo, `ReplayController.cs:39-77, 209, 499` |
| Recorder off during replays, branch tape on hand-off | Cairn Recorder `main`, `RecordingSession.cs` (`OnHandedOff`, `StartBranch`) |
| Engine `RunManager` is `Clone`; Python `copy`/`deepcopy` clone it | `sts2-core/src/run_manager.rs:771-773`, `sts2-py/src/run_manager.rs:2430-2443` |
| Engine has a 2–4 seat co-op combat binary | `sts2-cli/src/bin/coop_fight.rs` header |
| Export gaps, post-load boundary match, modifiers unmodelled, builds supported | mentor-accuracy README / RESEARCH (confirmed run by that work, not re-run) |
| Rewind and QuickLink internals | mod-research `rewind/FINDINGS.md` (decompile by another session; reported) |
| UndoAndRedo's two paths and timings; ing-gom, kefangc, Yummn mods | Brief for this doc and PLAN §4; **not re-checked** |

---

## 8. Measurements: a state for every decision? (2026-12-05)

Question: can rewind and redo keep a state for every decision of the run, so that moving anywhere is a swap? All
numbers are **confirmed (run)** unless marked. Setup:
- Tapes: 0VSKKWZQY9D2 (48 floors; its final boss is the longest fight, 77 decisions over 20 turns), ER0ZY92QYFGU
  (48 floors, the most decisions) and LHDBKP9JATAT (48 floors). All v0.114.0 victories, copied in.
- Headless checks in sts2-envs `undo-mem` and `undo-rooms` (lean, Playback 0.9.40 plus the prototype).
- Engine: `cairn-sim` at 313ea5f, `pyext` profile.
- Prototype: `UndoMeasure.cs` on branch `claude/undo-measure`, off unless `--cairn-measure-undo` is given or written in
  `cairn-playback/undo-measure.txt`. It writes `checks/undo-measure-*.tsv`. The in-memory copy was written after reading
  UndoAndRedo's description; SLS2Mods has no license, so no code was taken.

### 8.1 Size: decisions per run and room saves

| Tape | Records | Decisions | In combat | Fights | Longest fight |
|---|---:|---:|---:|---:|---|
| 0VSKKWZQY9D2 | 2,084 | 754 | 529 | 29 | 77 decisions, 20 turns (floor 48) |
| ER0ZY92QYFGU | 3,446 | 1,458 | 1,213 | 30 | 63 (floors 33 and 48) |
| LHDBKP9JATAT | 2,945 | 1,027 | 799 | 30 | 58 (floor 48) |

A decision here is a player input: a card play, end turn, potion, map vote, event option, reward, shop buy, rest
option or choice. The enemy-turn handshake and the move after a map vote are not counted.

| Room save | JSON | gzip | Brotli | Make |
|---|---:|---:|---:|---:|
| Engine (E), 45 per tape | 15–34 KB, mean 25 | mean 5.5 KB | – | 0.5–1.2 s for all 45 (§8.3) |
| Game `ToSave(null)` (G), 322 room entries | 28–130 KB, mean 73 | mean 8.2 KB | mean 6.6 KB | p50 0.7 ms |

- One run's 45 engine saves: 1.1 MB as JSON, 0.25 MB gzipped one by one, **15 KB** xz-compressed together (each save
  repeats most of the last one).
- A save per decision would cost 19–36 MB raw per run, 4–8 MB gzipped. But the game can only load a save at room
  entry (§2), so a save per decision would not give a state per decision anyway.

### 8.2 States inside a room: the in-memory copy (option b)

Before every combat decision, the prototype copied the model graph in place: every instance field of every object
reachable from the run state, `CombatManager`, `NetCombatCardDb` and the action, choice, reward and checksum
synchronizers. Godot objects, delegates, tasks and canonical models were left out, as UndoAndRedo does. It then:
1. wrote back the copy taken before the previous decision;
2. wrote back the one taken before the fight's first decision;
3. at a fight's first decision, wrote back the previous fight's first copy.

After each write-back it compared the state checksum (`NetFullCombatState.FromRun`, as the tape's kind-7 records) with
the checksum taken with that copy. Then it wrote the live state back and replayed on.

| Tape | Copies | Objects + arrays | Capture ms p50 / p95 | Allocated per copy | Restore ms p50 / p95 | Checksums equal |
|---|---:|---:|---:|---:|---:|---:|
| 0VSKKWZQY9D2 | 529 | 4,900 + 1,500 (max 7,900 + 3,100) | 6.1 / 52 | 1.9 MB (max 3.0) | 0.85–1.0 / 2.6–3.1 | 999 of 999 |
| ER0ZY92QYFGU | 1,173 | 4,600 + 1,700 | 4.9 / 34 | 1.8 MB | 0.66–0.79 / 1.5 | 2,285 of 2,285 |
| LHDBKP9JATAT | 319 | 3,100 + 1,400 | 2.5 / 21 | 1.3 MB | 0.31–0.41 / 0.8–0.9 | 613 of 613 |

- **Fidelity (model): exact.** 3,897 of 3,897 write-backs gave the checksum taken with the copy, with 0 failed field
  writes. That includes jumps back to the start of the fight, and to the previous fight in another room. Writing the
  live state back was exact too: all three tapes then replayed to the end with every recorded state checksum equal
  (701/701, 1354/1354 and 948/948 steps, clean).
- **Memory: too much for a whole run.** Keeping every copy until the end of the run left 0.70 GB of managed heap on
  0VSKKWZQY9D2 (529 copies) and 1.41 GB on ER0ZY92QYFGU (1,173). The copies also keep the old fights' objects alive,
  and objects per copy grow through the run (1,200 at floor 1, 7,900 at floor 48). Garbage collection made those
  checks 3–4x slower than without copies (0VSKKWZQY9D2 264 s against 66 s).
- **Inferred:** storing only the fields that changed since the previous copy would shrink this a lot, because most of
  the graph doesn't change between two decisions. Not measured.
- **Limits:** a copy holds references to live objects, so it exists only in the game session that made it. It can't
  go to disk, and the engine can't make one. It covers the model only: the screen must be rebuilt after a restore
  (UndoAndRedo's `VisualRebuild`, reported ~0.1 s). Replaying on from a restored earlier copy (not just from the live
  state written back) was not tested; §8.6.

### 8.3 Simulator speed

`cairn-sim seek TAPE --all DIR` makes the save at every map move in one pass, including writing 45 pretty-printed
start files: 0.47 s (0VSKKWZQY9D2), 0.67 s (ER0ZY92QYFGU), 1.18 s (LHDBKP9JATAT). At the time it covered 45 of
48 floors and skipped each act's Ancient floor. Since engine `b9206cdc` it covers 47 (floors 2-48; floor 1 is the run
start), §5.4.

It can't make anything finer that the game can load. The engine can clone its own state at every decision
(`RunManager` is `Clone`), but the game has no reader for a mid-room state (§2).

### 8.4 Restore speed and re-feed (option a)

All 135 room saves of the three tapes were loaded through `RunSetup.StartFromSave` (no profile writes, from the main
menu). Each room was then replayed to the next room entry with every check on (`--cairn-measure-undo-room`):

| | p50 | p95 | max |
|---|---:|---:|---:|
| Load (save parsed to room ready), 129 loads | 1.6 s | 4.6 s | 6.7 s |
| Re-feed only, from room ready to a decision, 2,871 decisions | 1.4 s | 4.0 s | 7.3 s |
| Load + re-feed to a decision | 3.1 s | 7.6 s | 10.9 s |

- Worst rooms: the ER0ZY92QYFGU floor-48 boss, 9.3 s to its last decision (7.3 s of it re-feed); the floor-7 fight on
  the same tape, 10.9 s with a slow load.
- The longest fight, the 0VSKKWZQY9D2 final boss, reached its last decision 6.2 s after the load began.
- These are headless times, where a frame costs 10–20 ms with no rendering (PLAN §4). The load times vary a lot
  between runs.

So option (a) alone misses §2's 3 s target for half the decisions. It is the right tool to make a room's copies once,
not to answer every step.

### 8.5 Fidelity of each room save

Of the 135 room saves:
- **128 replayed their room with every state checksum equal.** That includes all three floor-48 bosses.
- **1 checksum difference:** 0VSKKWZQY9D2 floor 36, record #1298, leaving the RELIC_TRADER event.
- **6 loads refused:** the treasure rooms of floors 26 and 41, on all three tapes, with "Attempted to start new relic
  picking session while one was already occurring!". The next fresh run in the same game (ER0ZY92QYFGU and
  LHDBKP9JATAT from their start) then got stuck at `RunStart` with the TreasureRoomRelics counter one ahead.

**All seven are artifacts of the measurement harness, not of the saves.**
- **Confirmed (run):** loaded in a fresh game with no previous replay, the floor-26, floor-36 and floor-41 saves of
  0VSKKWZQY9D2 replayed to the end of the run with every check clean (env `undo-recheck`). A second pass of the whole
  set refused only 5 loads (LHDBKP9JATAT floor 26 was clean that time), and both full tapes after a refusal were clean.
- **Confirmed (code):** `TreasureRoom.EnterInternal` awaits asset preloads, then calls
  `RunManager.Instance.TreasureRoomRelicSynchronizer.BeginRelicPicking()`, which throws if a session is open.
  `RunManager.InitializeShared` builds a new `TreasureRoomRelicSynchronizer` and `EventSynchronizer` for every run
  set-up. `BeginRelicPicking` rolls the TreasureRoomRelics RNG.
- **Confirmed (log):** each refused room is the room entry where the replay of the room before it stopped
  (`--cairn-measure-undo-room`). Before the floor-36 difference the game logged "Beginning new event
  EVENT.RELIC_TRADER (24595133), but event EVENT.RELIC_TRADER (8840840) ... is not yet finished!".
- **Inferred:** the stop returned to the menu while that room entry's async continuation was still pending. It then ran
  against the *next* run's freshly built synchronizer: it opened a relic session (or an event) there and rolled its RNG.
  So the load that followed saw a session already open, or a second event. Act 2/3 treasure rooms are hit because the
  act's treasure assets are not cached yet, so the preload yields. Whether a step-back hits this depends on timing.
- **So:** E saves were clean for all 135 rooms tested. The reload path (§6 step 1) must not tear down a run while a
  room entry is in flight: wait for `RunManager` to finish changing rooms, or drain the action queue, before loading.

### 8.6 What is not measured yet

- Replaying on from a restored earlier copy with the screen rebuilt. This is the real in-room undo; the checks above
  only restored the model and wrote the live state back.
- Loading a room save from inside a running replay, with its tear-down. Only loads from the main menu were timed.
- Windowed times. Everything above is headless.
- Delta-encoded copies (§8.2).
- Co-op and modifier runs. The engine refuses them, so they get only G saves and copies.

### 8.7 Memory per run of the recommended design (§6)

| Part | Size |
|---|---|
| Room saves, all rooms | E: 1.1 MB (0.25 MB gzipped). With G replacing E as rooms are entered: up to 3.7 MB (0.4 MB gzipped) |
| Copies for the current room | Average fight, 18–40 decisions: about 35–75 MB. Longest measured, 77 decisions at 1.9 MB: about 150 MB. Freed on leaving the room |
| Disk | None. Optional per-tape cache of the engine saves: about 15 KB xz |


### 8.8 Engine combat states at every decision (stage 1 of a combat loader, 2026-12-05)

The question: can the engine hand the game a mid-combat state, so that any decision is "load the room, then write the
engine's state into the live combat"? Stage 1 checks whether the engine *knows* that state. Stage 2, writing it into
the game, is in §8.9.

- **Engine side (confirmed, run):** `cairn-sim combat-dump TAPE OUT` (fork branch `cairn/combat-load`, 6edf0053) runs the
  whole tape once and writes the engine's combat state (`sts2_wire::emit::combat_state_to_value`, the engine's complete
  wire form) before every in-combat decision. Three tapes: 697, 1,361 and 988 states in **0.24, 0.44 and 0.30 s** for
  the whole tape. About 7.7 KB of JSON per state. So a state per decision needs no storage: the engine can make any of
  them on demand in well under a second, or all of them at tape open.
- **Game side (prototype, branch `claude/combat-load`, off by default):** with `--cairn-measure-undo-combat`, Playback
  writes the game's `NetFullCombatState` (what the state checksum hashes) and each monster's `NextMove` just before it
  issues each combat action, after the game is idle.
- **Comparison (confirmed, run):** 2,238 combat decisions of the three tapes (env `undo-combat`, all three replays
  clean). Compared: player and monster HP, max HP, block and powers (id and amount); energy, gold, turn; every pile's
  cards in order with upgrades; per-card energy-cost overrides (5,569 cards); each monster's next move; every run RNG
  counter the engine tracks.
  - **All equal at every decision**, except:
    - Monster move names differ in spelling (`STUNNED` vs `STUN`, `FROM_BELOW` vs `BELOW_MOVE_1`), but each (monster,
      game move) pair maps to exactly one engine move over all 182 pairs seen: a name table, not a state difference.
    - Ambergris's extra turn: the game's power is `EXTRA_TURN`, the engine's `AMBERGRIS` (naming), and during that one
      fight the game's turn number is one ahead of the engine's round (a counter convention: 17 decisions).
  - Not compared yet: card afflictions (2,371 cards), keywords and enchantments (1,147), powers' internal fields,
    monster AI counters, orbs, the RNGs' internal state words (the engine's wire form has counters only), and the
    choice and reward ID counters. The checksum covers some of these, so stage 2's checksum test will find what is
    missing.
- **An earlier sample was wrong in a useful way:** taken before the replayer waited for the game to be ready, only 24%
  matched (cards still in flight, block not yet applied). A loader must likewise act only when the game is idle.

Stage 2 (the loader), as it would be built:
1. Load the room's save and let the replay reach the fight's first decision (the game builds the creatures, the deck
   and the screen).
2. Write the engine's state for the target decision: move the existing `CardModel`s between piles in order
   (`CardPile.AddInternal`/`RemoveInternal`), create cards the fight made (statuses, generated cards); set HP, block,
   energy, stars and turn; add, remove or set powers; set each monster's next move; load each RNG with
   `Rng.LoadFromSerializable` (needs the engine to export the four state words, not just the counter); set the ID
   counters from the tape as seek by simulation already does.
3. Refresh the combat screen.
4. Check: the state checksum against the tape's recorded checksum at that decision, then replay on to the end of the
   room with every check on. A failed check falls back to load plus re-feed (§8.4).

Memory: none beyond the room save; a state is made when needed. The 0.7–1.4 GB of §8.2 was for in-game object copies
(M) of every decision, which the loader would replace.

### 8.9 Writing the engine's state into the live combat (stage 2 of a combat loader, 2026-12-06)

The question: once a fight has reached its first decision F, can the game be put at a later decision N of the same fight
by writing the engine's state for N into the live combat, so that the replay goes on from N as if it had played there?

**Setup.**
- Engine: fork branch `cairn/combat-load` at 79716894. A new C ABI method `cairn_sim_call("combat_states", {rows,
  records?})` runs the tape once in process and returns, before each in-combat decision, the wire state plus what a
  loader needs that the wire form lacks: every run and player RNG as the game's `SerializableRng` (counter and the four
  xoshiro words), the game's combat card number (`NetCombatCardDb`) of every card by the engine's `stable_idx`, the
  next free card number, and each creature's power uids.
- Playback: branch `claude/combat-load-stage2` (from `claude/combat-load`), `CombatLoader.cs` and `CombatLoadTrial.cs`,
  off unless `--cairn-measure-undo` and `--cairn-measure-undo-load` are given (or written in
  `cairn-playback/undo-measure.txt`). The loader acts only when the game is idle (the replayer's wait for the player's
  turn and an idle action executor, then a second wait for the executor).
- What the loader writes: the five combat piles, in order, by moving the existing `CardModel`s by combat card number
  and creating (and numbering) the cards the fight made; upgrades, afflictions, enchantments, a granted Ethereal,
  local cost modifiers; HP, max HP, block and powers of every creature, powers in the order of the engine's power uids;
  energy, stars, gold, potions, round and turn; the Fool's arrow slots; orbs by type; relic counters through the
  engine's own counter → saved-property table (taken from cairn-sim `save.rs`); dead monsters removed; each monster's
  next move (through the 182-pair name table of §8.8), move log and first-move flag, stuns as the game makes them; all
  RNGs; and the choice, reward set, action and hook ID counters moved on by the difference the tape counts between F
  and N (`RunCounters.Before`).
- Not written: monsters spawned after F (the game has no creature for them), power internal data, the combat history
  (cards played this turn and the like), impaled arrows, Glass orb charge, relic bools (Lizard Tail's `WasUsed`), and
  per-card dynamic values beyond the above.
- Harness, at each fight's first decision F: the live model is copied in place (§8.2's copy). For every later decision N
  of the fight the copy is written back, N is loaded, and the state checksum (`NetFullCombatState.FromRun` +
  `GenerateChecksum`) is compared with the one the game had at N in a normal replay (stage 1's dumps). The copy is then
  written back once more. Optionally (`--cairn-measure-undo-load-jump=mid|last|second|none`) one decision J is then
  loaded for real, the screen refreshed, and the replay jumps to J (the skipped recorded checksums are not expected) and
  goes on with every check on.
- Envs (sts2-envs): `undo-load-trials` (the three full tapes, trials only), `undo-load-rooms` (one start file per fight
  room, a jump to the fight's middle decision, replay stops at the next room entry), `undo-load-cont` (the rooms that
  diverged, again, with the game's state dumped at every decision), `undo-load-shot` (windowed, 2 rooms, screenshots).

**Engine export (confirmed, run).**
- The engine's RNG words equal the game's for every run and player RNG at all 2,238 combat decisions (offline, against
  stage 1's game dumps).
- Sorting a creature's powers by the engine's power uid gives the game's order for 3,678 of 3,756 creatures with two or
  more powers (the wire order: 3,343).
- One `combat_states` call for a whole tape, in the game: 0.4–0.9 s of engine time, 0.8–2.0 s with the tape's JSONL and
  the JSON answer (about 10–15 MB per tape).

**Trials: does the loaded state equal the game's? (confirmed, run, `undo-load-trials`)**

| Tape | Trials (F → later N) | Checksum equal |
|---|---:|---:|
| 0VSKKWZQY9D2 | 491 | 371 (76%) |
| ER0ZY92QYFGU | 936 | 916 (98%) |
| LHDBKP9JATAT | 722 | 636 (88%) |
| **All** | **2,149** | **1,923 (89.5%)** |

- By distance: N one decision after F 85/87, 2–5 decisions 295/306, 6–20 842/926, 21 or more 701/830.
- Load time (model only, no screen): p50 4.8 ms, p95 17 ms, max 139 ms.
- All 89 copies written back gave F's checksum again, and all three tapes then replayed to the end with every check
  clean (701/701, 1354/1354, 948/948): the trials leave no trace.
- What differs in the 226 states that are not equal (field diff against the game's dump at N; a state can have several):

  | Kind | States | Cause |
  |---|---:|---|
  | Next choice ID one low | 82 | Confirmed: the difference is in `nextChoiceIds`. Inferred: a choice the game settles itself, which the tape doesn't record (`RunCounters` places that gap by inference) |
  | Power order | 75 | Confirmed: same powers, other order; the engine's uid order differs from the game's here |
  | A monster spawned after F | 25 | Confirmed: Living Fog's Gas Bomb. The loader cannot create a creature yet |
  | Orbs | 24 | Confirmed: Glass orb charge |
  | Turn number one low | 17 | Confirmed: Ambergris's extra turn, the counter convention of §8.8 |
  | Lizard Tail `WasUsed` | 3 | Confirmed: a relic bool the engine export lacks |

- How the share grew (each confirmed by a rerun): 1.7% with the first loader; 55% after matching cards by canonical id
  (the engine's `BLUR_CARD` is the game's `BLUR`, and a re-created deck card loses `floor_added_to_deck`), the engine's
  relic table, cost modifiers and power uids; 89.5% after the ID counters were moved by the tape's difference instead
  of set to `RunCounters.Before(N)`, which counts from the tape's last resume while a full replay counts from the run's
  start.

**Jump and replay on (confirmed, run, `undo-load-rooms`).** 89 start files; 69 of them had a fight in their room (the
other 20 were chosen by a wrong floor mapping in the harness: no fight, no jump).

| Room replays with a fight | 69 |
|---|---:|
| Diverged before the jump: `TreasureRoomRelics` one ahead at CombatStart, right after a treasure room | 7 |
| Jumped (F → the fight's middle decision J) | 62 |
| … loaded checksum equal to the game's at J | 43 |
| … not equal, all ER0ZY92QYFGU after its resume at record 1021 | 11 |
| … not equal, other | 8 |
| **… replayed clean to the room's end after the jump** | **36 of 62 (58%)** |
| … diverged after the jump | 26 |

- The 7 before the jump are the harness artifact of §8.5 (the room before was a treasure room whose replay was stopped
  at the next room entry), not the loader.
- The 11 ER0ZY92QYFGU rooms whose loaded checksum differed from the reference all replayed clean: confirmed, the
  reference dumps come from a full replay, which counts IDs from the run's start, while a room replay after the resume
  counts from the resume. Inferred: a reference artifact, not a loader difference.
- **The checksum doesn't prove the state.** 18 of the 43 jumps whose checksum was equal still diverged later: the loader
  leaves out state the checksum doesn't hash.
- **Not deterministic (confirmed, rerun, `undo-load-cont`):** the 26 rooms that diverged were run again on their own;
  11 replayed clean this time. So at least 47 of 62 jumps replayed clean in one of two runs. Inferred: the divergence
  depends on timing (an async continuation, or animation or VFX code reading model state that the loader changed
  silently).
- First state difference after the jump in the 15 rooms that diverged again (game dumps at every decision against a
  normal replay; confirmed what, inferred why):
  - hand and draw pile order after a turn start (6 rooms);
  - player block (4): inferred, power internal data or the combat history (block gained this turn);
  - impaled arrows: an Impaled power and an arrow slot away in the loaded run (2 rooms): the Fool's impaled arrows are
    not written;
  - a monster power amount (Sandpit), energy, the turn number (Ambergris's extra turn);
  - the first divergence on 0VSKKWZQY9D2 floor 11, a WAH_BLAST right after the jump, before any dump: inferred, the
    Fool's melody (cards of each tag played this turn, kept in the combat history).
- Jump times (headless): load p50 4.4 ms (max 116 ms); screen refresh p50 46 ms (max 867 ms).

**Screen (confirmed, windowed spot check, `undo-load-shot`, 2 rooms, screenshots before F and 1 and 60 frames after
the jump).** After the jump (0VSKKWZQY9D2 floor 15, round 1 → 2): HP, block, energy, powers on every creature,
monster HP and intents, relic counters and the hand (7 new card nodes) show the loaded state. Stale: the draw and
discard pile counters (16 and 0 shown, 10 and 5 loaded) and the end-turn button ("End Turn 1" at round 2). The other
room (LHDBKP9JATAT floor 2) diverged two steps after its jump in that run.

**What this means.**
- Inferred: writing the engine's state is fast (milliseconds) and gets nine in ten states checksum-equal, but it is not
  yet a safe undo: about four in ten jumps diverge later, from state the checksum doesn't cover, and not always the same
  way twice. A rewind built on it must keep §8.4's fallback (room load plus re-feed) and check after every step.
- What stage 3 would add, by the evidence above: the combat history (cards played this turn per type, the Fool's
  melody), power internal data, impaled arrows, monster spawns, the stale screen counters, and a deterministic test
  (the same jump twice). Each needs an export from the engine and a writer; the power order and the self-settled
  choice ID gap need a fix in the engine and in `RunCounters`.

### 8.10 Stage 2 continued: closing the checksum gaps, a fixed harness, and rewinds (2026-12-06)

**Setup.** Engine fork `cairn/modifiers` at cf94f961 (pinned in Playback 0.9.62), plus b11eaf44 on `cairn/combat-load`
(impaled arrows), merged into `cairn/modifiers` as 995a6a57 and pinned in 0.9.66. Playback 0.9.66, `CombatLoader.cs`
and `CombatLoadTrial.cs`, still off unless the measure flags are given. The reference (the game's own state at every combat decision of a normal replay) was made
again with 0.9.62: the stage-1 dumps predate 0.9.55, which puts the ID counters back after a resume as a reload
leaves them, so 702 of ER0ZY92QYFGU's 1,361 reference states (all after its resume) were stale.

**What changed in the loader (each confirmed by a rerun).**
- Choice IDs: the tape can't place a choice the game settles by itself (`CardSelectCmd.FromHand` with no more cards
  than must be picked). In the four fights where it happens the game reserved it at the 1st, 3rd, a middle and a late
  card play, so no placement rule in `RunCounters` fits. With `--cairn-measure-undo-load-logged-ids` the loader sets
  the choice IDs the run had at the target (the reference's 4th column), as a rewind would log them while passing.
  Without the flag it still moves them by the tape's difference.
- Power order: sorted by the engine's power uid, but powers that are the same instances as live ones (same uid in the
  engine's row for the live decision) keep the game's live order among themselves. All 75 order cases were one fight
  where Thorns and Confused were applied together at the fight's start.
- Orb values: an orb's private backing field (`_passiveVal`, `_evokeVal`) is moved by the difference to the engine's
  value (Glass orb charge).
- Turn number: round plus the engine's extra turns this combat (new `extra_turns` in the export).
- Relic bools from the engine's counter, as `save.rs` maps them (Lizard Tail `WasUsed`, Maw Bank, Lava Rock, Silken
  Tress).
- Monsters: one the engine has and the game hasn't is created as the game spawns one (`CombatState.CreateCreature`,
  the encounter's next free slot, `CombatManager.AddCreature`, without the spawn hooks). One the game has and the
  engine hasn't at the target is removed. The enemy list then follows the engine's order (a monster called in can go
  first).
- A power kept per applier that the loader creates on a monster gets the player as applier; the Fool's impaled
  arrows (`ImpaledPower.arrowSources`, `HitCounter`) are written from b11eaf44's export.
- After a load the replay waits three frames and for an idle action executor before the next action. Without it,
  jumps whose state was checksum-equal diverged on the very next action; with it (or with per-decision dumps, which
  wait the same way) they didn't (6 rooms, confirmed).

**Harness fixes (confirmed).**
- 20 fight rooms were skipped: a start-file replay that stopped as the next fight began left the "fight seen" flag
  set for the next replay, which then started inside that fight. Reset at each replay's start: 87 of 89 rooms now
  jump (2 have fewer than two decisions after the first).
- The treasure-room false failures (§8.5): stopping at the next room entry now waits until the game is on that
  room's floor and `IsChangingRooms` is false. Last two runs of 89 rooms each (forward, backward): none.
- Flaky `CoopTapeTests.EveryPayloadDecodesWithTheGamesTypes` ("ModelIdSerializationCache used before it was
  initialized", about one run in three): `CharacterCardsInferenceTests` and `SimSeekTests` swap the game's net-ID
  cache through `TapeRows` and ran in parallel with it. Both joined the `ModelIdCache` collection; 12 of 12 runs passed since.

**Trials (confirmed, run, `undo-load-trials`).** 2,149 of 2,149 loaded states checksum-equal (stage 2: 1,923, 89.5%),
on all three tapes; every fight's first decision equals the new reference; load p50 3.9 ms, p95 16 ms; all three
tapes replayed clean around the trials.

**Forward jumps (confirmed, run, `undo-load-fwd`, F → the fight's middle decision, replay to the room's end).**

| | Stage 2 (§8.9) | Now |
|---|---:|---:|
| Room replays with a fight / jumped | 69 / 62 | 89 / 87 |
| Diverged before the jump (harness) | 7 | 0 |
| Loaded checksum equal at J | 43 of 62 | 87 of 87 |
| **Clean to the room's end** | **36 of 62 (58%)** | **51 of 87 (59%)** |

The 36 that diverged later, rerun with the game's state at every decision (`undo-load-fwdcont`; first differing
field against a normal replay): hand and draw or discard pile (18 rooms, mostly after a turn start), energy (8),
player block (7), monster HP or powers (8), none at a decision (5: the difference is inside a turn). Inferred: state
outside the checksum that a forward load can't know, chiefly the combat history (cards played and drawn this turn,
the Fool's melody: a forward jump has no history for the turn it lands in), power internal data, and per-card
values.

**Rewind mode (confirmed, run, `undo-load-back`).** `--cairn-measure-undo-load-jump=back`: the replay plays the
fight to its last decision L, then loads the decision J halfway between F and L and goes on from J (the checksum
check is wound back). What the run passed is logged at each decision: the combat history's length (it only grows
within a fight, so the history at J is a prefix of the live one and is cut back to it) and the ID counters (choice,
reward set, action, hook), set as logged.
- 85 rooms jumped back: 81 checksum-equal at J (the 4 others: LHDBKP9JATAT, act 3, the Fool), 30 clean to the room's
  end (35%). Load p50 1.1 ms.
- Inferred why it is worse than forward although the history is right: a backward load leaves everything the loader
  doesn't write as it was at L, later in the fight (a power's internal data, a card's own counters, relic fields such
  as Joss Paper's), while a forward load leaves it as it was at F, which often still holds at J.

**What this means.**
- Inferred: inside the room the cursor is in, rewinding should use §8.2's in-memory copy (exact: 3,897 of 3,897
  write-backs, 0.3–1 ms), as §6 step 4 already says. The engine loader's place is where no copy exists: landing at a
  decision of a fight the cursor has not played in this session (a room entered by a room save, a seek by record
  index), instead of §6's re-feed.
- For that forward use, the next gaps by count are the turn's combat history and power internal data. Both need an
  engine export and a writer; the history could also be rebuilt by replaying the turn's earlier actions from the
  turn start, which a loader could land on instead (turn starts have empty history).

### 8.11 Plan: stepping back across rooms with engine states, and the screen after a load (2026-12-06)

**Plan (decided with the user).** A seek to a room always lands at the room's start (its room save). On landing,
cairn-sim replays the previous rooms (usually 1–3, enough for about 15 decisions) on a background thread and keeps the
engine state at each combat decision; this needs nothing from the game, so it runs while the user watches the room.
Stepping back through a fight writes that decision's engine state with the loader (100% checksum-equal on arrival,
§8.10); crossing back into an earlier room loads that room's save first. Playing on from a loaded decision checks the
checksum after each action and writes the engine state again where it differs. Decisions outside combat (events,
shops, rest sites, the map) and content the engine can't model fall back to the room save plus a replay in the game.
Steps:
1. the screen rebuilt after a load (below);
2. the background engine replay of the previous rooms on landing;
3. stepping back with the loader, across room boundaries with the room save;
4. the per-action checksum check and re-load when playing on;
5. the in-game fallback for non-combat decisions and unmodelled content.

**Screen after a load (confirmed, windowed, `undo-load-shot`, the two rooms of §8.9, Playback 0.9.67).**
`CombatLoader.RefreshScreen` now sets the draw, discard and exhaust pile buttons' counts from the loaded piles (the
buttons otherwise count one card at a time as the game's move animations finish) and refreshes the end-turn button
through the game's own handler for an un-ended turn (label "End Turn N" from the loaded turn number, enabled state,
pulse). 0VSKKWZQY9D2 floor 15, round 1 → 2: draw 10, discard 5 and "End Turn 2" shown, as loaded (they showed 16, 0 and
"End Turn 1" before). Not yet checked on screen: the Fool's bow and arrows indicator after a load.

**Engine states on landing (confirmed, run, `engine-states`, the 89 room starts of the three tapes, headless,
Playback 0.9.68).** `EngineStates` (step 2): when a replay starts at a room (a start point, or a seek to a floor), a
worker thread asks the engine for its combat states at the records of up to 6 rooms before the landing
(`combat_states` with `records`) and keeps the nearest whole rooms that cover at least 15 combat decisions. It runs
while the game loads the room. Off unless `--cairn-engine-states` or the undo measurements turn it on.
- 89 landings, no engine refusal or error; 3,027 states kept, every one equal to the engine's whole-tape dump of
  §8.10 (which the loader writes 2,149 of 2,149 checksum-equal).
- Time from the replay's start to the states being ready: p50 159 ms, p95 228 ms, max 256 ms (the engine replays the
  tape from its start each time).
- Rooms kept: 1 (37 landings), 2 (30), 3 (18), 4–5 (4). 5 landings have fewer than 15 decisions behind them: the
  run's first rooms.
- All 89 replays finished their room with no divergence while the engine ran.
- Not measured: the frame time while the engine runs (one core, about 0.2 s).

**Step back (confirmed, run, `stepback`, 19 room starts of the three tapes, 15 step backs in a row from each landing's
first fight decision, headless; `stepback-shot`, windowed; Playback 0.9.70).** `StepBack` (step 3), the overlay's
**Back** button: the previous decision on the whole tape's script (a replay from a save marks the steps before it as
discarded) is the target. The replay starts again from the latest room save at or before the target (the engine's for
the target's floor, else the floor before, else the replay's own start or the run's start), through the main menu, and
fast-forwards. At the fight's first action it writes the engine's state for the target and jumps there when the target
is a fight decision: an action with an engine state, or a choice right after one (the game waits inside that action for
the choice, which a state can't recreate, so the action's state is loaded and the game plays it up to the choice).
Anything else (rewards after the fight, events, the map) is reached by fast-forwarding the game. The replay pauses at
the target.
- 285 step backs, no error or hang. 198 through the engine (187 at the target, 11 at the action before a choice), 87 by
  the game.
- Checksum at the target against a normal replay's (the reference; fight decisions only): 156 of 164 equal through the
  engine; 1 of 1 by the game. The 8 others are one fight (LHDBKP9JATAT floor 4) at decisions before the game settled a
  hand choice by itself: such a choice is not on the tape, RunCounters places its ID at the fight's start, and where
  it really happened can't be told from the tape. Once the tape shows a later recorded choice before the target, the
  ID is known to have been used, and the step back adds it (4 step backs; before this fix those were the ones that
  differed). Inferred fix for the 8: the engine exports the game's choice ID counter with each state.
- Time from the button to the pause at the target: p50 2.8 s, p95 5.1 s, max 8.2 s headless (engine p50 2.7 s, game
  p50 3.0 s); windowed 4.3–6.1 s. The room load dominates, so the engine path is only a little faster than the game's
  own fast-forward, which is exact.
- Playing on from the last target to the room's end (the check's verdict): 10 of 19 clean, as §8.10's forward jumps
  (state the loader doesn't write: the turn's combat history, power internal data; another session adds these).
- On screen (windowed, LHDBKP9JATAT floor 4 and 0VSKKWZQY9D2 floor 15, 4 step backs each): the fight at the target
  with its hand, piles, powers and "End Turn N"; a reward screen at a card reward after the gold was taken.
- Not done: the in-memory copy for decisions played in this session (§8.2), which would avoid the room load inside the
  current room; a cover for the main-menu flash; co-op runs (the engine refuses them, so a step back fast-forwards from
  the replay's own start or the run's start, which can take minutes).
- Default: the Back button replays in the game (exact) unless `--cairn-engine-states` is given, until step 4 checks
  every action after a load.
- Once, after about 50 restarts in a row, the game's asset loader failed while starting the run on the main menu's
  first frame and the replay hung; the step back now waits 10 frames on the main menu first (not seen since, 285 step
  backs).

**Playing on after a load (confirmed, run, `guard-fwd`, the 89 room starts of the three tapes, headless, Playback
0.9.71).** `LoadGuard` (step 4): after an engine load, until the fight ends on the tape, a state checksum that differs
from the tape's is held instead of reported, and at the next fight action the engine's state for that decision is
written again (same tape counters at both ends, so no ID moves). A difference still open when the fight ends (no
engine state left to write), or after 8 writes, is reported as the divergence it was. Test: each room's fight jumps
to its middle decision (`--cairn-measure-undo-load-jump=mid`, `-notrials` skips §8.9's trials, `-guard` arms the
guard), then plays to the next room with every check on.
- Clean to the room's end: 74 of 89, against 51 of 87 for the same jumps without the guard (§8.10). 87 jumps, 84
  checksum-equal at the target (the 3 others: LHDBKP9JATAT floor 4's self-settled choice, §8.11 step 3, and two more).
- 26 fights parted from the tape after the jump: 23 came back clean after 1–8 writes (11 after one); 92 writes in all,
  p50 0.4 ms.
- Still diverging (15): 3 rooms, the first fight of act 3 on every tape (floor 33), matched after one write but then hung
  after the turn's end (the enemies' turn never started; cause not found); 3 still differing after 8 writes; 2 where
  the tape has a hand choice the game didn't ask for (the write at the action before it doesn't recreate what the
  choice depends on); 1 deck checksum at the fight's end; the rest a difference after the fight's last action, with no
  engine state left to write.
- Inferred: most of what the writes repair is the state the loader doesn't write yet (combat history, power internal
  data, being added by another session); once those are written, fewer writes should be needed.
- The guard runs only after an engine load: step back with `--cairn-engine-states`, or the measurements. A normal
  replay is unchanged (the three full tapes replay clean).

**The act 3 hang (confirmed, run, `guard-33` and `guard-fwd`, Playback 0.9.72).** The first fight of act 3 hung on
all three tapes after a load: the game's turn loop died at the enemies' turn start with a null reference in
`SandpitPower.AllAffectedCreatures`, which reads the power's `Target`. The game sets `PowerModel.Target` when a monster
applies an instanced power ("used on instanced powers that each target a player"); the loader created the power without
it. It now sets the player creature as the target of an instanced power it creates on a monster, as it sets the
applier of a per-applier one. The three rooms play on clean; all 89: 77 clean to the room's end (from 74), 90 writes.

**The game's own room saves (step 5, confirmed, run, `stepback-g`, 4 rooms, 10 step backs each with the engine's saves
turned off, `--cairn-stepback-no-engine-saves`; Playback 0.9.72).** At each point the game would save (a replay runs
with saving off, but `RunSaveManager.SaveRun` is still called), the run's `ToSave(null)` is taken; on the room entry
that follows it is kept as a start point at the room's first record (the one after leaving the previous room, where the
engine's saves start). A step back starts from the latest of the game's saves and the engine's at or before the target
(the game's on a tie: its own resume path). This is §5.5's **G**: it needs no engine, so it covers co-op and modded runs,
but only for rooms entered in this session.
- 40 step backs: the first of each run had no earlier save in the session and fast-forwarded from the run's start or
  an older room (5.9–20.7 s); every later one started from a game save (p50 about 2.5 s).
- The engine's states loaded on top of the game's saves: every target with a reference checksum equal, except
  LHDBKP9JATAT floor 4's self-settled choice (3, as before).
- Not kept: a save with a finished room (the rewards after a fight: `pre_finished_room`); landing on a reward screen
  from such a save is the stretch goal.
- Not tested: a co-op run (the path is generic; the co-op replay plays every seat).

**Stepping back into a reward screen (the stretch goal; confirmed, run, `stepback-g`, windowed and headless, Playback
0.9.75).** The game saves when a fight ends, with the room finished (`RunSaveManager.SaveRun(preFinishedRoom)`,
`pre_finished_room` in the save), and a load of that save puts the run back on the fight's reward screen
(`NGame.LoadRun(state, save.PreFinishedRoom)`, which Playback's start from a save already calls). Step back keeps that
save too, as a start point at the record after the fight's CombatEnd boundary; `ReplayScript.StartingAt` accepts such a
start (`AfterFightEnd`), and the room entry the load raises again is not taken as the tape's next one.
- 4 runs of 2 step backs, each ending on a reward decision (a card reward, a potion), the replay then playing on through
  the rewards into the next room with every check on: 4 of 4 clean after two fixes below. Step back to a reward
  decision from the fight's end save: 1.8–2.4 s (from the room's start it replayed the whole fight).
- On screen: the fight's loot screen with what was left to take (gold and the relic taken, the card reward open).
- Not kept, because a replay from them parted from the tape (0VSKKWZQY9D2): the game's save at the end of an act's last
  fight (its boss: diverged when leaving the next act's Ancient event, while a replay from the engine's save before that
  fight is clean), and the game's room-entry save of an act's first room (the Ancient). Step backs there start from an
  earlier save and replay. Cause not found.
- The engine makes no such save (its saves are at room starts); a step back into the rewards of a fight the session
  hasn't passed still replays that fight (from its room start, with the engine's state at the fight's last action
  when the engine states are on).

### 8.12 Stage 2 continued: the combat history and power internal data (2026-12-06)

The question: §8.10 found that a forward load leaves out the fight's combat history (what this turn and this fight
did) and power internal data, and named them the next gaps by count. With both written, how many forward jumps stay
clean to the room's end, and is writing the history better than landing on the turn's first decision instead?

**Setup.** Engine fork `cairn/modifiers` at 1bb324f8 (from branch `cairn/combat-extras`, pinned in Playback 0.9.74).
Playback `CombatLoadHistory.cs` and `CombatLoadPowerData.cs`, called from `CombatLoader.Load`; still off unless the
measure flags (or step back's engine states) are given. Measurement flags: `--cairn-measure-undo-load-no-history`,
`--cairn-measure-undo-load-no-power-data` (to measure without each), and `--cairn-measure-undo-load-jump=turnstart`
(jump to the first decision of the middle decision's turn). The harness of §8.10 (`undo-load-fwd`: 89 room starts of
the three tapes, F → the fight's middle decision J, replay to the next room with every check on), run once per
variant, headless.

**What is written now (confirmed, code).**
- **Combat history.** The engine ports the game's `CombatHistory` as an event log (`sts2_core::event_log`, off by
  default). `RunManager::set_record_combat_history` arms it for each combat as the combat is installed, and the
  export carries the fight's rows in each state (`load.history`: `[round, side, kind, fields]`). On a forward load
  the loader keeps the live entries before the history's first card play, energy spend or potion (the fight's
  opening: the engine builds a fight's start-of-combat and turn-1 effects before its log is armed, and the live
  history at the fight's first decision holds exactly those) and adds an entry per engine row: card plays started and
  finished (with a `CardPlay` per play, so block and damage inside a play point at it), draws, discards, exhausts,
  generated cards, block gained, damage received, powers received, energy spent, orbs channeled, potions used and
  monster moves. Each entry's player turn numbers are set from its round. A backward load keeps §8.10's cut of the
  game's own history. Not written: afflictions, arrows shot and stars (not in the engine's log).
- **Cards in the history.** The log names a card by its id, not its instance. An entry points at a live card of that
  id (in the pile the event would leave it in, else anywhere in the fight, else a detached copy the player owns).
  Inferred: a reader that compares a card with itself (Fetch, Bolas, Thrumming Hatchet) can be wrong.
- **Power internal data.** The engine keeps one scratch `counter` per power and a `skip_next_tick` flag. A table maps
  the counter of 24 powers to the game's field: an internal-data field (Hardened Shell, Orbit, Automation, Panache,
  Dark Embrace, Juggling, Pale Blue Dot, Skittish, Hellraiser, Void Form, Yah), a private field (Surrounded's facing,
  Tender, Beacon of Hope) or a dynamic var (Slow, Cacophony, Withering Presence, Toric Toughness, The Bomb, Crimson
  Mantle, Inferno, Ennui, Thievery's gold, Monologue). The engine now also exports the power uids whose next duration
  tick is skipped (`load.skip_ticks`), written as `SkipNextDurationTick` (Ritual: `_wasJustAppliedByEnemy`). Not
  written: fields holding the attack or card being played (Vigor, Aim, Stretch, the card-to-amount maps of Afterimage
  and others): they are set only while a card resolves, and a decision is between plays. Sandpit's two private fields
  only place creature nodes on screen.
- **Two fixes that came with the history.** A card's cost can read the history (Coda: 2 less per melody this turn),
  so the cost fit of §8.9 now runs after the history is written; before, the game's own melody discount came on top
  of the fit (95 of 2,090 trials not checksum-equal, all on LHDBKP9JATAT). Art of War keeps "an attack played this
  turn" as its own flag, not in the history; it is set from the written history.

**Engine export (confirmed, run).** Arming the log changes no engine state: the three tapes' 3,046 states are
equal to those of the engine without it, apart from the new keys. Rows per state: mean 89–135, at most 447. The
whole-tape answer grows from 7–12.5 MB to 12–26 MB, engine time from 0.2–0.4 s to 0.4–0.8 s per tape. Engine tests:
3,406 passed (sts2-core, cairn-sim), one new (`combat_states`).

**Trials.** 2,089 of 2,090 loaded states checksum-equal (one card's cost on LHDBKP9JATAT, where the cost fit fails);
all 87 jumps checksum-equal at J.

**Forward jumps (confirmed, run; clean to the room's end, of 87 jumps).**

| Variant | Env | Clean |
|---|---|---:|
| Neither (as §8.10) | `hp-fwd-base`, `hp-fwd-h3-none` | 51 (59%) |
| Power data only | `hp-fwd-pd` | 55 (63%) |
| History only | `hp-fwd-hist` | 64 (74%) |
| **History and power data** | `hp-fwd-h3-pd` | **74 (85%)** |
| Turn start instead (no history written), no power data | `hp-fwd-turnstart` | 69 (79%) |
| Turn start, power data | `hp-fwd-turnstart-pd` | 74 (85%) |
| Turn start, history and power data | `hp-fwd-h3-ts-pd` | 76 (87%) |

- The history-only run (64) left out entries with no live model (cards the fight had lost, monster moves, potions).
  Writing them too (detached copies) took no further room clean: history and power data gave 68 either way before the
  cost-fit fix below, 74 after it.
- **History or turn start?** Inferred from the table: they measure the same (74 and 74 with power data). Landing at
  the turn start needs the game to play the turn's earlier actions after every load (slower, and the step back of
  §8.11 lands on any decision); writing the history needs nothing more. The history writer is the one kept; the
  `turnstart` jump stays a measurement mode.
- **With the guard of §8.11 step 4** (rebased on Playback 0.9.72 with its act 3 fix; `guard-fwd`'s flags, no trials):
  without the guard 77 of 87 clean with both pieces; with the guard 80 of 87 with both pieces, against 75 with
  neither. The guard's writes fell from 90 to 47 (`hp-g-none`, `hp-g-both`).
- Each variant ran once; §8.9 found runs not fully repeatable, so a difference of one or two rooms is noise.

**Backward jumps (confirmed, run, `undo-load-back`'s flags).** 30 of 85 clean without power data, 32 of 84 with it
(`hp-back-h3-none`, `hp-back-h3-pd`). The history doesn't apply (a backward load cuts the game's own history back).
Inferred: the rest is state the loader writes from J onto a run that stands at L, later in the fight (per-card values,
relic fields), as §8.10 said.

**What still differs (confirmed what, inferred why; the first differing field against a normal replay, with the
game's state at every decision, `hp-fwd-h3-pd-cont`: 12 rooms diverged in that run).**
- At no decision (4 rooms): the difference is inside a turn.
- Hand and piles (4): one is an Offering card the loaded run had Bound (an affliction) and the normal one didn't; the
  others are hands and discard piles after a later draw.
- A monster's Sandpit amount one lower after a Frantic Escape (2 rooms, floor 33 of 0VSKKWZQY9D2 and LHDBKP9JATAT).
  Confirmed (code, run): Frantic Escape raises only a Sandpit whose `Target` is the player, and the loader created the
  power without one; the 0.9.72 fix of §8.11 sets it, and both rooms replay clean on the rebased build.
- Player block (1), a monster's HP and moves (1, a monster called in), many fields at once (1, ER0ZY92QYFGU).
- What the loader doesn't write yet: the attack or card latched by a power inside a play, relic fields beyond the
  counter table and Art of War (Joss Paper's and others), stars, afflictions and arrows in the history, and the game's
  next choice ID where the game settles a choice by itself (the engine has no choice counter).

### 8.13 Stage 2 continued: relic fields, the engine's choice IDs, the Sandpit case (2026-12-06)

Three follow-ups from §8.12's list of what still differs. Engine fork `cairn/modifiers` at 922057cd (branch
`cairn/combat-extras`, pinned in Playback 0.9.76); Playback `CombatLoadRelicData.cs`, `CombatLoader.AdvanceIds`. Measured as §8.12, once per
variant: `undo-load-fwd`'s flags (logged choice IDs) and `guard-fwd`'s (§8.11 step 4: no trials, the guard on, choice
IDs not logged).

**Sandpit (confirmed, code and run).** The two rooms where a monster's Sandpit was one lower after the load (floor 33
of 0VSKKWZQY9D2 and LHDBKP9JATAT) diverged at a Frantic Escape, which raises only a Sandpit whose `Target` is the
player. The loader created Sandpit without a target; §8.11's 0.9.72 fix sets it, and both rooms replay clean since.

**Relic fields.** Relics that keep a turn's or a combat's state in a private field (or a property with a private
setter) were not written: only the relics with one saved counter or bool (§8.9's tables) and Art of War (§8.12) were.
`CombatLoadRelicData` writes 29 more from the engine's relic `counter` (already in the export), unpacked as sts2-core
keeps it:
- per turn: Kunai, Shuriken, Ornamental Fan, Kusarigama (attacks), Letter Opener (skills), Brilliant Scarf and
  Pocketwatch (cards; Pocketwatch also last turn's, in the counter's second byte), Rainbow Ring (a bit per type and
  one for "activated"), Mini Regent, Regalite, Music Box, Conductor's Baton, Demon Tongue (used this turn), Beating
  Remnant (damage this turn);
- per combat: Centennial Puzzle, Burning Sticks, Permafrost, Throwing Axe, Ruined Helmet, Vambrace, Unsettling Lamp,
  Pael's Eye, Red Skull, Belt Buckle (used), Pael's Legion (cooldown), Metronome (orbs channeled), Lava Lamp, Byrdpip.
- Not written: fields set only while a card resolves (Pen Nib's attack to double, Music Box's card, Vambrace's and
  Unsettling Lamp's triggering card) and the multiplayer-only ones. A property of the field's name is set where it has
  a setter, so the relic's own display update runs; the bare fields (Pocketwatch, Conductor's Baton, Demon Tongue,
  Pael's Legion) leave the relic's icon as it was.

**The game's next choice ID (confirmed, code and run).** The game reserves a player choice ID for each
`CardSelectCmd` call that gets past its combat-end guard, also when it settles the choice by itself (no more cards
than must be picked; `PlayerChoiceSynchronizer.ReserveChoiceId`), but not under Whispering Earring's selector. A tape
records only the choices the player made, so a load before a self-settled choice could not know whether it had
happened (§8.10, §8.11 step 3). The engine now counts them (`TurnEvents::choice_ids_reserved`): one per hand or pile
choice it opens (`CombatState::open_hand_choice`, which also settles the forced ones), one per hand or pile select
with nothing to pick, and at the two shortcuts seen on the three tapes (the Fool's select-from-discard, Hidden
Daggers' auto-discard). cairn-sim keeps the last recorded choice's `choice_id` and counts on from it; the export has
`load.next_choice_id`, and the loader sets it when no logged IDs are given.
- Equal to the game's next choice ID at all 2,229 combat decisions of the three tapes (offline, against the
  reference of §8.10); 2,193 before the two shortcuts were counted (Wah Ki and Hidden Daggers missing one each).
- Not counted yet: about 35–45 other content shortcuts that settle a select before calling the engine's choice
  functions (Purity, Brand, Burning Pact, True Grit, Armaments with one card, and others), none of which comes up on
  these tapes. A recorded choice puts the count right again.

**Forward jumps (confirmed, run, clean to the room's end, of 87).**

| Harness | Variant | Clean | Equal at J | Guard writes |
|---|---|---:|---:|---:|
| `undo-load-fwd` | 0.9.74 (§8.12) | 77 | 87 | — |
| `undo-load-fwd` | same build, relic fields off | 77 | 87 | — |
| `undo-load-fwd` | + relic fields | 78 | 87 | — |
| `guard-fwd` | 0.9.74 | 80 | 84 | 47 |
| `guard-fwd` | + relic fields + choice IDs | **82** | **87** | 31 |
| `guard-fwd` | + relic fields, choice IDs off | 80 | 84 | 44 |

- The engine's choice IDs make every jump checksum-equal at J without logged IDs (87 of 87, from 84) and save a
  third of the guard's writes.
- The relic fields took one room clean (0VSKKWZQY9D2 floor 46, the player-block difference of §8.12) and none
  the other way.
- Trials (`undo-load-fwd`): 2,089 of 2,090 checksum-equal, as before.
- Each variant ran once; a difference of one or two rooms is within run-to-run variation (§8.9).

### 8.14 In-room undo from in-memory copies, and the last fight's leftovers in a save (2026-12-06)

**In-room undo (confirmed, run, `stepback-copy`, `stepback-cpshot` windowed, `stepback`; Playback 0.9.77).**
`FightCopies`: before each fight action the replay issues, with the game idle, §8.2's in-memory copy of the model is
taken (current fight only, at most 80; replays a person watches, and checks that measure step backs). **Back** to a
decision of the current fight that has a copy writes it back in place, rebuilds the screen and moves the cursor there,
without the main menu or a room load (`ReplayController.RequestRewind`; not while the game is inside an action, waiting
for a choice).
- 6 rooms, 10 fight decisions played, then 8 step backs inside the fight, then playing on to the next room with every
  check on: 6 of 6 clean, 33 step backs from copies.
- 19 rooms, 8 played, then 15 step backs (copies inside the fight, then the restart of §8.11 across rooms): 93 step
  backs from copies, 93 of 93 equal to a normal replay's checksum at the target; time from the request to the pause
  p50 41 ms, max 126 ms headless (the write-back itself 0.4–3 ms, the screen 9–22 ms).
- Two fixes found on the way:
  - The copy skipped every type in `MegaCrit.Sts2.Core.Localization`, which includes a model's dynamic variables:
    `ImpaledPower.HitCounter` lives there and the state checksum doesn't cover it. After a write-back the checksum was
    equal, but the next Ki Whip dislodged the Fool's arrow early (0VSKKWZQY9D2 floor 12). `DynamicVars` are copied now.
  - The write-back is repeated (up to 4 times, 5 frames apart) until the model's checksum equals the copy's, so an
    effect still running from the decisions after the copy can't change it afterwards.
- The screen: a creature present before and after keeps its node (the game only frees a node when its creature has
  died, so making the nodes again left two of each): its power icons are matched to its powers (the container's own
  applied/removed handlers, which a write-back doesn't raise), power amounts and intents are refreshed, and the combat
  state's change event is raised for the health bars and energy counter; creatures that came or went, the hand, the
  pile counts and the end-turn button go through `CombatLoader.RefreshScreen`. Windowed, two rooms, 3 step backs each:
  one node per creature, hand, powers, intents, energy and "End Turn N" as at the target.

**The last fight's leftovers in a game save (confirmed, run, `stepback-rs`, `stepback-f35`).** The game keeps each
player's combat state (turn number, energy, stars) after a fight until the next one, and the state checksum reads it;
its save doesn't hold it (the engine's saves carry it as `cairn_player_combat`, §5.4). The game's own saves that step
back keeps (§8.11) now get the same key from the live state. A save with the fight finished needs it again after the
load, because entering that room sets the player's combat state up again (`RunSetup`). Without it a replay from a
fight's end save differed when leaving the next room (0VSKKWZQY9D2 #356, a rest site: energy 0 against 3, turn 1
against 4), found with a field diff of the checksummed state of two replays (`--cairn-measure-dump-checksum=N`).
- This was also the act-boundary divergence of §8.11 (leaving the next act's Ancient event): with the fix, a replay from
  the act 2 boss's fight-end save runs to the end of the tape clean (701/701), and a step back into the Ancient's room
  from its room-entry save plays on clean. Both saves are kept again.
- Also fixed: a step back's engine load was allowed for a decision on the fight's reward screen (the engine keeps a
  state there), which can't be loaded as a fight (0VSKKWZQY9D2 #1245); the same-fight check now stops at the fight's end.
- Measurement aid: at the first differing checksum the run's ID counters are tried one at a time, ±1 and ±2, and the
  one giving the tape's checksum is logged (`counters` line); here none did, which pointed away from the counters.

### 8.15 A load past a death: the room's reward state (2026-12-06)

**The case (confirmed, run).** A step back on ER0ZY92QYFGU floor 14 (the Gremlin Merc fight; §8.14's step-back test,
`stepback`) loaded the engine's state for #849 at #753 and diverged at #856: "no Gold reward on screen". Reproduced on
its own (`gm-last`: the room, jump from the fight's first decision #753 to its last, #851). The tape's reward screen
has two gold claims: 15, the room's gold, and 60, the stolen gold the Fat Gremlin's Heist hands back when it dies
(`HeistPower.BeforeDeath` → `CombatRoom.AddExtraReward`, a gold reward marked stolen back). The load lands after
that death, so the game never runs it and the room has no such reward.

**What is written now (confirmed, code).** Engine fork `cairn/modifiers` at 5448454b (pinned in Playback 0.9.78)
exports `load.heist_recovered_gold` (the engine's `heist_recovered_gold`) and `load.escaped` (monsters that fled: HP 0
with an escape as their last move). `CombatLoadRoomState` writes, on every load:
- the room's stolen-back gold rewards, replaced by one of the engine's amount;
- `CombatState.EscapedCreatures`, which sets the share of the room's gold (`EncounterModel.CalculateGoldProportion`;
  a monster that came and went after the live decision gets a detached creature of its kind);
- the Gremlin Merc fight's "gold was stolen" flag, from a dead monster still holding Thievery gold.
- Not written: The Hunt's extra card rewards and Swipe's returned card (also added at a kill), which the room's extra
  rewards can't tell apart from an event fight's own. None of the three tapes has an escape.

**Results (confirmed, run, Playback 0.9.78 with engine 5448454b).**
- The floor-14 jump: clean to the room's end (`gm-last-fix`); with the new writer off
  (`--cairn-measure-undo-load-no-room-state`), the same divergence at #856 (`gm-last-off`).
- No change elsewhere: `guard-fwd`'s flags 82 of 87 clean, `undo-load-fwd`'s 78 of 87, every jump checksum-equal at
  its target (`rs-g-all`, `rs-fwd-all`).

### 8.16 The engine's save at a fight's end: stepping back into rewards the session hasn't seen (2026-12-06)

**Where the game saves (confirmed, code).** `CombatManager.EndCombatInternal` (v0.114.0) runs `Hook.AfterCombatEnd`
and `Hook.AfterCombatVictory`, sets the room's turns taken, marks the room pre-finished and saves
(`SaveManager.SaveRun(room)`) before the rewards screen generates the room's rewards. The save's `pre_finished_room`
holds the room type, the encounter, `is_pre_finished`, the gold proportion (`reward_proportion`), the rewards added
during the fight (`extra_rewards`: a thief's returned card, Heist's gold) and the encounter's custom state, not the
rewards themselves: a load rolls them again from the save's RNG.

**The engine (fork `cairn/modifiers` 86ffc553).** `RunManager` keeps a copy of the run at that point
(`set_keep_at_combat_end`, `run_at_combat_end`: after the victory hooks, before the reward roll; not for a fight
launched from an event). `cairn_sim_call("fight_end_save", {rows, record, game_version, history?})` drives the tape to
the CombatEnd right before `record` and builds the save from that copy with the room history through the fight's
floor and `pre_finished_room` filled in; gold handed back is written as the game writes it, any other extra reward (a
returned card, The Hunt's cards) refuses the save. Test: `tests/fight_end_save.rs` (fixture `first-floors.jsonl`).

**Playback (0.9.79).** A step back whose target is on a fight's reward screen asks the engine for that save when the
session has no later save of its own, and starts there (`SimSeek.TryFightEndAsync`). A save the game fails to load
(seen once, while the encounter was missing from the first version) makes the step back go again from the run's start.

**Checked (confirmed, run).**
- Field diff against the game's own fight-end saves (0VSKKWZQY9D2 #433, ER0ZY92QYFGU #743, LHDBKP9JATAT #169):
  equal apart from what the engine's room-start saves already differ in (the room history's detail, the act's
  starting point in the visited points, `is_custom_game`, `events_seen`, the saved map) and a rounding of the potion
  odds.
- Two more differences, harmless after a load (confirmed, code; diff of 0VSKKWZQY9D2 #433 and #602 and ER0ZY92QYFGU
  #1221, 2026-12-06):
  - **The shared relic grab bag's `ancient` and `event` lists** (for example RELIC.VERY_HOT_COCOA, RELIC.LOOMING_FRUIT,
    RELIC.FRESNEL_LENS) are missing from the engine's save. The game fills them only because
    `RelicGrabBag.Populate(IEnumerable<RelicModel>, Rng)`, which `RunManager` uses for the shared bag, doesn't drop the
    Event and Ancient rarities as the player's `Populate(Player, Rng)` does. Nothing reads them: the shared bag is pulled
    only in `TreasureRoomRelicSynchronizer.BeginRelicPicking`, with `RelicFactory.RollRarity` (Common, Uncommon or Rare),
    and `GetAvailableDeque`'s fallback goes Shop → Common → Uncommon → Rare → none, never to Event or Ancient. Every other
    use of the shared bag is `Remove` (a no-op on a list that isn't there) or the multiplayer sync. `Contains` and
    `HasAvailableRelics` are called only on the player's bag, whose save has no such lists in either save. The
    lists' contents don't feed any RNG, so later relic rolls are the same.
  - **`props` with `CardsExhausted` 0 on a Joss Paper** (ER0ZY92QYFGU #1221, `players[0]/relics[1]`). The property is
    `[SavedProperty(SerializationCondition.SaveIfNotTypeDefault)]`, so the game leaves out 0. Loading it sets the
    property to its default, and the setter's status check (`CardsExhausted == ExhaustAmount - 1`) gives Normal, as
    a relic with no props has. The game's next save leaves it out again.
- `stepback-g` (4 rooms, two step backs each, ending on a reward decision, then playing on to the next room): 4 of 4
  clean; every reward target started from the engine's fight-end save, the first step back of a session in 1.4–4.1 s
  (it fast-forwarded from the run's start before, 6–28 s).
- `stepback` (19 rooms, 8 played, 15 step backs) on the final build (engine 86ffc553 from the fork's CI, with 0.9.78's
  gold fix): 19 of 19 clean; 255 step backs, 56 from the engine's fight-end saves; every target with a reference checksum
  equal (copies 93/93, engine loads 59/59). The three full tapes replay clean.

### 8.17 Back from a user's first hand test (2026-12-06, Playback 0.9.80)

Found by hand in a windowed replay (all eight tests of the plan passed with no divergence) and changed:
- **No main menu.** A step back across rooms loads the save in place, as the game's own debug load of a dropped save
  does (`FileDropHandler`: `RunManager.CleanUp`, then `NGame.LoadRun`), instead of returning to the main menu (its fades,
  its music, its asset preload). The main menu stays as the fallback when the load in place fails. Headless: a step back
  across rooms p50 2.0 s (from 2.5–2.8 s), the act change after a boss 3.5 s (13 s before, below).
- **A still of the screen** covers a step back until the new state is up (`ScreenCover`), so a load's half-built screen
  isn't seen.
- **The turn banner** ("Player Turn N") shows when a step back lands in another round, as the game shows it at a turn's
  start (`NPlayerTurnBanner`).
- **A rest site's Smith looped**: the replay starts the Smith (#1327) early because the card choice before it (#1326)
  belongs to it, so a Back "to the Smith" landed with the forge done, and the next Back went there again. An input started
  early and its choice are one Back now, at the choice.
- **The act change after a boss replayed the whole boss fight** (0VSKKWZQY9D2 #1251, the next act's map vote): the search
  for a fight's end save stopped at the act change's room boundary. The last fight's end before the target is a start now,
  whatever room lies between; the latest start wins.
- **Back during autoplay** started the room again (the game was inside an action); it now pauses first and lets the
  replay reach its next decision, where the in-memory copy can be used.
- **Backs inside a fight the replay arrived in by a step back** started the room again each time (no copy of the earlier
  decisions); a copy is taken at the fight's first action before the engine's state is written, and a Back to an earlier
  decision writes that copy back and the engine's state on top, in place.
- **The main menu's music kept playing** after a seek from the tape browser: a start from a save now stops it, as the
  game's Continue does.
- The panel's buttons are in two rows (Take over and Quit had gone off screen).

Checked: `stepback` 19 of 19 clean (255 step backs; 143 from copies or in place, all checksum-equal; engine loads 19/19),
`stepback-g` 4 of 4, the three full tapes clean.

Answered: rejected potion claims (a full belt) are on the tape as separate claims because the player clicked them; the
replay replays them as recorded, and a Back stops at each. Next: in-memory copies on the reward screen (and later events
and shops), with the screen's buttons rebuilt from the restored reward set, so a Back there needs no load.

### 8.18 In-memory copies on a fight's reward screen (2026-12-06, Playback 0.9.82)

A Back on a won fight's reward screen loaded the fight's end save (§8.16) and fast-forwarded: 1.8–2.4 s, against
about 40 ms for a Back inside the fight (§8.14). The reward screen now keeps copies too.

**Copies.** Before each decision after a fight's end in the same room (a reward taken, a card reward's pick, a potion
discarded, the decision that leaves the room), with the game idle at the replay's gate, the run is copied as in the
fight (`Memento`). They go in the same per-room store as the fight's copies (`FightCopies`, cleared on room entry, at most
80), so one room has copies from its first fight decision to its last reward. Idle there means: no game action running,
the reward screen on top of the overlays, and no reward button disabled (a button is disabled while its reward is being
taken). The screen comes up after the fight's victory animation, which the replay doesn't wait for, so a reward decision
waits up to 5 s for it; the decision that leaves the room waits only when a reward screen exists (a fight without rewards
has none).

**What the copy must hold.** The rewards set is reachable from the copy's roots while it is open (the
`RewardsSetSynchronizer` keeps it on its per-player stack), but once every reward is taken the synchronizer drops it and
only the screen holds it; the copy adds the screen's set as a root. A set's completion source (`TaskCompletionSource`) is
not copied (§8.2 skips them): after a write-back past the last reward, the set is back on the stack with a completed
source, and taking that reward again would complete it twice, which throws. Such sources are replaced by new ones;
nothing awaits the old one (`CombatRoom.OfferRoomEndRewards` starts each offer with `TaskHelper.RunSafely`).

**The screen.** `NRewardsScreen` builds its buttons once, in `_Ready`, from its set, and removes a button when its reward
is taken. After a write-back, on the same screen node (the room's flow and the replay hold it), the buttons are removed
and made again from the set as `_Ready` does: one `NRewardButton` (or `NLinkedRewardSet`) per reward not yet taken
(`SuccessfullySelected` false), connected to the screen's `RewardCollectedFrom` / `RewardSkippedFrom`. A screen that had
completed (every reward taken: window faded, backstop hidden, the proceed button set to Proceed, `IsComplete`) is opened
again. A card reward's pick screen open over it is answered with a skip and closed first (at the gate it isn't open: the
replay opens it when it performs the pick). The top bar follows the player's events, which a write-back doesn't raise:
gold, health, the deck's count, the potion belt (per slot) and the relic bar are set from the player.

**Back from the rewards into the fight** stays a room load (the fight's end save or the room's entry save, then the
engine's state for the target, §8.11): the fight is over, and a copy from before its last action can't make it run
again. The fight's turn loop (`CombatManager.StartCombatInternal`, an async loop awaiting each turn's end signal) has
returned; the combat end has run its hooks, the fight's history was cleared, the room marked pre-finished and saved, the
combat UI animated out and the creatures' nodes removed. A write-back would put the model in the fight with nothing
driving its turns; restarting the loop at a player turn would mean copying the game's private turn loop, and the combat
UI, the hand and the creature nodes would all have to be made again. The room load for that one Back takes 1.8–6.6 s
(below); every Back after it inside the fight is from copies or in place again (§8.17).

**Checked** (Back chain started at the room's last decision on the reward screen, `--cairn-measure-stepback-from-rewards`,
then playing on to the next room):
- `stepback-g` rooms (4, 5 Backs each, windowed with `--cairn-measure-stepback-shot`): every reward-screen Back from a
  copy, checksum-equal to the copy; the screens rebuilt as the game shows them (gold, potion, stolen-back gold and card
  rewards, the belt and gold counter following); all 4 play on clean to the next room.
- `stepback` (19 rooms, 8 Backs each from the rewards): 58 reward-screen Backs, all checksum-equal to their copies;
  with the earlier reward-screen Backs (`stepback-g`) 68 in all, p50 23 ms, p90 67 ms, max 142 ms (a room load: p50
  2.5 s). 17 of 19 play on clean. The 2 others (LHDBKP9JATAT floors 12 and 14) diverge later in the chain, inside the
  fight after the room load: a Back to a choice made inside an action, then one to the action before it, written in
  place from the engine's state (§8.17), which leaves out combat history entries; the game then doesn't ask for the
  choice, or the turn never ends. The load cleared every copy (a new replay), so the reward copies play no part; a
  follow-up for the in-place engine path.
- `stepback` with the earlier flags (in-fight start, 15 Backs after 8 decisions): 19 of 19 clean, the same 255 Backs as
  in §8.17, 186 now from copies (143 before; the 43 more are reward-screen copies), all checksum-equal.
- The three full tapes with copies on in every room and two reward-screen Backs at the first: 3 of 3 clean; and plainly
  (copies off): 3 of 3 clean.

Not covered: a reward screen that isn't a combat room's (a rest site's or a shop's rewards, an event's), events and shops
themselves; a Back there still loads the room.

### 8.19 The engine's fight-end save writes The Hunt's cards and a thief's returned card (2026-12-06, Playback 0.9.83)

**The change (confirmed, code).** §8.16's engine refused a fight-end save when the fight had added a reward other than
Heist's gold. Engine fork `cairn/modifiers` 1e5fdc71 writes the room's `extra_rewards` in full, in the order the game
populates them on load (`RewardsSet.WithRewardsFromRoom`; gold and card rewards read the rewards RNG as they do, so the
order is the engine's own, `populate_fixed_extra_gold_rewards`):
- Heist's gold handed back (stolen back), as before;
- one card reward per Fatal kill of The Hunt, as `CardReward.ToSerializable` writes the reward `TheHunt.OnPlay` adds
  (`CardReward(CardCreationOptions.ForRoom(owner, roomType), 3)`): the character's card pool (`CARD_POOL.<CHARACTER>_CARD_POOL`),
  source `encounter`, the room's rarity odds, 3 options;
- Royalties' gold, now not marked stolen back;
- one `special_card` reward per card a thief returns (`SwipePower.BeforeDeath`): the whole card (upgrade, enchantment,
  props) with the floor it first joined the deck, and the `ENCOUNTER.THIEVING_HOPPER_WEAK` description the game sets.
Only rewards queued on the run outside the fight still refuse the save. No mod's keys are written. Test:
`save::tests::fight_extra_rewards_follow_the_game`.

**Checked (confirmed, run, env `fightend-swipe`).**
- Field diff against the game's own fight-end saves with a returned card (0VSKKWZQY9D2 #602 WAH_BLAST,
  ER0ZY92QYFGU #1221 ACROBATICS): `extra_rewards` equal apart from a key an installed mod writes; the rest differs only
  where §8.16's saves already did.
- Back from the room after each of those fights into its rewards: the Back that crosses onto the reward screen starts
  from the engine's fight-end save ("(fight's end)", 0.7–1.4 s to load, the Back 1.0–3.7 s; it replayed the fight
  before, 2–6 s); later Backs on that screen come from §8.18's copies. Playing on was clean to the next room on both
  tapes, on 0.9.81 and on this build.
- None of the three tapes has The Hunt: its card reward is checked by the unit test and the game's code only.
- Seen in passing, not changed: a Back into the fight itself on 0VSKKWZQY9D2 (#597, an engine combat load) still loses
  the returned card (§8.15's room-state writer doesn't write it), and the replay stops at #605.

### 8.20 Thieves, escapes and self-settled choices on more tapes, older builds included (2026-12-06, Playback 0.9.84)

The three tapes of §8.9–8.19 have no Thieving Hopper steal before a load, no escape, and few selects the game settles
by itself. Existing tapes that do (found by the played-runs survey, `tape-survey.md` in the shared notes): three
v0.114.0 tapes (2Q8ER2S6B9XM, ERFLJ51GL2PP, N5WQALPVD6BR) and, for what no v0.114.0 tape has, eleven v0.111.0 tapes.
Engine fork `cairn/modifiers` at 8edd05e8 (pinned in Playback 0.9.84).

**References.** Each tape replayed whole in a fresh game of its build with the game's state dumped at every combat
decision (`sw-ref`: 3 of 3 clean; `old-ref-111`: 11 of 11 clean). Three v0.113.1 tapes of the survey were re-recorded
in another env's profile and diverged at their first fight's end in a fresh profile (the player's Rewards RNG, 61 to
72 recorded): not used.

**The game's choice IDs (confirmed, run, offline against those dumps).** The engine's count (§8.13) missed, on the
v0.111.0 tapes, the selects these cards settle by themselves: Cosmic Indifference (19 decisions), Begone, Charge,
True Grit, Armaments, Photon Cut, Seeker Strike, Secret Weapon and The Hermit; and it went on counting through a
resume, after which the game counts from 0. Now counted, each after the game's combat-end guard: those cards'
shortcuts, the put-back-from-hand helper (one card in hand), the draw-to-hand select helper, Armaments' two-or-more
path (opened without the engine's choice funnel), and a resume (the tape loader's undo of the resumed rows dropped the
tape's Session row; it now adds one, and cairn-sim counts from 0 there). The base is kept per fight, not per floor
(between fights the engine still holds the last one).
- Equal to the game's next choice ID at 11,419 of 11,421 combat decisions of 17 tapes (v0.111.0 and v0.114.0; the
  three tapes of §8.9 included). The 2 left follow a Havoc auto-play.

**Swipe (confirmed, code and run).** A Thieving Hopper's steal takes the card out of the fight
(`CardPileCmd.RemoveFromCombat`) and out of the run deck (`CardPileCmd.RemoveFromDeck`), both through
`RemoveFromState`; `SwipePower.BeforeDeath` puts it back when the thief dies. A load after the steal skipped it: the
deck checksum differed at the fight's end. The engine now exports `load.swipe` (thief uid, the stolen card's uid as in
`card_ids`, given back or not), and `CombatLoadRoomState` sets the thief's `SwipePower.StolenCard` and takes the cards
out as the steal does. A rewind to before a steal puts the deck card back at the deck's end (its place is not known).
Inside a fight a given-back card can't be reached: the Hopper fights end with its death.

**Loads in those rooms (confirmed, run, jumps to the fight's last and middle decision, `undo-load-fwd`'s other
flags).**

| Room | Case | Last | Middle |
|---|---|---|---|
| 2Q8ER2S6B9XM floor 19 | Hopper steal, load after it, Hopper killed | clean (was: deck checksum at the fight's end) | clean |
| ERFLJ51GL2PP floor 19 | same | clean (was: same) | clean |
| N5WQALPVD6BR floor 22 | same | differs at the kill | differs at the kill (load before the steal) |
| ERFLJ51GL2PP floor 9 | Fat Gremlin escapes (§8.15's escapes) | clean | clean |
| N5WQALPVD6BR floor 11 | Fat Gremlin killed, 60 gold back (§8.15) | clean | differs at #358 |
| 2Q8ER2S6B9XM floor 6 | Gremlin Merc fight | differs at #147 | differs at #132 |

- Not found: N5WQALPVD6BR floor 22 differs at the kill also when the load is before the steal, so it is not the
  stolen card; 2Q8ER2S6B9XM floor 6 has the Sneaky and Fat Gremlins in the other order after the load.

**On v0.111.0 (confirmed, run, Playback built for v0.111 with the same loader, `o111-last`, `o111-mid`, 13 rooms).**
- Clean after a load at both decisions: Shuriken (14_10_2026_1P floor 11), Charge (5BQ4H4HN08VR floor 28), Armaments
  (P8XD0G5B7FMD floor 31).
- The Hunt (NMNC7U0MFERB floor 24): clean with the load before the kill; with the load at the last decision before it,
  the loaded state's checksum differs and the replay at the kill. Photon Cut (Q2KTXBGM3L8N floor 43) and Seeker Strike
  (ZY3Z4DM04F41 floor 17): differ after the load.
- Three rooms (the Hopper flee, LB8XDS1UKDKM floor 20; ST60VAQ1W5RV floor 45; 96Q473680MAC floor 42) differ right after
  the room's start, before any load: the engine's room save on v0.111.0, not the loader. Kunai and Letter Opener's
  rooms had no fight load (no fight decision there).
- Inferred: an older build's tape tests the same game code where it did not change (The Hunt, selects, relics), but
  start files made for v0.111.0 are not all sound, so a v0.114.0 tape is the better test where one exists.

### 8.21 In-memory copies in rest sites, shops and events (2026-12-06, Playback 0.9.86)

The reward screen's copies (§8.18) extended to the other rooms outside a fight. Before each decision in a rest site, a
shop or an event, with the game idle at the replay's gate, the run is copied into the room's store; a Back to a decision
of the same room writes the copy back and rebuilds the room's screen on the same room node. `RoomScreens` says which
kind the room is, when it is idle, what of its screen to note with a copy, and how to rebuild it.

**What a copy must hold here.** The rooms' state is not all under the run state: a rest site's options are on the
`RestSiteSynchronizer`, a shop's stock on the `MerchantSynchronizer`, an event's page and pending option tasks on the
`EventSynchronizer`. Copies taken outside a fight add those (and the reward, one-off and treasure relic synchronizers)
as roots. The state checksum covers none of them, so the first try passed its checksums and still diverged (a card
bought again "not for sale", a Smith that never asked for its card). Completion sources (§8.18) are now handled for all
copies alike: the copy notes each `TaskCompletionSource` it passes and whether it had completed, and after a write-back
one that has completed since is replaced by a new one. That covers the rewards set's and the rest site's
(`PlayerRestSite.completionTaskSource`: choosing an option after it completed throws).

**Idle.** No game action, no screen open over the room, and the room's own work done: a rest site's option buttons all
enabled, or its proceed button enabled (after an option, once the option's effects end); a shop with no purchase in
flight; an event whose option tasks (`EventSynchronizer._pendingOptionTasks`) have all completed and whose page shows
its options. A decision taken while the room isn't idle gets no copy; a Back to it loads the room as before.

**Rest sites.** The room's own `UpdateRestSiteOptions` makes the option buttons again from the restored options. The
choices are shown again, the proceed button and map travel turned off while options remain, and the fire lit again: the
room puts it out when the last option is used (`ExtinguishFireIfAble`: the lighting hidden, the characters greyed, the
flame glow set on animation track 1, the campfire music changed), so the lighting is shown, the characters' colour put
back, track 1 emptied and the music track updated. Effect nodes a later option added to the room (a rest's smoke and
desaturation) are taken away: the room's children are noted with the copy. A Smith (or any option whose card choice the
replay starts early, `StepBack.EarlyChoice`) is one Back with its card choice: the target is the choice, and its copy is
taken before the option starts.

**Shops.** Each slot of the merchant's rug draws itself from its entry (`NMerchantSlot.UpdateVisual`), and the entries
are restored in place. But a bought card's slot hides itself and a used card removal locks itself (`_isUnavailable`, its
"used" animation), so the copy notes each slot's visibility, mouse and focus modes, its own plain fields and the
animation its players had; after a write-back these are put back, an animation started since is reset to its first
frame, and the slot redraws.

**Events.** In the game's standard event layout, the room's own `RefreshEventState` sets the description and the option
buttons from the restored event; effects added to the layout's effect container since the copy are taken away. Not
rebuilt (a Back there loads the room): a custom event screen (`ICustomEventNode`: Crystal Sphere, the Fake Merchant's
shop) and an event's fight (`NCombatEventLayout`).

**Not covered (a room load, as before):** a choice made inside an event option (Self-Help Book's card pick: the option's
task is still waiting, which a copy can't hold); a rewards screen a rest site, a shop or an event offers (Wuppy's potion,
Tiny Mailbox: the overlay isn't rebuilt); and the decisions before one of those in the same room, since a chain of Backs
stops there. An event's portrait or layout changes made by its own code are not undone (none seen in the tapes).

**Checked** (`--cairn-measure-stepback-rooms`: at the decision that leaves each room, up to 6 Backs through that room's
own copies, then play on through the room again; the three full tapes):
- 327 Backs from in-room copies, all checksum-equal to their copies: 273 on reward screens, 24 in rest sites, 20 in
  shops (one with a card removal), 10 in events. Write-back and screen: p50 14–19 ms by kind, max 136 ms; from the
  button to paused p50 21 ms, p90 79 ms.
- All 3 tapes play on clean to their ends, every recorded state checksum equal (ER0ZY92QYFGU: 1425 of 1425).
- Windowed (`--cairn-measure-stepback-shot`, 0VSKKWZQY9D2 and ER0ZY92QYFGU; for a shop the shot opens the merchant's
  rug): rest sites with their options and the fire lit again, shops with bought cards and relics back in stock and the
  prices' colours following the restored gold, a used card removal available again (ER0ZY92QYFGU #3144), events with
  their options again.
- `stepback` (19 rooms, earlier flags): 19 of 19 clean, all reference checksums equal.

### 8.22 The open cases of §8.20: combat IDs of spawned monsters, orb nodes (2026-12-07, Playback 0.9.87)

**Spawned monsters' combat IDs (confirmed, code and run).** A tape aims a card at a creature by its combat ID
(`NetPlayCardAction.targetId`), which `CombatState.CreateCreature` hands out in creation order. The Gremlin Merc's
death makes the Fat Gremlin before it adds the Sneaky Gremlin to the fight (`SurprisePower.AfterDeath`), so the fight's
order is not the creation order; the loader made the monsters spawned since the live decision in the fight's order,
and a card aimed at the Sneaky Gremlin hit the Fat one (2Q8ER2S6B9XM floor 6, load at the middle decision). It now
makes them in the engine's uid order, which is the game's creation order. A monster spawned and killed since the live
decision is made too, for its ID, but left out of the fight: without it every later monster's ID was one low, and the
game waited for a creature that never came ("Timed out waiting for creature with target index 3", load at the last
decision).

**Orb nodes (confirmed, code and run).** Evoking an orb finds its node (`NOrbManager.EvokeOrbAnim`, which throws when
there is none); an orb the loader made had none, so the action that evoked it stopped there: Tempest after a load
channelled nothing (N5WQALPVD6BR floor 22) and Meteor Strike, played by Uproar, likewise (floor 11).
`CombatLoadOrbNodes` rebuilds the player's orb nodes from the loaded queue, one per slot. The loader also sets the
orb slots (`OrbQueue.Capacity`) from the engine's `orb_slots` before the orbs (not the cause here: no slot difference
was logged).

**Results (confirmed, run, the six rooms of §8.20).** Clean to the room's end with the load at the
last decision 6 of 6 (was 5 of 6, then 4 of 6) and at the middle decision 6 of 6 (was 4 of 6).

**No change elsewhere (confirmed, run):** `undo-load-fwd`'s flags 79 of 87 clean (78 before), every jump
checksum-equal at its target (`rs2-fwd-all`).

**v0.111.0 (confirmed, run, trials: every later decision of the fight loaded and compared, `o111-trials`).** Seeker
Strike's room 31 of 31 and Photon Cut's 28 of 28 loaded states checksum-equal; The Hunt's room 10 of 18 (Shivs in the
exhaust pile have Exhaust and Retain in the game, Exhaust only after the load: a Retain given to the card from outside
is not written) and Armaments' room 21 of 36 (a card the loader made again has no "floor added to deck"). Not fixed.

### 8.23 A load past a Fatal kill of The Hunt: its card rewards (2026-12-07, Playback 0.9.88)

**The case (confirmed, code).** `TheHunt.OnPlay` (v0.114.0, `MegaCrit.Sts2.Core.Models.Cards/TheHunt.cs`) adds a card
reward to the room for each Fatal kill: `CombatRoom.AddExtraReward(owner, new CardReward(CardCreationOptions.ForRoom(owner,
roomType), 3, owner))`, and applies `TheHuntPower` (a counter shown on the player, no behaviour). A combat load past
such a kill skips it, so the room's reward screen lacks those rewards; §8.15 and §8.19 left this open for loads (the
engine's fight-end save already writes them).

**The change (confirmed, code).**
- Engine fork `cairn/modifiers` 8ea26722: each `combat_states` row's `load` has `hunt_card_rewards`, the engine's
  `combat_log.extra_card_rewards_this_combat` (one per Fatal kill so far this fight).
- `CombatLoadRoomState` brings the room's Hunt rewards to that count, after Heist's gold: missing ones are added at the
  end of the room's extra rewards, as the kill adds them; extra ones (a load to before a kill the live fight played)
  are taken from the end, and leave the player's `RelicObtained`, which a `CardReward` joins when it is made
  (`CardReward.cs`: a claimed one leaves it).
- Which rewards are The Hunt's: a plain `CardReward` whose `ToSerializable` matches `ForRoom` for the room with 3 cards
  (the character's pool, `encounter`, the room's rarity odds). No other game code adds such a reward to a fight's room:
  the other `AddExtraReward` callers add gold (`HeistPower`, `RoyaltiesPower`), a card removal (`ForbiddenGrimoirePower`),
  a special card (`SwipePower`), and the events that start a fight (`EventModel.EnterCombatWithoutExitingEvent`:
  Battleworn Dummy, Dense Vegetation, Fake Merchant, Punch Off, The Lantern Key) add relic, potion and special-card
  rewards. Inferred: a mod that adds the same card reward to a fight would have it counted as The Hunt's.
- Tests: engine `combat_dump::tests::hunt_card_rewards_count_the_fatal_kills` and the fixture rows
  (`tests/combat_states.rs`, 0 in every row); Playback `HuntRewardsTests` (the match, adding, a rewind's removal).

**Not checked in a game run.** No tape has a load past a Fatal kill of The Hunt. The two tapes with a kill (the played-runs
survey, both v0.111.0) both end the fight with the kill, so no fight decision follows it:
- NMNC7U0MFERB floor 24: the kill finishes the fight's last enemy (#1394).
- 04_10_2026_1P floor 7, a Big Game Hunter daily (confirmed, run, env `hunt-daily`): the engine plays the run, and a seek
  by simulation to floor 7 replays clean. The Hunt played from #552 kills at #553 and ends the fight. The engine's count
  is 1 only from #557 on, which are the reward screen's choices. A forward jump from #463 to #552 does not reach the
  kill. On 0.9.88 that load wasn't checksum-equal, and the replay diverged at #553: the loader's Shivs lacked
  v0.111.0's Retain from Phantom Blades. Fixed in §8.26; since then the jump is equal and the room plays clean through
  the kill.

The writer's adding and removing are checked by the unit tests and the game's code only.

**Checked (confirmed, run, with engine 8ea26722: on 0.9.86, and again on 0.9.88 with §8.22 under it, same results).**
- `stepback` (19 rooms, flags `--cairn-measure-undo-room`, `--cairn-measure-stepback=15`, `-after=8`; own env
  `hunt-stepback`): 19 of 19 clean; 33 engine loads, the 19 with a reference checksum all equal, none differing.
- The three full tapes (`hunt-regress`): 3 of 3 clean.
- NMNC7U0MFERB floor 24 on v0.111.0 (`hunt-o111`, §8.20's `o111-last` flags): the load at #1393 (no kill yet, count 0)
  then differs at the kill, #1394, with the same checksums as before the change (§8.20; not this writer).
- `check-all-targets`: v0111, v0113, v0114 OK.

### 8.24 Back inside a fight after a room load, and while paused at a choice (2026-12-07, Playback 0.9.89)

Found by §8.18's chains that start on the reward screen (`--cairn-measure-stepback-from-rewards`): 2 of 19 rooms
(LHDBKP9JATAT floors 12 and 14) diverged later in a chain, inside the fight after a room load. Two causes, both fixed:
- **A write-back at a choice inside an action.** The replay pauses at a card choice made inside an action (a pick from
  the hand) with that action suspended; the action executor doesn't count it as running, so a Back there wrote a copy
  back under the suspended action, and the turn never ended (#910). No copy is written back there now: that Back loads
  the room.
- **The engine's state written on the fight's first copy** (§8.17's in-place path) left out state the checksum doesn't
  cover: the checksum at the target was equal, but two actions on the game asked for no card choice (#692 → #695). A Back
  inside a fight with no copy of the target now writes back the fight's first copy and lets the game replay the actions
  to the target, fast (`ReplayController.FastForward`), as exact as a Back from a copy and without a room load
  (1.3–3.6 s for 2–20 actions).
- Also: the monster move table falls back to the `engine-moves.tsv` the mod ships wherever a load needs it
  (`CombatLoader.MoveTable.Default`): the measurement jumps read only the working folder's copy, and a sweep without it
  hung in all three Exoskeleton rooms (MANDIBLE is MANDIBLES_MOVE). And the in-memory copies rebuild the orb nodes after a
  write-back (§8.22's `CombatLoadOrbNodes`); no test tape has a Defect, so that is checked only by the build.

Checked on engine 8ea26722: the chains from the reward screen 19 of 19 clean (17 before), the in-fight chains 19 of 19,
the reward-screen rooms 4 of 4, the three full tapes clean. Arrivals right after a choice inside an action can show a
checksum different from the reference although the game replayed them (the measurement reads the state while that action
is still finishing); playing on from them is clean.

**Measured once idle (Playback 0.9.91).** The repo sweep found 22 step backs by the game's replay from a fight's first
copy whose checksum differed from the reference, most of them not after a choice: the measurement read the state as soon
as the replay reached the target, while the previous action's effects could still be resolving. It now waits until the
game is idle. On both 19-room chains: 0 such differences in-fight (31 by that path), 1 from the rewards (ER0ZY92QYFGU
#162: the replay paused inside Acrobatics, waiting for its discard pick, as the target is); 19 of 19 clean both ways.

### 8.25 The sweeps in the repository, and a headless Back check (2026-12-07)

The room sweeps of §8.9–8.20 now run from `tools/sweeps` (`sts2env.ps1 sweep ENV -Kind loader|stepback|back`), with a
baseline per set; `tools/sweeps/README.md` has the sets and the numbers. A check can press Back:
`--cairn-check-back=RECORD:COUNT[:auto]` steps back COUNT times at RECORD (the first one while the replay runs, with
`:auto`), then replays to the tape's end with every check on; `back-cases.tsv` is the `backtest` hand plan as cases.

On Playback 0.9.90 (engine 8ea26722, headless): the 89 rooms of §8.11, 85 clean to the room's end and all 87 jumps
checksum-equal at the target; §8.20's six v0.114.0 rooms 6/6; its thirteen v0.111.0 rooms 8/13 (as before: two differ
before the jump, at the engine's v0.111 room save, and five never jump, so Metronome, Demon Tongue, Kunai, Letter
Opener and Whispering Earring are not tested by the loader there); step back 19/19 in both passes; the nine Back
cases 9/9. Not covered: v0.113.1 (its tapes with these cases diverge in a fresh profile, §8.20).

### 8.26 Cards the loader makes run the game's "card entered combat" hook (2026-12-07, Playback 0.9.92)

**The case.** On the 04_10_2026_1P daily (v0.111.0, Silent, All Star + Sealed Deck + Big Game Hunter), floor 7, a
fight-start load to each later decision (`hunt-daily`, a seek by simulation to floor 7, trials from #463) was
checksum-equal up to #489 and differed at every decision from #491 on (21 of 31).
- At #491 the only difference was one Shiv in the hand: the game's has Retain and the loaded one doesn't.
- In v0.111.0, Phantom Blades grants that Retain as a card keyword when a Shiv enters combat
  (`Models.Powers/PhantomBladesPower.cs`, `AfterCardEnteredCombat`). In v0.113.1 and v0.114.0 it's a keyword
  modifier (`TryModifyKeywordsInCombat`), so the problem is v0.111 only.
- The game runs `Hook.AfterCardEnteredCombat` on a card generated into a combat pile (`Commands/CardPileCmd.cs`
  `Add`, `Commands/CardCmd.cs` transform). The loader creates the cards the fight made with
  `CombatState.CreateCard`, which doesn't run it.

**The change (`CombatLoader`).**
- After the cards, player, monsters, room state, RNGs, IDs and history are written, the loader runs
  `Hook.AfterCardEnteredCombat` once for each card it created. Cards it reuses already ran the hook in the game.
- Then comes the cost fit, so a cost a listener changed (Stomp, Midnight, Pinpoint, from the history) is fitted to
  the engine's.
- The other listeners on all three builds are Ghost Seed (Ethereal), Sword Sage (Sovereign Blade's replays), Hexed,
  Banshee's Cry and Flatten. All of them return a finished task. A listener that doesn't (a mod's) is left running
  and noted as `card-entered-pending`.
- The cost fit skips unplayable cards (engine `base_cost` -1). Ascender's Bane reported `cost-fit-failed` at every
  load, equal ones included: the engine gives it cost 0 and the game keeps -1.

**Checked (confirmed, run, engine 8ea26722).**
- `hunt-daily` (v0.111.0, `--cairn-measure-undo-load`, `-jump=last`): all 31 trials from #463 are checksum-equal with
  no gaps (10 of 31 before). The jump to #552 is equal, and the room plays clean through The Hunt's kill at #553 to
  the room's end (before: diverged at #553).
- Sweeps (`tools/sweeps`): loader-rooms 85/89 (87 jumps, all equal) and loader-v0111 8/13, both equal to their
  baselines (0 worse, 0 better).
- Step back (`hunt-stepback`, §8.18's flags): 19/19 clean, 255 Backs. Of the 25 engine loads, the 23 with a
  reference are equal, and no Back on any path differs.
- The three full tapes: 3/3 clean.
- `check-all-targets`: v0111, v0113, v0114 OK.
- No unit test covers the hook call, which needs a live combat. The daily tape is the check.

### 8.27 The v0.111.0 trials: Phantom Blades' Retain and a copied card's floor (2026-12-07, Playback 0.9.96)

The two open trial cases of §8.22. (§8.26, the hook for cards the loader makes, was written alongside; both are in.) The loader sweep now has `-Trials` (`tools/sweeps/README.md`): a load at each of the
fight's decisions, compared with the reference checksum, with its own baseline (`baselines/loader-v0111-trials.tsv`,
first recorded on 0.9.91 as it stood: 130 of 206 trials equal).

- **The Hunt's room (NMNC7U0MFERB f24), 10 of 18 → 18 of 18.** `PhantomBladesPower.AfterApplied` gives every Shiv the
  player has the Retain keyword (`AfterCardEnteredCombat` gives it to the new ones), so Shivs in the exhaust pile still
  have it. The engine keeps no keyword on its cards for it. The loader now runs the power's own `AfterApplied` after the
  cards are loaded, for powers whose `AfterApplied` only gives cards a keyword (`CombatLoadPowerData.KeywordOnApply`:
  Phantom Blades; Call of the Void and Master Planner give keywords at other times).
- **Armaments' room (P8XD0G5B7FMD f31), 21 of 36 → 36 of 36.** Not Armaments: Anger's copy of itself.
  `CardModel.CreateClone` keeps the source's floor added to deck, and the loader made the copy again without one. The
  engine marks a clone (`generated_in_combat` 2) but doesn't say which card it came from, so a clone the loader creates
  again takes the floor of the deck's cards with its id when they all agree (`CombatLoader.CloneFloor`; a gap when
  they disagree); the game's copies keep their id (Anger, Dual Wield, Heirloom Hammer, Adaptive Strike, Undeath). The
  engine made Anger's and Outrage's copies as plain generated cards; they are clones now (engine 8e745feb). Taking the
  floor for every generated card instead gave a generated Punch of Joy its deck namesake's floor (0VSKKWZQY9D2 f46's
  jump differed).

The sweep with both, on v0.111.0: 153 of 206 trials equal, 0 rooms worse. The 53 left are the two rooms whose start
differs before any load (LB8XDS1UKDKM f20, ST60VAQ1W5RV f45: 0 of 10 and 0 of 43, as every load there is compared with
a replay that already differs).

The three v0.111.0 start files that differed before any load (§8.20) were the engine's room save (engine 8b6ab750):

- **LB8XDS1UKDKM f20 and ST60VAQ1W5RV f45:** Pael's Wing's `RewardsSacrificed` and Sea Glass's `CharacterId`
  were in the engine's list of relic props it doesn't write, though it keeps both (the Pael sacrifice count; the
  character Orobas stamps on Sea Glass). The save now writes them.
- **96Q473680MAC f42:** Lord's Parasol's free shop. The engine buys it on the map move row, which still carries the
  floor being left, so the cards and relics took floor 36. The game buys on entering the shop, after adding the shop
  to its map history: floor 37. The save's tracking now counts a map move row's changes on the next floor.

Made again with that engine, all three replay clean to the tape's end on v0.111.0, and the sweep's
`loader-v0111` inputs hold the new ones.

With its start file right, ST60VAQ1W5RV f45 measured the loader for the first time: 17 of 43 trials equal. Three more
gaps, all fixed (engine 5b8f109b):

- **A card's saved properties.** Genetic Algorithm grows its block when played (`CurrentBlock`, `IncreasedBlock`, on
  the combat card and its deck card). The engine's save already maps such fields (`save::card_props`: Genetic
  Algorithm, The Scythe, Show Off, Mad Science, Dowsing, Guilty); the combat rows now carry them (`load.card_props`,
  by stable_idx) and the loader sets them by name on the card and its deck card.
- **Dampen.** The Magi Knight's `DampenPower` downgrades every upgraded card and gives the levels back when removed.
  The loader now downgrades a card the engine has lower (`DowngradeInternal`, was a `card-downgrade` gap), and writes
  Dampen's internal data: its casters (the Applier) and each downgraded card's old level (its deck card's).
- **Hex.** `HexPower` gives Hexed cards Ethereal while it lasts and ends when its applier dies. The rows now carry each
  power's applier (`load.power_appliers`: creature uid or "player"), which the loader sets after the monsters are
  loaded; and the engine's `ethereal` card flag is written after the powers, so a Hexed card's Ethereal stays Hex's
  and goes with it (it was made the card's own, and outlived Hex).

ST60VAQ1W5RV f45: 43 of 43 trials, the jump equal, clean to the room's end.

**Sweeps on Playback 0.9.96 (engine 8e745feb, with §8.26), headless.** loader-v0111 with `-Trials`: 11 of 13 rooms
clean to the room's end, all 8 jumps equal, 206 of 206 trials equal (0.9.91: 8 of 13, 130 of 206). The two not clean,
Photon Cut's (Q2KTXBGM3L8N f43) and Seeker Strike's (ZY3Z4DM04F41 f17), jump equal and differ later in the room; five
rooms have no fight decision to jump to. loader-rooms 86 of 89 (was 85; LHDBKP9JATAT f46 is clean since the keywords
are written after the powers), all 87 jumps equal; loader-more 6 of 6.

### 8.28 Back over event options, offered rewards and left-open screens (2026-12-07, Playback 0.9.97)

Three of §8.21's room loads now take in-memory copies. The event's fight (`NCombatEventLayout`) still loads the room,
and so does a Back inside a mini-game (Crystal Sphere's digs).

**A choice inside an option.** Some options ask for something before their task ends: Self-Help Book's card, Sealed
Deck's pick, Grave of the Forgotten. The question goes through the replay's selector (`ChoiceBroker`), and no screen is
shown. The task stays in `EventSynchronizer._pendingOptionTasks`, and a copy can't hold it. The replay now notes the
decision that started the room's current option (`ReplayController.InsideOptionAsync`). A decision taken while that
option is under way (`RoomScreens.OptionUnderWay`: a rest site's buttons not back, a purchase in flight, an event
option task not done) belongs to it. A choice the option asked for joins the option: it gets no copy and no gate, the
log says "a choice inside the option at #N; one decision with it", and `StepBack.InsideOption` maps a Back from after
it to the option's own decision. That decision has the copy taken before the option started. This works like a
Smith and its card (§8.21, `EarlyChoice`).

**Offered rewards.** `RewardsCmd.OfferCustom` puts a non-terminal `NRewardsScreen` over the room (Wuppy's potion,
Brain Leech, Tiny Mailbox's potions). The game removes it when its last reward is taken. Its proceed button skips the
set (`RewardsSetSynchronizer.SkipLocalRewardsSet`) and removes it.
- A decision on that screen gets a Rewards copy once the screen is up and idle (`FightCopies.CaptureInRoomAsync`,
  `insideOption`), with the screen's set as a root. A Back between two of its rewards writes that copy back, as on a
  fight's reward screen.
- A Back from after the screen to a copy taken before it (the option's decision) first closes the screen
  (`RewardScreen.CloseOfferedAsync`: a pending card reward is skipped, then its proceed button), then writes the room's
  copy back. The log adds "the option's rewards screen skipped first".
- Tiny Mailbox's HEAL: the tape writes the two potion claims before HEAL, and the replay starts HEAL early from the
  first claim ("started early because claim #X comes from it"). `StepBack.StartedEarly` now maps claims as well as
  choices, so a Back from the room's exit goes to the claim, with the rest site's copy taken before HEAL. Before, the
  chain of Backs stopped at HEAL, which had no copy.

**Screens an option leaves open.** Crystal Sphere is a standard event. Its option opens a mini-game overlay
(`NCrystalSphereScreen`) that stays open after the option ends, until the room is left, and it turns map travel on.
(§8.21 counted it as a custom event screen, wrongly.) A Back from the room's exit to the option closes that overlay
first (`RoomScreens.LeftOpen`/`CloseLeftOpenAsync`: an overlay other than a rewards screen, with no action or option
under way), then writes the event's copy back. The event rebuild turns travel off again while the event isn't
finished. The log adds "a screen the option left open closed first".

**The Fake Merchant.** A custom event node that holds the game's shop rug (`NMerchantInventory` and its slots).
`RoomScreens.Rug()` finds the rug in the shop room or under an event's custom node, and the room counts as a shop: the
same idle check, slot notes and rebuild as §8.21's shops.

**A fix on the way.** A copy taken at the decision where a resume starts came before `ResumeReload`'s one-time ID
counter reset, so a Back there wrote back the old counters (29NTCMDF6R1Q diverged at #820, the rest site after a
resume). The reset now runs before the decision's copy.

**Checked** (§8.21's `--cairn-measure-stepback-rooms` at each room's exit, then play on; headless):
- The three full tapes (v0.114.0, `regress-rw`): 9 of 9 clean, 995 Backs from copies, 819 of them written back with
  their checksums noted, all equal. Sealed Deck (#5/#6 on all three), Grave of the Forgotten (#1689/#1690) and
  Self-Help Book (#270/#271) join their options. Brain Leech (#1041 → #1042) and Wuppy (#55 → #56) take rewards copies.
- Crystal Sphere (29NTCMDF6R1Q, v0.114.0): clean after the resume fix. `-Back 1395:2` gave "back 2/2 to #1383, #1378",
  clean, with the overlay closed first.
- v0.111.0 (`rooms-o111`): 18E0P229R2SD's Fake Merchant (floor 42) wrote shop copies back over the fake relics'
  purchases (#1660, #1657, #1654), checksum-equal. On 05_10_2026_1P, the Back from Tiny Mailbox's room went to claim
  #1320 through the rest site's copy. 267 Backs, 2 of 2 clean.
- v0.113.1 (`rooms-fake`, 5GAPZ7RNBG98 and FPAXP2C4XEDH): 198 Backs, 2 of 2 clean. Neither tape visits the Fake
  Merchant.
- The back sweep: 13 of 13. The four new cases are `event-choice`, `offered-open`, `offered-claim` and `start-event`.
  `run-start` now lands at #5 (the run's start event), since #6 is its Sealed Deck pick.

Not checked by hand in the game window: the offered screen after a Back, and Crystal Sphere's and the Fake Merchant's
rebuilt screens. Only the checksums and the replay going on clean show them.

### 8.29 §8.28's cases in the sweeps, and an early start a Back forgot (2026-12-09, Playback 0.9.105)

§8.28 left three things checked only inside the rooms measurement, never as a Back followed by plain play: a Back
between two rewards of a screen an option offered, the Fake Merchant, and Crystal Sphere. They are now Back sweep cases.
A Back set other than `back-cases` has its own case file, `tools/sweeps/SET.tsv`, run on the input set of that name
(`Invoke-Sweep.ps1 -Kind back -Set SET`), with its baseline in `baselines/SET.tsv`:

- `back-v0111` (v0.111.0): `offered-within`, 05_10_2026_1P `1322:2`, a Back to the potion discard between Tiny
  Mailbox's two potions (the offered screen's rewards copy), then to the first claim (the rest site's copy taken
  before HEAL); `fake-merchant`, 18E0P229R2SD `1661:3`, from the map vote over the three fake relics' purchases.
- `back-more` (v0.114.0): `crystal-sphere`, 29NTCMDF6R1Q `1395:2`, the mini-game overlay closed before the event's
  copy.

`tools\Test.ps1 full` and the solomon CI (`cairnci.py sweep`) in sts2-envs run both sets. Their inputs are in
`regression\tapes\sweeps\back-v0111` and `back-more` (only `full\`).

**The fix.** `offered-within` failed at first: after the Back to #1320, the claim found no rewards screen and waited
for it (`no Potion reward POTION.DEXTERITY_POTION on screen`). The claim starts HEAL early (§8.28), and the replay
keeps the inputs it started early (`_preExecuted`) so that it doesn't perform them again when their own step comes.
That list was never cleared on a Back, so on the second pass the claim found HEAL already "started" and didn't start
it. A step back or a combat load back to a record now forgets the early starts from that record on
(`ReplayController.ForgetPreExecutedFrom`): an early start is always of a later record than the step that made it,
and everything after the target is undone. A Smith's card choice wasn't affected, as its path starts the option
without checking the list. The rooms measurement didn't see it either: its chain of Backs went on to the previous
room and loaded it, which starts a new replay.

**Checked** (headless, this change on main 549edef8 (0.9.103), engine DLL 0bc71e1a: these cases don't use the engine
changes since):
- `back-v0111` 2/2 clean: `offered-within` 831/831 (back 2/2 to #1321, #1320), `fake-merchant` 847/847 (#1660,
  #1657, #1654).
- `back-more` 1/1 clean: 667/667 (#1383, #1378).
- `back-cases`: 13/13 clean, equal to its baseline.
- Windowed, with `--cairn-measure-undo --cairn-measure-stepback-shot` (a screenshot after each Back): at #1321 Tiny
  Mailbox's offered screen with the Skill Potion left, HP 67 after the heal; at #1320 the rest site before HEAL (HP 46,
  Rest and Train, the fire lit); the Fake Merchant's rug with only the mango left at #1660 and all three fake
  relics at #1654, the gold to match; Crystal Sphere's page with its options at #1383, the mini-game overlay gone.

### 8.30 Back on a console-heavy tape: an open choice-ID count and the potion belt (2026-12-09, Playback 0.9.106)

The played run L865GRZWSP5A (v0.114.0, Silent A2 custom run, 546 steps, 201 console commands, PLAYED-RUNS 19) got a
headless Back sweep: `-Back` checks into the fights of floors 7, 9, 11, 26, 29 and 37, one during autoplay (floor 7),
one without engine states (floor 26), and `--cairn-measure-stepback-rooms` over the whole tape. All 61 Backs landed;
floors 11 and 37, the autoplay Back and the rooms pass were clean, and floors 7, 9, 26 and 29 diverged. Two causes.

**An open choice-ID count after a start from a save.** Every diverging Back started from the game's own save at its
room's start, and the first difference was the room's first checksum. The state dumps at floor 7's first turn
(`--cairn-measure-dump-checksum=275`) differed in one field: `nextChoiceIds` 8 after the Back, 7 in the recording.
The tape records choice 6 at #242 (floor 6's fight) and 8 at #304 (floor 7's): ID 7 was a pick the game settled by
itself, which no tape records. `RunCounters` places such a gap in the combat open at the earlier choice, here floor 6,
but the game made it in floor 7, after the save at #273. With a combat start or end between the two neighbours, the
tape can't tell which side it was on. Floor 9 (ID 15, settled at the Headbutt played at #410) and floors 26 and 29
(IDs 31 and 32, the console Hopper fights) were the same.

`RunCounters.ChoiceIdRange` now gives each owner's lowest and highest count where a gap is open like that, and a replay
started from a save settles it with the first recorded checksum (`ChoiceIdSettle`): when that checksum differs, each
other count in the range is tried, and the one whose checksum is the recorded one is kept. The log says "the recorded
checksum settled the choice IDs after the start from a save: player slot 0's next choice ID set to 7 (the tape allows
7..8; counted 8)". The placement stays as it was for every other use (the engine's loads carry the game's own count,
`load.next_choice_id`).

**The potion belt after a write-back.** On floor 9, the second Back from the fight's first copy (record #410) used a
Potion-Shaped Rock whose belt node the first pass had already removed: the copy put the potion back in the player's
slots, but nothing put its node back. `NPotionContainer.RemoveUsed` found no node and threw inside `RemoveBeforeUse`,
which ended the potion's action before its effect (HP 55 recorded, 65 live). The load guard rewrote the engine's
state over it until its 8 writes ran out. `CombatLoader.RefreshScreen`, which runs after both a combat load and a fight
copy's write-back, now ends with §8.28's `RewardScreen.RefreshTopBar` (gold, HP, deck count, potion belt, relic bar).

**Checked** (headless, `sts2-envs\envs\back-l865`):
- L865GRZWSP5A: floors 7, 9, 26 (with and without engine states) and 29, 8 Backs each: clean, every Back landed, and
  no load-guard writes on floor 9. Floor 7, 26 and 29 log the settled count (7, 31, 31; floor 9: 15).
- `RunCountersTests.AChoiceSettledBetweenTwoFightsLeavesTheCountOpen`: the range at #273 is 7..8, at #305 9..10.
- The sweeps (`sweep-l865fix`, on 0.9.102 plus these two fixes): stepback-rooms, back-cases and loader-rooms each equal
  to their baselines (0 worse, 0 better).

The simulator replayed this tape only to floor 25 at the time (console `fight` unmodelled), so the Backs from floor 26
on used copies and the game's saves. Main's cairn-sim f6400e10 models console `fight` with the recorded seed.

### 8.31 Combat loads after self-settled selects and console relics: the engine's choice IDs, mid-fight relics (2026-12-09, Playback 0.9.107)

**Case.** L865GRZWSP5A (§8.30's tape), the combat loader rather than Back: env `hunt-l865`, reference checksums from a
normal replay (`--cairn-measure-undo-combat`), then `--cairn-measure-undo-load` with `jump=last`. Before this change
the floor-7 jump to #345 differed, every floor-9 trial differed, and (before §8.30's top-bar refresh) the replay died
at the start of floor 11.

**The engine's choice IDs (confirmed, run and code).** `CardSelectCmd.FromHand`, `FromCombatPile` and
`FromHandForDiscard` reserve a player choice ID (after the combat-end guard) before they count the cards. The engine's
content shortcuts for none or one eligible card took none, so a load (`load.next_choice_id`) named every later choice
short by one per such play. §8.30 settles the tape's count after a start from a save; this is the engine's own count,
used by every combat load. Fixed for Headbutt (0 or 1 discard card), Dredge (discard fits in hand), Neow's Fury (empty
discard), Seance (0 or 1 draw card), Dual Wield (0 or 1 eligible hand card), Purity, Guards, Ashwater and Gambler's
Brew (empty hand). These happen in normal play. Seen on floor 9: Headbutt with an empty discard on turn 1 (the game's
next ID 16, the engine's 15), then Dual Wield twice, Ashwater, Gambler's Brew and Seance (the game's 25 at #536, the
engine's 20). Tests: `headbutt_on_empty_discard_reserves_a_choice_id`, `play_purity_on_empty_hand_reserves_a_choice_id`.

**Relics gained or lost mid-fight** (console `relic KUNAI`, `relic SHURIKEN` at #343-#344). The loader only wrote
counters onto the relics the player held, and the engine's fight rows hold only relics with a combat side. The engine
now exports `run_relics` (the run's relic list) and `relic_bags` (the player's and the shared grab bag by rarity).
`CombatLoadRunRelics` adds a missing relic at the engine's position, out of both grab bags, with the run's floor, as
`RelicCmd.Obtain` leaves it but without its obtain effect; it removes an extra one and puts it back into each grab bag
where the engine has it. Not written: the map point history's relic entries. The relic bar follows from §8.30's
`RefreshTopBar`.

**Results (v0.114.0, L865GRZWSP5A).** Fights through floor 11: every trial equal (94 of 94, was 69), every jump equal,
the replay reaches step 457 of 546. Remaining: Book of Five Rings' `CardsAdded` is kept on the run
(`RunState.relic_counters`) and the fight's relic row is a copy from the fight's start, so a card added to the deck
mid-fight (console `card SURVIVOR deck` on floor 13) raises the run's count but not the copy the loader writes (floor
14: 1 written, 5 in the game). Telling run-kept from fight-kept counters needs a rule per relic; the later fights'
differences follow from it and were not looked into.

**Sweeps** (on 0.9.102 with this change and a potion-bar sync that §8.30's refresh replaces): loader-rooms 86/89, 87
jumps equal; stepback-rooms in-fight and rewards 19/19; loader-v0111 with trials 11/13, 206/206: each equal to its
baseline.

### 8.32 Relic counts the engine kept twice: a run-side change in a fight reaches the fight's row (2026-12-09, Playback 0.9.108)

**Why only some relics.** In the game a relic's count is one `[SavedProperty]` on the relic, which every hook writes,
in a fight or out of one. The engine keeps two copies: `RunState.relic_counters` between fights, and each fight relic
row's `counter`, seeded from it at the fight's start (`run_bridge::enter_combat`) and written back over it at the end
(`exit_combat`). A count stays right while everything that moves it during a fight writes the row. Of the 42 relics
with a saved property on v0.114.0, the counts moved by fight hooks (`AfterCardPlayed`, `AfterDamageReceived`,
`BeforeHandDraw`, ...) write the row; the ones moved by map hooks (`AfterRoomEntered`, rest site, rewards,
`AfterItemPurchased`) don't run in a fight; Wuppy's `AfterCurrentHpChanged` is mirrored into the row already
(`sync_wuppy_relic_counter`). Only Book of Five Rings' `CardsAdded` (`AfterCardChangedPiles` into the deck) is moved in
a fight by a run-side listener (`run_effects::on_card_added_to_deck`), so a card added to the deck mid-fight raised
the run's copy only, and the fight's end wrote the stale row back: the engine itself lost the adds, and a load wrote the
stale row. Bing Bong, Darkstone Periapt and Lucky Fysh also react to deck adds but keep no count.

**The fix (engine).** `RunManager::take_action` copies every run counter that an action changed while a fight stayed
open into the fight's row (`mirror_run_relic_counters_into_fight`), whatever listener changed it. Test:
`run_counter_changed_in_a_fight_reaches_the_fight_row`.

**Results (v0.114.0, L865GRZWSP5A, as §8.31).** Floors 14 to 21 (fights #632 to #852) now load equal: every trial and
jump, where they all differed. The first divergence moves to #754, the deck at floor 19's exit: that fight's jump
(#715 to #736) skips console `remove_card SURVIVOR deck` (#724), and the loader writes the fight's piles, not the
run's deck. Not fixed here: the engine would export the deck and the loader reconcile it, as for relics (§8.31).

### 8.33 Back from an event's fight to the event, from its in-memory copy (2026-12-09, Playback 0.9.109)

§8.21 and §8.28 left one Back in an event as a room load: from inside the fight an event option starts (Battleworn
Dummy, Dense Vegetation, The Lantern Key, Punch Off) to the event's decisions before it. It is now a write-back of the
event's copy over the fight in progress, checksum-equal to the copy.

**How the game runs an event's fight (confirmed, code, v0.114.0).** The option calls
`EventModel.EnterCombatWithoutExitingEvent`; `EventCombatSynchronizer.EnterCombat` makes a `CombatRoom` with the
event's ID as `ParentEventId` and pushes it over the event's room (`RunManager.EnterRoomWithoutExitingCurrentRoom`:
`RunState._currentRooms` holds both). In the standard layout the combat room's node replaces the event's, and when the
fight ends `ResumePreviousRoom` pops the combat room and makes a new `NEventRoom` for the event (`EventRoom.Resume`).
In the combat layout (`NCombatEventLayout`: The Lantern Key, Punch Off) the event's page already shows the fight's
creatures, from `EventCombatSynchronizer.CombatStateForLayout`, and the fight uses that same combat state.

**What a Back does.**
- The event's copies are kept over its fight. A room entry cleared every copy; now, when the room entered is an event's
  fight (`FightCopies.InEventFight`: a combat room with a parent event over another room), the event's copies stay. The
  copy limit (80) drops the oldest fight copy first, so a long fight keeps them.
- `StepBack` writes one back when the target has an event copy, the replay is in that event's fight, no action is
  running, no screen is over the fight, and the replay isn't paused at a choice inside an action
  (`FightCopies.CanRestoreOverEventFight`). The fight ends first as the game ends it when its room is left
  (`CombatRoom.Exit`: `CombatManager.Reset(graceful)` cancels the turn loop and detaches the creatures); then the copy
  is written back. Its roots (`Memento.Roots(rooms: true)`) hold the run state with its room stack, the combat manager
  (no fight), the event synchronizer with the event's combat synchronizer (no fight asked for yet) and the action
  queues, so the model is back as it was before the option. The screen is the game's resume: a new `NEventRoom` for the
  local event on the run's room container, map travel off while the event isn't finished, the music and the top bar
  (`RoomScreens.RebuildEventRoom`). The replay plays the option again and the game enters the fight again.
- The event's page in the combat layout now takes copies before the fight starts (`RoomScreens.Kind`: the layout counts
  as an event's until `HasCombatStarted`), so a Back between its pages is a write-back too. During an event's fight
  `RoomScreens.Kind` is null: the event's room is still on the room stack, and its node may still be in the tree.
- A fix on the way: a Back inside a fight looked for the target's copy of any kind (`FightCopies.Has`), so the event's
  copy kept over the fight was written back as a fight copy, without ending the fight (the option then found no options
  on the page). The fight's own path now takes only fight copies (`HasFight`).

Not covered (a room load, as before): a Back from the fight's rewards screen (the screen is over the fight), and from a
choice inside an action of the fight (§8.24). Dense Vegetation and Punch Off end their event with the fight; only the
Back into the event before the fight is new there.

**Checked** (headless, `sts2env.ps1 check -Back`, without engine states):
- ER0ZY92QYFGU (v0.114.0), Battleworn Dummy on floor 38, standard layout: `2506:1` (from the fight's first play) "back
  1/1 to #2501", the copy written back in 20 ms (the room load: 840 ms), checksum equal, then clean to the end: 1354/1354
  steps, 1426 of 1425 recorded checksums compared (one again after the Back), 0 differ. `2513:4` (Backs inside the
  fight, then to its first play) clean as before.
- 1HL0FGUW3PPU (v0.113.1), The Lantern Key on floor 20, combat layout: `597:2` "back 2/2 to #592, #591": the event's
  copy of FIGHT over the Mysterious Knight's fight (21 ms, checksum equal), then the copy of KEEP_THE_KEY on the event's
  page in the combat layout; clean to the end, 531/531, 608 of 607 checksums, 0 differ.
- Punch Off's only tape (TP82NXS6L4Y2) has a console `kill all` as the fight's only decision, and Dense Vegetation's
  are a co-op pair; neither was run.
- The Back sweeps on this change (`sweep-efb`, `sweep-efb111`): `back-more` 2/2 with the new case `event-fight`
  (ER0ZY92QYFGU `2506:2`: "back 2/2 to #2501, #2495", the second a room load into floor 37), `back-cases` 13/13 and
  `back-v0111` 2/2, each equal to its baseline. The input set `back-more\full` in sts2-envs now holds ER0ZY92QYFGU too.

Not checked by hand in the game window: the event's page after the write-back. Only the checksums, the page's options
and the replay going on clean show it.

### 8.34 The run's deck in a combat load (2026-12-09, Playback 0.9.111)

**Case.** L865GRZWSP5A as in §8.31-8.32: floor 19's jump (#715 to #736) skips console `remove_card SURVIVOR deck`
(#724), and the loader wrote the fight's piles but not the run's deck, so the game kept the card and its deck
differed from the room's exit (#754). The trials missed it: the state checksum holds the fight, not the deck.

**The fix.** The engine exports the run's deck (`run_deck`: each card as `SerializableCard` from `save::save_card`, in
order, through `effective_master_deck_indices`, so a card a thief holds mid-fight is left out). `CombatLoadRunDeck`
keys the cards by id, upgrade level and enchantment and aligns the game's deck with the engine's by position, with
difflib's matching blocks as the engine's save writer aligns deck floors: of two equal copies, the one the game's
removal took (console `remove_card X deck` takes the first in deck order) is the one left unmatched. Unmatched deck
cards are removed, and each engine card the deck lacks is made with `CardModel.FromSerializable` at the run's floor and
put at the engine's position, silently. It runs after the room state's Swipe step (§8.15): the engine's deck leaves the
stolen card out and Swipe has taken its deck copy out, so they agree; run before it, the step and Swipe each removed a
card in the Thieving Hopper fight (#852). Each change shows as a gap (`run-deck-removed:`, `run-deck-added:`).

**Results (v0.114.0, L865GRZWSP5A).** The replay with loads runs to the tape's end, 546/546, with one divergence (was
first at #754 and stopping at step 457). Every fight's trials and jump are equal except two:
- #824, the Grand Finale played right after fight #805's jump to #823 (a load that matches): the state after it differs
  in `lastExecutedActionId` only (216 after the load, 217 in a plain replay; `--cairn-measure-dump-checksum=824`
  in both). The play ends the fight, and one action fewer ran than in the recording. Fixed in §8.35.
- Fight #911: 2 of 6 trials and its jump differ. Not looked into.

**Sweeps** (this change): loader-rooms 86/89, 87 jumps equal; stepback-rooms in-fight and rewards 19/19;
loader-v0111 with trials 11/13, 206/206: each equal to its baseline, and no deck change in any of their loads.

### 8.35 A resume takes a new action ID: the counters before a jump's target (2026-12-10, Playback 0.9.114)

**Case.** L865GRZWSP5A as in §8.34: fight #805's jump to #823 matches the game's checksum, but the Grand Finale played
at #823 leaves `lastExecutedActionId` 216 where a plain replay has 217 (#824, the only differing field). Neither the
cancelled plays at #825-#827 (IDs 218-220, E18) nor the console `card GRAND_FINALE` ×4 at #819-#822 are the cause: the
play at #823 has ID 217 on the tape, and the counters before #823 (`RunCounters.Before`, by whose difference
`CombatLoader.AdvanceIds` moves the game's counter) said 216.

**Cause.** The Prepared play at #815 (ID 215) paused for a choice, and its resume (#817, `action_resumed`) names the
action's old ID, 215. The game resumes it under a new ID: `ActionQueueSet.ResumeActionWithoutSynchronizing` calls
`GetAndIncrementActionId` and hands the action the result (v0.114.0 decompile), so the resume took 216. On a tape with
the game's IDs `RunCounters` took the larger of one past the highest ID named (215 + 1) and the count of records; the
count does include the resume but was lower on this console-heavy tape, so the max won and the load set the counter one
short (213 + 3, not 213 + 4). The state checksum holds the last executed ID, not the next, so the load matched and the
play after it did not. Every later record with an ID corrects the max, so only a target between a resume and the next
record with an ID is hit.

**The fix.** An `action_resumed` with an ID also counts its new ID: the highest ID so far plus one, since the new ID is
handed out after every ID recorded before it. Test `RunCountersTests.AResumeTakesANewActionId` (213 before #805, 217
before #823, 218 before #824).

**Results (v0.114.0, L865GRZWSP5A, measurement flags as in §8.34).** #824 is equal after the jump; the replay's first
divergence is now #954 (fight #911, §8.34's other spot), 546/546 steps.

**Sweeps** (this change): loader-rooms 86/89, 87 jumps equal; stepback-rooms in-fight and rewards 19/19: each equal to
its baseline.

### 8.36 A discard select over a small hand takes a choice ID too (2026-12-10, Playback 0.9.115)

**Case.** §8.34's fight #911 on L865GRZWSP5A (floor 29, console `fight THIEVING_HOPPER_WEAK`): the trials from #932
on and the jump differed. The loaded state at #932 differed from the game's in one field: `nextChoiceIds` 31 after the
load, 32 in the game. At #929 the player plays Survivor with an empty hand (the Hopper had taken most of the deck).

**Cause (confirmed, code, v0.114.0).** `Survivor.OnPlay` calls `CardSelectCmd.FromHandForDiscard`, which calls
`FromHand`; after the combat-end and dead-player guards, and with no selector on the stack, `FromHand` reserves a
player choice ID before it counts the hand, and with no card (or no more than `MinSelect`) it returns them without a
screen. The engine's `request_discard_from_hand` (Survivor, Acrobatics, Dagger Throw, Prepared) took the ID only when
it opened a select, so its shortcuts for an empty hand and for a hand of no more than the count to discard took none.
It is §8.31's case for one more helper.

**The fix (engine).** Both shortcuts reserve a choice ID (`reserve_choice_id`, after the combat-end guard). Test:
`survivor_over_a_small_hand_reserves_a_choice_id` (empty and one-card hand).

**Results (v0.114.0, L865GRZWSP5A, env `hunt-911`).** Fight #911: 6 of 6 trials and the jump equal. The whole tape:
130 of 130 trials and 16 of 16 jumps equal, 546/546 steps, one divergence (§8.34's #824); with §8.35's fix as
well (0.9.115), the replay with loads is clean to the end: no divergence, 130 of 130 trials and 16 of 16 jumps equal.

**Sweeps** (this change): loader-rooms 86/89 clean, 87 jumps equal; stepback-rooms in-fight and rewards 19/19;
loader-v0111 with trials 206/206: each equal to its baseline. LHDBKP9JATAT floor 4 (loader) and ER0ZY92QYFGU floor 14
(stepback in-fight) stalled once in the full passes, which ran side by side with T0 (the second before its first
Back); each was clean and equal to its baseline when run again alone.

### 8.37 A sweep set for L865GRZWSP5A, and its room saves from floor 13 on (2026-12-10, Playback 0.9.115)

**The set.** `loader-l865` (`tools/sweeps`, v0.114.0) keeps §8.31-8.36's fixes for the played, console-heavy
L865GRZWSP5A in the regression: `Test.ps1 full` and the solomon CI's `cairnci.py sweep` run it as four sweeps.
- Start files (`loader-l865`, `loader-l865-trials`): the engine's room saves (`cairn-sim seek --all`, engine 30f58e58)
  of the 7 fights whose start matches the game, floors 2, 4, 5, 6, 7, 9 and 11. A jump to the middle decision, with
  the guard. §8.36's worry about floor 7 (it differed at the first turn start, #275, on 0.9.111) is gone: it starts
  clean.
- The whole tape (`loader-l865-tape`, `loader-l865-tape-trials`): Invoke-Sweep's new `-WholeTape` replays the tape
  from record 0 with `--cairn-measure-undo-load-jump=last` and no guard, as `hunt-l865` did, and summarize.py makes a
  row per fight. It covers the 16 fights with more than one decision, floors 14-52 included.

**Results (Playback 0.9.115, env `l865-sweep`; the baselines).**
- Whole tape: clean to the end (546/546); 16/16 jumps and 130/130 trials equal (§8.36's numbers).
- Start files: 7/7 jumps and 94/94 trials equal; 6/7 rooms clean. **Floor 4 differs after a mid jump:** the jump
  from #95 to #120 is equal, the replay plays on, and The Hunt's kill at #152 ends the fight with the state differing
  (`the fight ended before the engine's state could be written`). Every trial in that fight is equal, and the
  whole-tape run (a jump to #151, the last decision) is clean through #152, so it needs a load mid-fight and then
  several more decisions before the kill. Fixed in §8.40 (0.9.119): the guard's write paired the surviving Corpse Slug
  with the dead one, so the tape's target named no creature; not §8.23's Hunt rewards.

**Open (engine): the room saves from floor 13 on don't match the game.** (Fixed in §8.39.) Of the 49 start files, floors 2-12 replay
their room clean; from floor 13 on, 32 differ, and only floors 15, 27, 43, 45, 48 and 49 start clean (none of them a
fight with decisions). The fights from floor 14 on are covered by the whole-tape sweep only.
- **First differing field (confirmed, run):** Sword of Stone's `ElitesDefeated`. At floor 14's first decision (#632),
  the start file's state differs from a plain replay's only in that prop: 4 in the start file, 1 in the game. The
  engine's relic counter counts down from 5 (`sts2-content` `relics/event_reward.rs`, the elites still to go), and the
  save writes the counter as the game's count of elites defeated (`cairn-sim/src/save.rs`, `"SWORD_OF_STONE" =>
  ElitesDefeated`). The relic arrives at floor 13 (console) and its save already has 5; floors 13 and 14 differ at the
  first turn start.
- **More (seen, not looked into):** from floor 20, rooms differ on entry in the run's RNG counters
  (`UnknownMapPoint` counter 4, recorded 5; `Shuffle`; the player's `Shops`), and from floor 19 the saves carry the
  gap `relic props not modelled: GOLDEN_COMPASS (GoldenPathAct)`. Floors 19, 23, 33 and 35 never reach their
  `CombatStart`.

### 8.38 A faster Back room load: two of UndoAndRedo's techniques, measured (2026-12-10, Playback 0.9.117)

**Question.** UndoAndRedo (luojiesi/SLS2Mods, no license: read, no code taken) rebuilds a fight from the room's start in
about 0.26 s plus 0.12 s per earlier turn (its numbers, game v0.107.1). A Back that loads the room (step 5 of
`BACK-ROOM-LOADS.md`) took 0.8–6.6 s. Two of its techniques could explain the gap: (1) it feeds the recorded events
straight into the game's action queue under the game's replay and non-interactive modes, without driving the UI or a
check per step; (3) it keeps the run alive and skips the asset preloads.

**Where a room load's time goes.** Each room-load Back now logs one line at its arrival (`BackTimings`):
`Step back: room load timings (ms): total …; before, save picked or made, stop, teardown, prepare, save set up,
LoadRun, after the load, fast-forward; inside the load: LoadRunAssets, LoadActAssets, LoadRoomAssets, NRun.Create,
RunManager.GenerateMap, RunManager.LoadIntoLatestMapCoord; GC gen-2 …, pause …; fast-forward with <switches>`. The
engine state written at a fight's first action is in the arrival line before it, as before. Medians, v0.114.0,
headless, quiet machine, before this change (a watched Back's switches):

| Phase | stepback-rooms rewards pass, engine states off (81 loads) | back-cases (15 loads) |
|---|---:|---:|
| Save picked or made (`StartFor`, the engine's save cached per floor) | 74 | 92 |
| Teardown (`RunManager.CleanUp`) | 4 | 10 |
| Prepare (the tape read and decoded again, the mod check) | 43 | 100 |
| `NGame.LoadRun` | 551 | 407 |
| – run, act and room preloads (each ends in `GC.Collect`) | 60 + 65 + 146 | 52 + 61 + 114 |
| – `NRun.Create` (the run's scene) | 3 | 3 |
| – map generation | 77 | 19 |
| – the room's entry (holds the room preload) | 217 | 127 |
| Fast-forward to the target | 643 | 115 |
| GC pause over the Back | 203 | 140 |
| **Total** | **1475** | **712** |

The stepback-rooms set was run with a measurement switch that turns engine states off
(`CAIRN_BACK_LOAD=--cairn-back-no-engine-states`), so each Back from a fight's reward screen into the fight replays it
from the room's start in the game: the Back a person meets, since engine states are off by default. The preloads and
the garbage collections they end in are about half of `LoadRun`; the scene and the teardown are almost free.

**Point 1, cheap form: a check's switches for a Back's fast-forward.** FAST-HEADLESS.md (0.9.33) adopted
UndoAndRedo's replay switches for checks: game time x25, the game's non-interactive mode, no combat preload, no combat
replay file, no hit stop. A watched replay kept x4 and turned only hit stop off, and so did a watched Back's
fast-forward, which runs under the screen cover. A headless Back used the check's switches already, so the sweeps
before this change measured the check's fast-forward, not a person's. Measured with `--cairn-back-seek=watched` (as a
watched Back) against `=check`, the same Backs:

| Configuration (CAIRN_BACK_LOAD) | stepback, fight replayed (64 paired Backs) | back-cases (10 paired) |
|---|---:|---:|
| W: a watched Back's switches (before) | 116.6 s, median 1568 ms | 7.3 s, median 702 ms |
| C: the check's switches | 103.8 s (−11%), median 1383 | 8.2 s, median 630 |
| WP: watched switches, preloads skipped | 96.2 s (−17%), median 1173 | |
| CP: check switches, preloads skipped (now the default) | **87.8 s (−25%), median 1082** | **5.1 s (−31%), median 451** |

The check's switches help where the fast-forward is long (a fight replayed: fast-forward median 643 → 533 ms) and do
nothing measurable where it is short (back-cases, most of whose room loads land without a fight to replay; the
difference there is noise). An earlier round on a busy machine, with engine states on (74 paired Backs over both sets)
gave W 88.9 s, C 88.5 s, CP 66.4 s: the same picture.

**Point 1, full form: not tried.** Feeding the recorded actions with `ActionQueueSet.EnqueueWithoutSynchronizing`,
resumes and `PlayerChoiceSynchronizer.ReceiveReplayChoice` needs the net service to report `NetGameType.Replay`, under
which the game drops every input the replay makes through the game's own paths (rewards, shop, events, the map,
`ScreenAnswer`) and every card or relic selection waits for a remote choice (FAST-HEADLESS.md, "Rejected"). It would
mean a second way of feeding the game for fights only, and the checks would no longer test the paths a person's replay
runs. The numbers say what it could win at most: the fast-forward is 533–612 ms of a fight-replaying Back now (median),
and non-interactive mode already awaits each action instead of polling it once a frame. A large part of what remains
is the game's own work per action (FAST-HEADLESS.md, "Where the time goes now"), which feeding the queue directly
would not remove.

**Point 3: the preloads skipped.** While a Back's save loads (from its teardown to the start of its fast-forward),
`PreloadManager.LoadRunAssets`, `LoadActAssets` and the private `LoadRoomAssets` (every room kind's preload) return at
once (`BackLoadNoPreloads`). The run is the same run, so its characters' and act's assets are mostly cached; anything
else loads when it is first used. `AssetSets.Act` is still set from the act, so the next room's own preload after the
Back keeps the right act. `LoadRun` falls from 551 to 275 ms (stepback) and 407 to 155 ms (back-cases), the room's
entry from 217 to 90 ms, and the GC pause from 203 to 120 ms. The fast-forward gets a little slower where it builds
monsters not yet loaded (533 → 612 ms with the check's switches), less than the preloads cost.

**Point 3: the run kept alive: not done.** The teardown (4–10 ms) and the run's scene (`NRun.Create`, 3 ms) cost
almost nothing; keeping the run would also save the map's generation (19–77 ms) and the tape's second read and the mod
check (43–100 ms): at most about 0.1–0.2 s of a Back, for loading a save into a live run, which the game has no path
for. Reading the tape once per replay session instead of at each Back is the cheaper half of that and is left as a
possible next step.

**Exactness.** Every sweep in every configuration was clean and equal to its baseline: back-cases 13/13 (once the
fix below was in), stepback-rooms in-fight and rewards 19/19 with engine states on and off (the same checksum counts
in each configuration). The final build (this change on Playback 0.9.115, engine tree d8cc60b0), with its defaults: back-cases 13/13,
back-more 2/2, back-v0111 2/2 (v0.111.0), stepback-rooms in-fight and rewards 19/19, each equal to its baseline; T0 OK on
v0.111, v0.113 and v0.114.

**A fix on the way: the combat replay writer turned back on inside a fight.** In this env (with `cairn_sim`) the
back-cases `autoplay` case failed on every build, 0.9.113 unchanged included: the Back pauses autoplay, the pause ends
the fast-forward, and ending it turned the run's `CombatReplayWriter` back on (`CombatReplaySwitch.Restore`). The writer
had been off since before the fight started, so it never recorded the fight's initial state, and the next action's
checksum threw `RecordInitialState must be called first`; the End Turn being issued was lost ("the game did not execute
it"). The writer now stays off until no fight is in progress, and the next replay step after the fight turns it on.
With it the case is clean again.

**Not tried in the game window.** A watched Back now fast-forwards at x25 in non-interactive mode under the screen
cover; the cover hides it, and the seek ends (the player's settings back) at the arrival, as before. It was measured
headless only.

### 8.39 L865GRZWSP5A's room saves match the game's from floor 13 on (2026-12-10, Playback 0.9.118)

§8.37 left 32 of L865GRZWSP5A's 49 engine room saves (`cairn-sim seek --all`) starting differently from the game.
Now every one matches the game's own room save, and all 49 start files replay their room clean but floor 4 (The Hunt's
kill after a mid jump, §8.37, looked into apart).

**How it was measured.** A plain replay with `--cairn-measure-undo --cairn-measure-dump-saves` (env `rs-l865ref`)
writes the game's own room-entry save at every room (`checks\gsave-TAPE-roomentry-START.json`, StepBack.cs); the
engine's start files hold the save for the same record. `tools\sweeps\savediff.py ENGINE_DIR GAME_DIR` diffs them field
by field. It leaves out what the game rebuilds on load or never reads, which differs on floors 2-12 too and those
replay clean: the map (`saved_map`, rebuilt from the seed), `map_point_history`, `visited_map_coords`, the profile's
`unlock_state`, `map_drawings`, `extra_fields`, timestamps, float rounding of the odds (0.2 vs 0.20000002), and the
shared relic grab bag's `ancient` and `event` lists, which the engine doesn't write: the game only ever removes from
the shared bag (`RelicCmd.cs`, `RelicFactory.cs`) and its treasure room pulls Common, Uncommon or Rare
(`RelicGrabBag.cs`), so they are never read.

**Fixes (engine, `cairn-sim/src/save.rs`, unit tests `sword_of_stone_saves_the_elites_defeated`,
`golden_compass_saves_its_golden_path_act`).**
- **Sword of Stone's `ElitesDefeated` (confirmed, run):** the save now writes the game's count up, `5 - counter`, from
  the engine's countdown (5 while unset). Floor 14's save says 1, as the game's. The load side is the game's own
  (`SwordOfStone.ElitesDefeated`, read as saved); the engine never reads a `SerializableRun` back. Floors 13-18 match.
- **Golden Compass's `GoldenPathAct` (confirmed, code and run):** `GoldenCompass.cs` saves the act index (from 0) it
  was obtained in, -1 before. The engine keeps the act from 1 in its relic counter, 0 unset (`sts2-content`
  `relics/shop_event.rs`); the save writes `counter - 1` and the relic is no longer a gap. Without it the game loaded
  -1: no golden path in act 2, so its `?` rooms rolled other room types (`ModifyUnknownMapPointRoomTypes`).
- **The RNG counters (§8.37's "more", confirmed, run):** none differ at room entry. The `UnknownMapPoint`, `Shuffle`
  and `Shops` counters §8.37 saw differ after a load from floor 20 on came from the missing `GoldenPathAct`: the game
  rolled the act's `?` rooms as unknown map points, not events. With it written, floors 19-52 replay clean.
- **Left, explained (not a fix):** `events_seen` is in another order (the engine's `visited_event_ids` is a
  `BTreeSet`, the game's a `HashSet` in visit order). The game reads it into a set and only asks `Contains`
  (`RunState.cs`, `RoomSet.cs`), and the state checksum doesn't hold it, so savediff.py compares it as a set
  (`--keep-order` shows it).

**Results (Playback 0.9.118, engine with the fixes, env `rs-l865sweep`).** All 49 start files as a loader sweep
(`-Trials`, inputs in the scratchpad): 48/49 rooms clean to their end; 14 jumps, all checksum-equal; trials 120/120.
Floors 19, 23, 33 and 35 now reach their fights. The 7 fights with decisions newly reachable by a start file (floors
14, 19, 21, 23, 33, 46, 52) are added to the `loader-l865` set (14 start files; baselines `loader-l865.tsv` and
`loader-l865-trials.tsv`), and the set's inputs synced to solomon. The whole-tape baselines are unchanged (they don't
use start files).
### 8.40 A second load paired a live monster with a dead one of its kind (2026-12-10, Playback 0.9.119)

**The case (confirmed, run, env `f4-hunt`).** §8.37's floor 4 of L865GRZWSP5A (two Corpse Slugs) jumped equal from #95
to #120, then differed at #145 (the enemy turn's end); the guard wrote the engine's state at #148 and again at #151,
and after The Hunt at #152 the state still differed: the fight never reached its `CombatEnd` (#154). Neither of the
leads in §8.37 was it (§8.23's Hunt rewards, Big Game Hunter): the game's log shows that both plays after a guard
write, the Strike at #148 and The Hunt at #151, were cancelled with `Attempted to play card ... with TargetType of type
'Any', but no target was passed`. The tape's target, combat ID 2, named no creature any more. A state dump at #152
(`--cairn-measure-dump-checksum=152`) of this run beside a whole-tape run (a jump to #151, §8.37: clean) showed The
Hunt still in hand, the energy unspent and the slug alive at 5 HP.

**The cause (confirmed, code and run).** `CombatLoader.LoadMonsters` paired each of the game's live monsters with the
engine's next monster of the same kind, in order. The first slug (uid 2, combat ID 1) died at #117 to The Hunt.
- The jump from #95: both slugs were live in the game, and the engine had uid 2 `removed_after_death` and uid 3 alive.
  Pairing in order was right: slug 1 was taken out, slug 2 kept.
- The guard's write at #148: the game had only slug 2, which paired with the engine's first Corpse Slug, the dead uid
  2. It was taken out, and the engine's uid 3, now with no game creature, was made new (`CombatState.CreateCreature`)
  under the next combat ID. Every later play at target 2 was cancelled.

A whole-tape jump to #151 and every trial (a load from the fight's first decision, both slugs live) don't hit it: it
needs a load while a monster of the same kind that died earlier is already out of the game's fight.

**The change.** `CombatLoadRules.PairMonsters` pairs by combat ID first: a game monster with combat ID c is the engine's
monster of its kind with uid c + 1, as the engine itself matches a tape's target (cairn-sim `driver.rs`
`enemy_index`: the uids follow the game's combat IDs one up, the player's creature first). The rest are paired as
before, with the next unpaired monster of their kind in order. Test: `CombatLoadRulesTests`
(`AMonsterPairsByCombatIdBeforeItsPlace`, `AMonsterWithoutAMatchingCombatIdPairsInOrder`).

**Checked (confirmed, run; Playback 0.9.118 with this change, engine d8cc60b07284, envs `f4-hunt` and `f4-hunt-111`).**
- `loader-l865`, the 7 start files of §8.37: 7/7 clean (floor 4 with one guard write left, at #148 for #145: the combat
  history the loader doesn't write, `history-skip:DamageReceivedEntry`, `MonsterPerformedMoveEntry`); trials 94/94.
  Whole tape: 16/16, 130/130, as before.
- `loader-rooms`: 88/89 clean (86/89 in the baseline), 87 jumps all equal, 19 guard writes (31). Two rooms that differed
  after a guard write are clean now: ER0ZY92QYFGU floor 40 (a Shiv's play at `targetid: 3`, #2836) and LHDBKP9JATAT
  floor 12 (a choice the game didn't ask for, #695). Inferred, not looked into: the same pairing.
- `loader-more` 6/6, `loader-v0111` with trials 12/14 and 236/236, `stepback-rooms` 19/19 in both passes: equal to
  their baselines.
- Rebased on §8.39 (Playback 0.9.119, engine engine-tree-8a685bb7e59b, env `f4-hunt`): `loader-l865`'s 14 start files
  14/14 clean, 14 jumps all equal, one guard write (floor 4); trials 120/120. Baselines `loader-l865.tsv` and
  `loader-l865-trials.tsv` rewritten from that run.
