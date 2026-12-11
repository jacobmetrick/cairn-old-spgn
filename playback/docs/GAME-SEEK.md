# Seek without the native simulator: a feasibility study (2026-12-10)

MegaCrit's Workshop rules forbid native libraries and P/Invoke (sts2-envs `docs/MOD-RULES-COMPLIANCE.md`). Playback's
seek by simulation (`SimSeek`) loads `cairn_sim`, a native build of `engine/`, so it can't ship on the Workshop. This
study asks whether Playback can seek with C# only, using the game's own compiled code rather than a second copy of it.

## What the simulator does for Playback today

`cairn_sim` answers three questions, all from the tape's rows (and, for a tape that starts mid-run, the run history):

| Call | Input | Output | Used by |
|---|---|---|---|
| `seek` | tape rows, floor N, game version | a `SerializableRun` save at the map move into floor N, and its record | `ReplayController.StartAsync` (seek to a floor), `BulkCheck --cairn-check-simseek` |
| `fight_end_save` | tape rows, record after a CombatEnd | the save at that fight's end (reward screen) | `StepBack` |
| engine states (`EngineStates`, `CombatLoader`) | tape rows, room | the combat state at each decision of a fight | `StepBack`, mid-combat targets (UNDO-VIA-SIMULATOR §8.8–8.36) |

The replay then loads the save with the game's own load path (`SavedRun.SetUp`, `RunSetup.StartFromSave`) and checks
every boundary and checksum from there. So the simulator only ever *produces a game save* (or a combat state); the game
does everything after that. Anything else that produces the same save can replace it.

## The approaches

### (a) Replay the tape headless through the game's own model and command layer

This is what the fallback already does: fast-forward (`FastSeek`) runs the real game with `FastModeType.Instant`,
game time x25, NonInteractiveMode, no hit stop, no combat replay files and no preload. It is exact (every checksum is
checked on the way) and C# only. Measured (FAST-HEADLESS.md): about **1 s per room**, so a 50-room run takes about
50 s to its end. The remaining time is synchronous game work per step (card play ~32 ms, turn start ~58 ms, map move
~144 ms), not pacing.

Going further, running the model with no nodes at all:

Checked in the v0.114.0 `sts2.dll` (ilspycmd, 2026-12-10):

- **The switches exist.** `NonInteractiveMode.IsActive` (`TestMode.IsOn || AutoSlayer`) makes `ActionExecutor` just
  `await action.Execute()` instead of polling a Godot frame per step, and `Cmd.Wait` returns at once (also when
  `NGame.Instance == null`). Under `TestMode` several hundred node, VFX and FTUE paths return early, `RunManager` fades
  and the map screen are skipped, and `RunManager.SetUpTest(state, service, disableCombatStateSync, shouldSave: false)`
  starts a run. Actions go in through `ActionQueueSynchronizer.RequestEnqueue`; ends of turn through `PlayerCmd.EndTurn`.
  Some awaits still hop (`Task.Yield` in `CombatManager.AfterAllPlayersReadyToBeginEnemyTurn`), so the pump is async
  continuations on the game thread, not a synchronous loop, but with no per-frame cost.
- **But `TestMode` changes game logic** (FAST-HEADLESS.md "Rejected"): auto-picked bundles and rewards, test rest-site
  and event outcomes, map moves without travel, `ChecksumTracker.IsEnabled = !TestMode.IsOn`. And the game's test
  project, the thing that drives a whole run headless, is not shipped: `sts2.dll` has only the runner nodes and helpers
  (`TestCardSelector`, `TestRngInjector`).
- **And Playback drives the game through its screens** (rewards, shop, events, map, `ScreenAnswer`), which are nodes. A
  node-free driver would feed every action, hook action and choice into the model directly, as the UndoAndRedo mod does
  under `NetGameType.Replay` (`EnqueueWithoutSynchronizing`, `ReceiveReplayChoice`), and re-implement every screen's
  model-side effect (reward claims, shop buys, event options, map votes) that Playback now gets by clicking.
