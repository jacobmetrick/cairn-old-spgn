# Faster headless checks (0.9.33)

An unattended check (`--cairn-check`, run by `sts2env.ps1 check NAME`) replays each tape as a fast-forward
(`FastSeek`). 0.9.33 adds the replay switches of the UndoAndRedo mod (luojiesi/SLS2Mods, built for game v0.107.1),
each checked against the v0.114.0 code and measured on its own. Each switch can be turned off in
`cairn-playback/fast-check.json` in the game's user folder (`FastCheckOptions`). A missing file or key keeps the default:

```json
{ "timeScale": 25, "nonInteractive": true, "noHitStop": true, "noCombatReplays": true, "skipCombatPreload": true }
```

A fast-forward watched in the window keeps x4 and changes only one thing: hit stop is off. The other switches were
measured headless only. The exception (0.9.117) is a Back's fast-forward, which runs under the screen cover with the
defaults above (UNDO-VIA-SIMULATOR.md §8.38).

**Confirmed** means checked in the v0.114.0 decompile or measured. **Inferred** means reasoned but not tested.

## What was already on (0.9.4–0.9.7)

- Fast mode Instant, the frame rate uncapped and vsync off.
- Game time x4. x10 was tried in 0.9.6 and gave no gain.
- No card trails, no Punch Off show, hand cards snapped to their place, and the Fast room fade-in.

UndoAndRedo snaps hand cards too.

## UndoAndRedo, read from its source

When it replays a room (`RewindEngine.EnterReplayMode`), it does these things in order:

1. Wraps `NonInteractiveMode.AutoSlayerCheck`.
2. Sets fast mode to Instant.
3. Mutes sound effects.
4. Sets `Engine.TimeScale` to 25. Uncapping the frame rate and turning the render loop off are coded but switched off.

It also reports `NetSingleplayerGameService.Type` as `Replay` through a Harmony postfix, turns
`CombatStateSynchronizer.IsDisabled` on, skips `PreloadManager.LoadRoomCombatAssets`, and snaps hand cards.
It feeds actions with `EnqueueWithoutSynchronizing` and choices with `ReceiveReplayChoice`. It compares
`NetFullCombatState` checksums before each decision. A mismatch is only logged. It uses no `TestMode`.

## Measurements

The test set was 5 v0.114 tapes, 6 replays in all. They were run in one game launch per measurement, in the
`fast-headless` env (repro recording, so Cairn Recorder and Spirebird ran too). The tapes:

- 29DK4U7SKR7L, 7X40QM2N7HKV and N5WQALPVD6BR: single-player victories, 51 rooms each.
- CBT4L75XT6UB: a defeat, 15 rooms.
- UKZK8EKNGQ67_host: a Blitz co-op tape, replayed from both seats, 10 rooms each.

Each configuration ran twice, interleaved with the others, on a quiet machine. The times below are the averages of
the seconds the check reported. Every run of every configuration was clean, with the same state checksum counts:
852, 821, 72 (up to the first resume), 666, 317 and 317 compared, 0 differing. The end points were the same too:
every step of every tape was replayed.

**Seconds per check, 6 replays (round 2):**

| Configuration | Seconds | Change | Game CPU (s, one run) |
|---|---:|---:|---:|
| all off (0.9.32 behaviour) | 209.0 | | 220 |
| game time x25 | 194.5 | −7% | 209 |
| non-interactive | 200.3 | −4% | 181 |
| no combat replay files | 202.0 | −3% | 215 |
| no combat preload | 192.8 | −8% | 201 |
| all four, and no hit stop | 167.2 | −20% | 166 |

The confirmation run compared the 0.9.33 build's defaults with the old settings given in the file, two runs each. The
defaults took 180.7 s against 206.0 s, which is −12%. Game CPU was 173 s against 218 s, which is −21%. Peak memory was
about 1 GB either way: 983–1057 MB against 1034–1052 MB.

**Per tape, confirmation run (seconds, and seconds per room entered):**

| Tape | Old settings | 0.9.33 defaults |
|---|---:|---:|
| 29DK4U7SKR7L (51 rooms) | 52.5 (1.03) | 50.8 (1.00) |
| 7X40QM2N7HKV (51) | 54.9 (1.08) | 42.5 (0.83) |
| CBT4L75XT6UB (15) | 14.9 (0.99) | 13.8 (0.92) |
| N5WQALPVD6BR (51) | 44.5 (0.87) | 46.0 (0.90) |
| UKZK8EKNGQ67 host (Blitz, 10) | 18.5 (1.85) | 12.9 (1.29) |
| UKZK8EKNGQ67 as player 2 (10) | 20.8 (2.08) | 14.9 (1.49) |

Run-to-run noise on one tape is about ±5%, so N5WQALPVD6BR shows no real change. Short co-op tapes gain the most,
about 30%.

The step 1 baseline, on the unchanged 0.9.32 build, ran while another session's game shared the machine: 523 s and
810 s for the same 6 replays. It was all clean, with the same checksum counts as above. With that much noise, these
runs show the results stayed the same but cannot measure speed. The comparisons above use the "all off" setting of the
new build, which runs the same code paths as 0.9.32.

## Kept

- **Game time x25** (`timeScale`). Hand-card snapping and the absence of card trails make it safe: the out-of-memory
  failure seen at x10 in 0.9.3 did not come back in 18 replays. Gain: −7%.
