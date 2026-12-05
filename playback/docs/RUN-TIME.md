# Run time and run history after a hand-off (0.9.43)

What the game records for a run's time and history when Cairn Playback hands a replay to the player (Take over, or an
in-progress tape's resume point), and after seek by simulation starts from an engine-written save.

Marks: **[decompile]** read in the v0.114.0 `sts2.dll` decompile; **[run]** seen in a headless game in
`sts2-envs/envs/runtime-handoff` (2026-12-05); **[code]** this repo or the engine's source; **[inferred]** not tested.

## The game's timer

- `RunManager.RunTime` = `_prevSessionRunTime` + `_activeRunTime` + seconds since `_startOfCurrentActiveRunTime`, or
  `WinTime` once the run is won. The `IsPaused` setter folds the active stretch into `_activeRunTime` and stops the
  clock (single player only). `InitializeShared` sets `_prevSessionRunTime` to the save's `run_time` (0 for a new
  run) and restarts the clock. `ToSave()` writes `RunTime` as the save's and the history's `run_time`. **[decompile]**
- A replay sets up a new run (`SetUpNewSingleplayer`: start time now, run time 0) **[decompile]**, **[code]**. Seek by
  simulation loads the engine's save, which writes `start_time` = now and `run_time` = 0 (`cairn-sim/src/save.rs`,
  engine 313ea5f) **[code]**. Either way, before 0.9.43 the timer at a hand-off showed the replay's own wall time,
  fast-forward included: 0:00:05 and 0:00:03 at record #60 of a tape whose player had taken 55 s to get there **[run]**.

## The fix

At the hand-off, before `PlaybackStatus.HandedOff`, `HandOffRunTime` sets `_prevSessionRunTime` to the tape's play time
up to the last performed record and restarts the clock, so the player's own time adds to it. Play time is spgn-spec
E12: key 23 summed within segments, less key 25 (paused), as the game's timer leaves pauses out. Gaps between segments
(save and quit) are not counted, as the game does not count them. Untimed records (Recorder before 0.3.0, Spirebird)
count nothing. **[run]**: 0:00:55 after Take over at record #60, from the start and after seek by simulation to floor
2, matching an independent sum of the tape (55,365 ms, no pauses, one segment).

Difference from the game **[inferred]**: records a resume undid keep their time in E12, while the game's timer goes
back to the save's `run_time`; a tape with such records gives a slightly longer time than the original game showed.

## History file and other saves

- Replays (new runs, saved-run starts and engine saves alike) run with `ShouldSave` false **[code]**. `OnEnded`
  then skips progress, achievements, `RunHistoryUtilities.CreateRunHistoryEntry`, metrics upload and
  `DeleteCurrentRun`; `RunSaveManager` writes no run save **[decompile]**. Take over keeps that run, so a taken-over
  run writes no history file, no `current_run.save` and no progress **[decompile]**; none appeared in the test
  profile **[run]**. It cannot overwrite the original run's `saves/history/<start_time>.run`.
- The live run's `_startTime` is the replay's own (its set-up time, or the engine save's "now"), not the original's
  **[decompile]**, **[code]**. So even a save would not collide by name. Nothing else in the game is keyed by it except
  `SaveManager`'s stale-save check, which deletes a `current_run.save` whose `start_time` already has a history file
  **[decompile]**; a replay writes neither.
- The top bar's `NRunTimer`, `CombatManager` (the win time) and `ScoreUtility` read `RunManager.RunTime`
  **[decompile]**, so after the hand-off they all count from the time set here. `ReplayHistory`'s in-memory history
  for the game-over screen carries no run time **[code]**.

## Headless check

`--cairn-check-takeover=RECORD` (sts2env `check -TakeOver RECORD`) takes each single-player replay over once it has
performed that record, through `TakeOver` and `HandOffToPlayer`, and keeps the run alive for a recorder as
`--cairn-check-handoff` does. Its result is `taken-over`.