- **Side effects:** `ShouldSave` gates the run file and the end-of-run writes (progress, run history, metrics), but a
  combat win writes progress regardless (`CombatManager` → `SaveManager.UpdateProgressAfterCombatWon`,
  `SaveProgressFile`). `SaveManager.MockInstanceForTesting` swaps in an in-memory file layer; anything headless must use
  it or patch those calls, since an off-screen run would otherwise mark progress. (`AchievementsUtil.Unlock` is empty
  in this build.)
- **Verdict:** feasible in principle, and it is the only game-code route to a fast *cold* seek, but it is a second
  driver beside Playback's (every screen twice), it must turn on `TestMode`-style switches without `TestMode`'s logic
  changes (Harmony on each guard), and its speed gain is modest: PROFILE-CHECK.md measured node and Godot work at 63% of a headless check and
  estimates a node-free run at 4–8 s per 48-floor run (about 5x faster, still 5–10x slower than the engine). Not
  prototyped here; PROFILE-CHECK.md recommends against it for now.

### (b) Clone or serialize the in-memory state and step it off-screen

- **Run state between rooms:** yes, entirely in memory: `RunManager.ToSave(room)` → `SaveManager.ToJson`/`FromJson` →
  `RunState.FromSerializable` → `SetUpSavedSingleplayer` (Playback's `SavedRun.SetUp` without its profile writes). This
  is approach (c)'s mechanism.
- **Combat state:** no. `SerializableRun` holds no piles, creatures or powers (only `PreFinishedRoom`), and there is no
  restorable combat serializer; `NetFullCombatState` (the checksum's input) is a one-way snapshot. A live object-graph
  copy (UndoAndRedo's memento, anchor **M** in UNDO-VIA-SIMULATOR §0) works only for positions this session has played
  through, so it serves undo, not seek.
- **Stepping a clone off-screen:** the game has one `RunManager.Instance`, one `ActionQueueSet` and one
  `CombatManager.Instance`; a second, hidden run beside the shown one isn't supported by the game's singletons. Stepping
  forward means stepping the one live run, which is (a).
- **RNG:** `Rng` keeps the full generator state (`SerializableRng`: counter plus `state0..state3`) and every run and
  player RNG set is in the save and in the checksum, so a clone of the run is exact for RNG.
- **Verdict:** as a seek it reduces to (c) at room boundaries and to (a) inside a room.

### (c) Load the game's own save at a checkpoint, then step the rest

The game makes a full run save at every map move (`RunManager.ToSave(null)` in `EnterMapPointInternal`) and when a
fight ends. A replay runs with saving off, but Playback already catches each of those save points
(`ReplaySavePoint` → `StepBack.OnSavePoint`/`OnRoomEntered`) and keeps the save in memory as a start point (anchor
**G** in UNDO-VIA-SIMULATOR §0). Those saves are the game's own, so they have none of the simulator's export gaps; their
only limit was that they lived for one session.

- **Feasibility:** proven pieces. The load path is the one `SimSeek` already uses; the save is made by the game.
- **Classes:** `RunManager.ToSave`, `RunSaveManager.SaveRun` (patched point), `JsonSerializationUtility`,
  `SaveManager.FromJson<SerializableRun>`, `RunState.FromSerializable`, Playback's `SavedRun.SetUp`.
- **RNG:** every `Rng` is in the save with its full generator state. The action, hook, choice and reward ID counters
  are not. The prototype keeps the live action and hook IDs beside the save; the rest come from the tape
  (`RunCounters.Before`), as they do for an engine save.
- **Rendering:** the load builds the room's nodes as a normal resume does; nothing is decoupled, and nothing needs to
  be.
- **Speed:** one room load, independent of the floor.
- **Risks:** a save is only valid for the same tape bytes and the same game build (the cache key holds both). It needs a
  replay to have *reached* that room once (a cold cache falls back to fast-forwarding). Saves are written only inside
  Playback's own folder; nothing touches the profile (`SavedRun.SetUp` already skips `IncrementNumReloads`).

### (d) Rewrite the game logic in C#

A clean C# simulator, written to run in lockstep with the game: the same thing `engine/` is, in C# instead of Rust,
so it would be allowed on the Workshop.

- **Feasibility:** possible in principle, and the only option that can answer a *cold* seek to any floor in
  milliseconds and give a combat state at any decision without the game having been there.
- **Size:** `engine/sts2-rs/crates/sts2-core` and `sts2-content` are about 500,000 lines of Rust together (tests
  included), built over months, and still diverge on some tapes (sim-coverage notes: 17 of 33 Sealed Deck tapes and 19
  of 20 earlier ones run to the end). A C# port would start at zero coverage and must follow every game patch twice.
- **RNG / rendering:** none of the game's; the rewrite owns both.
- **Speed:** like the engine (whole run in well under a second).
- **Risks:** version drift is the whole cost; a second copy of the game logic is exactly what the user's hunch wants to
  avoid. Also licensing: `engine/` was built from the decompilation with a provenance gate (`engine/PROVENANCE.md`); a
  C# port that reads closer to the decompiled C# makes that gate harder, not easier.
- **A smaller port** (only the seek path: run to floor N and write a save) is still most of the engine, since reaching
  floor N needs every card, relic, event and fight on the way.

## Chosen approach and the prototype

**Chosen: (c), the game's own room-entry saves, kept across sessions** (`GameSeekCache.cs`, behind the flag
`--cairn-game-seek`; a check takes `--cairn-check-gameseek=FLOOR`). With the flag off nothing changes: `SimSeek` and
fast-forward work as before.

How it works:
1. During any replay with the flag on, at each save point the game would hit (`ReplaySavePoint`, saving off) Playback
   already takes `RunManager.ToSave(null)`; at the room entry that follows, `StepBack.OnRoomEntered` turns it into a
   start point. `GameSeekCache.Keep` writes it to `cairn-playback/seek-cache/<game version>-<tape SHA-256>/fFFF-rRECORD.cairnstart.json`,
   only while the replay is clean (no divergence, no differing checksum).
2. With each save it also writes the live action and hook ID counters (`cairn_counters`, read from
   `ActionQueueSet._nextId` and `ActionQueueSynchronizer._nextHookId` at the save point). A game save doesn't hold
   them, and the tape's derivation (`RunCounters.Before`) can be one off. Without them, the first prototype run lost
   every checksum after floor 46 of N5WQALPVD6BR (74 of 97 differed). A diff of the two replays' dumps showed
   `combat.lastExecutedActionId` was the only differing field: 518 against 517. With the live counters, that run is clean.
3. A seek to floor N (`ReplayController.StartAsync`, before `SimSeek`) loads the newest kept save at or before N, through
   the same `StartFromSave` path an engine save takes, and fast-forwards any rest.

**Evidence** (sts2-envs env `gameseek-proto`, game v0.114.0, headless, muted, 2026-12-10):

| Tape | Seek from | Steps | Checksums from the landing | Result |
|---|---|---:|---:|---|
| N5WQALPVD6BR (Sealed Deck, 48 floors) | start (fills the cache) | 630/630 | 666/666 | clean |
| N5WQALPVD6BR | kept save, floor 19 | 630/630 | 413/413 | clean |
| N5WQALPVD6BR | kept save, floor 30 | 630/630 | 319/319 | clean |
| N5WQALPVD6BR | kept save, floor 46 | 630/630 | 97/97 | clean |
| 7X40QM2N7HKV (51 rooms) | start (fills the cache) | 657/657 | all | clean |
| 7X40QM2N7HKV | kept save, floors 19, 30, 46 | 657/657 each | 370/370 at floor 30 | clean ×3 |

All checksum comparisons are of the recorded full state (`NetFullCombatState`), the same check every replay runs.

**Time to land on the floor** (from the replay's start to its first step there):

| | floor 19 | floor 30 | floor 46 |
|---|---:|---:|---:|
| fast-forward from the start, N5WQALPVD6BR | 24.5 s | 36.4 s | 60.0 s |
| fast-forward from the start, 7X40QM2N7HKV | 36.6 s | 50.5 s | 87.9 s |
| kept save (any floor) | 2.6–2.7 s | 2.6 s | 2.6 s |

The first replay of a launch costs another ~4.5 s for the game's asset warm-up (7.0–8.3 s); a replay from the start pays
that too. A kept save is about 70 KB (48 floors: 3.3 MB).

**Limits of the prototype:** it seeks fast only into the part of a tape that an earlier replay on this computer reached.
A cold seek still fast-forwards at about 1 s per room. A seek can also fill the cache in the background while the
player watches.

## What remains for a full replacement of `SimSeek`

- **Cold seeks.** A first seek into an unseen part of a tape fast-forwards (~1 s per room). Options, cheapest first:
  - fill the cache when a tape is imported (a hidden check-speed replay);
  - have Cairn Recorder write the game's own room-entry save into the tape at each map move (a spec `E` entry: about
    70 KB a floor uncompressed, so it needs compression or deltas). This would make every new tape seekable at load
    cost with no replay at all;
  - (a)'s node-free driver, if measured to be much faster than the screen-driven fast-forward.
- **Fight-end saves** (`SimSeek.TryFightEndAsync`, step back to a reward screen): keep the game's combat-end save the
  same way (`StepBack.KeepCombatEndSave` already builds it in memory).
- **Mid-combat states** (`EngineStates`, `CombatLoader`): no game save exists inside a fight. A C#-only step back inside
  a fight is a room-entry load plus an in-game re-feed of the room's actions (option B in UNDO-VIA-SIMULATOR §1),
  or the in-memory copy (M) for positions already played. Both are slower than the engine's combat states.
- **Co-op:** not tried; `current_run_mp.save` loads the same way (`StartPoint` docs), and the counters need each
  player's choice and reward IDs too (not in `cairn_counters` yet).
- **Cache housekeeping:** a size cap and eviction; a key that survives an in-progress tape growing (hash only the
  records before the save, not the whole file); invalidation when Playback's load path changes.
- **Storage:** move the cache with the rest of Playback's files to `ModStorage.For(id)` (rule R5, MOD-RULES-COMPLIANCE
  item 3).
- **Workshop build:** compile `SimSeek` (its `DllImport`/`NativeLibrary`) out of the Workshop package and turn the game
  seek on by default there.

## Workshop rules

Checked against sts2-envs `docs/MOD-RULES-COMPLIANCE.md`:

| Rule | Prototype |
|---|---|
| R1 C# only, no native code or P/Invoke | Yes: managed C# only (`System.Security.Cryptography.SHA256`, `System.Text.Json`, reflection reads of two game fields). It needs no `cairn_sim`. `SimSeek.cs` still has its `DllImport`, so a Workshop build must exclude it. |
| R2 No launching programs | Yes: none. |
| R3 No runtime code or `Assembly.Load` | Yes: no `Assembly.Load*`, `Reflection.Emit` or `DynamicMethod`. It adds no Harmony patches; it uses the existing `ReplaySavePoint` patch. |
| R4 No hidden code | Yes. |
| R5 Own storage | Writes only under Playback's own folder (`user://cairn-playback/seek-cache`), like the rest of Playback today; moves to `ModStorage.For(id)` with them. It reads no other mod's files. |

Side effects on the profile: none. The kept saves are taken from a replay that runs with saving off, and they load
through `SavedRun.SetUp` (no `IncrementNumReloads`, no run file). No `current_run*.save` was written in the test env.

## Open risks

- **Game-version drift:** the cache key holds the game version, so a patch empties it rather than loading a stale save.
  Two reflected fields (`_nextId`, `_nextHookId`) may be renamed; then the counters are left out and the tape's
  derivation is used, as for an engine save.
- **Trust in the kept save:** a save is kept only while every check so far matched. A replay that was clean but wrong in
  a field no checksum covers would carry that into later seeks. The same risk applies to any start point.
- **Counters beyond action and hook IDs:** choice and reward IDs still come from the tape (with `ChoiceIdSettle`).
  They matched in every run here.
- **Only two tapes and one game version** were tested. The loader and step-back sweeps (`tools\sweeps`) are the
  broader test to run next, with kept saves in place of engine saves.
- **(d), a C# rewrite of the game logic:** not recommended (see above). If cold-seek speed turns out to matter more than
  this design allows, the Recorder-embedded saves give the same speed without a second copy of the game.
