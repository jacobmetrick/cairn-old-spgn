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
- **Open:** in about two thirds of hand-offs the first state checksum after loading differs, while every decision still
  matches (mentor-accuracy `sweep-results.md`). Undo built on E anchors inherits this until it's fixed.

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
| **To a floor (any room, far back)** | G if cached, else E from the engine cache | None, or a few records if the floor has no map move (each act's Ancient, see §5.4) | This is where the simulator earns its place. |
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
  - `max_energy` fixed at 3;
  - each act's Ancient floor has no map-move save.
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

Each step stands on its own and fits next to the seek work without touching the seek session's files.

1. **No-save reload path in Playback** (§1.3): reload a `SerializableRun` with `shouldSave: false` under the right
   `INetGameService`, plus id-counter fast-forward (§1.2). Test it on a G anchor taken in the same session. Seek needs
   this path too, to load E anchors without touching the profile, so it is the shared foundation. **Do first.**
2. **G anchors and "back to room entry / back one room"**: capture `ToSave(null)` and the cursor state at each
   `RoomEntered`, and add the step-back UI. There are no engine dependencies. This alone gives undo for every run type,
   co-op and modifiers included.
3. **In-room step-back** (B): re-feed from the room's G anchor to a record index. Measure it (§2's prototype) and run
   §1.2's checksum prototype.
4. **Seek hand-off by record index** (§5.1), in coordination with the seek session: the seek returns a
   `SerializableRun` + anchor index, Playback loads it via step 1 and runs the post-load check (§5.3).
5. **Engine snapshot / export cache** (§5.2): one engine pass exports every room, so E anchors behave like G anchors.
6. **Undo after Take over** (§3): keep capturing G after hand-off, read the branch tape for the re-feed, and add the
   `Rewound` event so Recorder starts a new branch.
7. **Mementos (M) as a cache** for the last N decisions, only if step 3's measured latency is not good enough.
8. **Shared replay mode** (§4.2), after the two-instance test.

Engine-side work that would widen E coverage, in order of payoff for the user's own runs: modifiers (sealed deck first),
relic props in the export, then co-op runs.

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