- **Non-interactive mode** (`nonInteractive`). Playback wraps `NonInteractiveMode.AutoSlayerCheck`, as UndoAndRedo does.
  The wrap is renewed at each fast-forward, because the AutoSlayer's static constructor replaces the delegate.
  - Confirmed in the code: `ActionExecutor.ExecuteActions` awaits each action instead of polling it once a frame,
    combat pause is a no-op, and sound commands do nothing.
  - One catch, found and fixed here: in that path the executor never subscribes to the action's `JustBeforeFinished`.
    So the game made no post-action checksums (`RunManager.SendPostActionChecksum`), and `ChecksumCheck` would have
    compared nothing. Playback now subscribes itself just before each action runs (`NonInteractiveSwitch.BeforeAction`).
  - The first version subscribed again when an action resumed after a player choice. The game then sent 11 to 25
    extra checksums per tape (logged as "live ones without a recorded match"). It now subscribes once per action.
  - Gain: −4% wall, −18% CPU.
  - Risk (confirmed in the code): an action that finishes in the wrong state throws (`GameAction`) instead of logging.
    No tape hit it.
- **No combat preload** (`skipCombatPreload`). An asset that is not preloaded loads on the spot (more
  "Asset not cached" warnings). The preload also unloads old assets and forces a garbage collection. GC pause over the
  check fell from 23.4 s to 17.4 s. The managed heap ended at the same size (about 110 MB), and peak memory did not
  grow (see above). That answers the memory concern noted in PLAN.md for 0.9.6, at least headless. Gain: −8%.
- **No combat replay files** (`noCombatReplays`). The run's `CombatReplayWriter` is turned off at the first step and
  back on when the fast-forward ends, or, if it ends inside a fight, after that fight (0.9.117: turned on inside a
  fight it had not recorded from the start, the writer threw at the next action's checksum; UNDO-VIA-SIMULATOR.md
  §8.38). It only records and writes the game's own combat replay file. Gain: −3%, within
  the noise. Kept because it does no harm and writes nothing to disk.
- **No hit stop** (`noHitStop`, also in a watched fast-forward). Confirmed in the code: `NHitStop.DoHitStop` (Mecha
  Knight, Ceremonial Beast, Vantom) slows game time to x0.1, eases it back, and finally sets `Engine.TimeScale` to 1.
  Before 0.9.33, a fast-forward that met one of those monsters ran at x1 for the rest of the replay. Mecha Knight is in
  this test set. The hit stop only changes time.

## Rejected

- **`NetGameType.Replay`.** Confirmed in the code: under Replay, `ActionQueueSynchronizer.RequestEnqueue`,
  `RequestEnqueueHookAction` and `RequestResumeActionAfterPlayerChoice` have no case, so the game drops every action
  the local player starts. `CombatManager` does not enqueue `ReadyToBeginEnemyTurnAction`. Card and relic selections
  wait for a remote choice instead of opening a screen.
  - UndoAndRedo works with Replay because it feeds every action, hook action and choice itself
    (`EnqueueWithoutSynchronizing`, `ReceiveReplayChoice`).
  - Playback drives the game's own inputs and screens: rewards, shop, events, the map, and `ScreenAnswer`. Under
    Replay those inputs would be dropped. It would also change which code paths run, which is what the checks test.
  - Using it would mean rewriting how Playback feeds the game, so it was not tried.
- **`TestMode`.** Confirmed in the code, it changes game logic:
  - It auto-picks card selections (`CardSelectCmd`) and rewards (`RewardsSet`).
  - It gives test rest-site options and test event outcomes (CallingBell, Cauldron, LargeCapsule, ScrollBoxes).
  - It moves to map coordinates without travel, and makes `CombatStateTracker` throw on subscribers.
  - It creates no room or creature nodes, which Playback reads.
  - It also turns `ChecksumTracker` and the combat replay writer off at run start.
- **Muting sound effects.** Non-interactive mode already skips the sound commands, and a headless game has no audio
  output. Not measured.
- **Running without Cairn Recorder.** This is not a Playback switch. One run of all switches with Recorder removed
  from the env took 191.8 s, against 167.2 s with it. That is within the noise and gives no gain, so the recorder's
  repro dumps are not where the time goes.

## Where the time goes now

With every switch on, frames per replay fall by about 40% (29DK4U7SKR7L: 2567 → 1590). Each frame now costs more:
the remaining time is synchronous work inside each step. A card play costs about 32 ms in about 1 frame, a turn start
about 58 ms, and a map move about 144 ms (step timing table in the log). Game speed and frame pacing no longer limit a
headless check.

Inferred: most of that is the game's own work per action: action execution, the post-action `NetFullCombatState`
checksum, and node building. Making that cheaper would need a profiler, not a switch.

Profiled in PROFILE-CHECK.md (2026-12-10): node and Godot work is 63% of a check's step time, game logic 17%
(half of it the screens querying the model), logging 9%, GC 7%, the post-action checksum 2%, Playback 1% and Cairn
Recorder 0%. Third-party mods in an env (Spirebird, SpireCodex, BaseLib) added a third to the wall time.

## Stalls (for the Floor 2 hang work)

One of 26 check launches in this work stalled. That launch had only "no combat replay files" on. The env's watchdog killed it after 191 s with a quiet log (0.8 s CPU in 10 s), and the relaunch replayed everything
clean.

It stalled before step 1 of the first tape, during run setup. The last lines were
`Preloading 'characters=FOOL' assets... count=470 vfx=104`, then
`ERROR: Invalid Task ID at: wait_for_task_completion (core/object/worker_thread_pool.cpp:418)`.

That character preload is not one of the switches. The same Godot error shows up 1 to 7 times in almost every
launch's log without a stall. It is also the last error in the diag-hang env's stall logs from 20:59.

Inferred: a race in Godot's threaded resource loading during a preload, which sometimes ends in a deadlock instead of
an error. Log kept: `sts2-envs/envs/fast-headless/results/game/stall-20261204-225742-1.log`.
