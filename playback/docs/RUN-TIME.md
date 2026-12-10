# Run time during a replay and after a hand-off (0.9.43, 0.9.46)

What the game's run timer shows while Cairn Playback replays a tape (0.9.46), and what the game records for a run's
time and history when Playback hands a replay to the player (Take over, or an in-progress tape's resume point), and
after seek by simulation starts from an engine-written save (0.9.43).

Marks: **[decompile]** read in the v0.114.0 `sts2.dll` decompile; **[run]** seen in a headless game in sts2-envs
(`runtime-handoff`, `replay-timer`, `replay-timer-coop`, 2026-12-05); **[code]** this repo or the engine's source;
**[inferred]** not tested.

## The game's timer

- `RunManager.RunTime` (seconds) = `_prevSessionRunTime` + `_activeRunTime` + seconds since
  `_startOfCurrentActiveRunTime`, or `WinTime` once the run is won. The `IsPaused` setter (the pause menu) folds the
  active stretch into `_activeRunTime` and stops the clock, **single player only**: in co-op the clock runs on while
  paused. `InitializeShared` sets `_prevSessionRunTime` to the save's `run_time` (0 for a new run) and restarts the
  clock. `ToSave()` writes `RunTime` as the save's and the history's `run_time`. **[decompile]**
- The top bar's `NRunTimer` is drawn by a Godot `Timer` with `WaitTime` 1.0: each timeout sets the label to
  `TimeFormatting.Format(RunManager.Instance.RunTime)`. Nothing else is cached; `CombatManager` (the win time) and
  `ScoreUtility` read the same getter. **[decompile]** So whatever the getter returns is what is drawn, within a second.
- A replay sets up a new run (`SetUpNewSingleplayer`: start time now, run time 0) **[decompile]**, **[code]**. Seek by
  simulation loads the engine's save, which writes `start_time` = now and `run_time` = 0 **[code]**. Without help the
  timer shows the replay's own wall time, fast-forward and loading included **[run]**.

## During a replay (0.9.46)

While a tape replay owns the run (from set-up to the end of the tape, playing, paused, stepping or stuck, until a
hand-off or a stop), a Harmony postfix on the `RunManager.RunTime` getter (`RunTimePatch`) returns the original
player's play time up to the last performed record: spgn-spec E12, key 23 summed within segments, less key 25 (paused),
as the game's own timer leaves pauses out; gaps between segments (save and quit) count nothing. **[code]**

- **A function of the record index only** (`HandOffRunTime.Clock.MsAt`, prefix sums built once per tape). Seek,
  fast-forward, seek by simulation and (later) rewind land on the target record's time because they only move the
  cursor. A replay started from a save (seek by simulation, a start point) uses at least its start record's time from
  the first frame, while the records before it are skipped. **[code]**, **[run]**
- **Between records it holds** at the last performed record's time; it does not advance towards the next record.
  Reasons: Playback's pace (decisions per second at the chosen speed, or the player's Step presses) has nothing to do
  with the recorded pace, so any interpolation would be invented; holding keeps the shown time exact and a pure
  function of the record, which seek and rewind need; and the label only redraws once a second anyway.
- **Pauses**: Playback's pause, stepping mode waiting for input, a stuck step and the game's pause menu perform no
  records, so the timer stays still. It also stays still in co-op, where the game's own clock would run on. **[run]**
- A getter postfix rather than writing the timer's fields every frame or record: no state to keep in step, nothing
  to undo at a seek or a stop, and co-op (where `IsPaused` does not stop the clock) needs no special case. Writing the
  fields would also be safe (only the getter reads them), but would have to be redone after every load. **[code]**
- **Old tapes and other producers**: records without E12 times (Cairn Recorder before 0.3.0, Spirebird, others) count
  nothing, so a wholly untimed tape shows a **frozen** 0:00:00 until the hand-off, and a partly timed one counts only its
  timed records. Chosen over the replay's own clock, which mostly measures fast-forward and loading, and to match what
  the hand-off sets. Spire Codex journals (no tape) keep the game's own clock. **[run]** (743C, coop_host_e17:
  Recorder 0.1.0, 0 s throughout)
- The win time and score read the same getter, so a replayed victory's `WinTime` is the tape's time **[inferred]**.
  Replays save nothing, so no `run_time` is written from it.

## At the hand-off (0.9.43)

At the hand-off, `ReplayController.HasHandedOff` turns the postfix off and `HandOffRunTime.Apply` sets
`_prevSessionRunTime` to the same tape time up to the last performed record and restarts the clock, so the player's
own time adds to it and the game's pause rules apply again. **[run]**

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
- `ReplayHistory`'s in-memory history for the game-over screen carries no run time **[code]**.

## Headless checks

- `--cairn-check-takeover=RECORD` (sts2env `check -TakeOver RECORD`) takes each single-player replay over once it
  has performed that record, through `TakeOver` and `HandOffToPlayer`, and keeps the run alive for a recorder as
  `--cairn-check-handoff` does. Its result is `taken-over`.
- `CAIRN_CHECK_TIMER=1` in a check's environment (`TimerProbe`) logs, after every step, the timer as the game reads
  it, the tape time and the game's own clock; once, after record `CAIRN_CHECK_TIMER_PAUSE` (default 30), it holds 3 s
  between records and then 3 s with `RunManager.IsPaused` set, logging before and after.

Results, 2026-12-05, Playback 0.9.46, game v0.114.0; expected values are independent sums of key 23 less key 25 over
the tape body decoded by spgn-spec's `spgn-dump` **[run]**:

| Tape | Case | Timer (s) | Independent sum (ms) |
| --- | --- | --- | --- |
| U06H (single player, Recorder 0.4.0) | #0, #1, #30, #58, #59 | 0, 0, 33, 54, 55 | 173, 181, 33,241, 54,867, 55,365 |
| U06H | 3 s between records, then 3 s game pause, at #30 | 33 throughout (game's own clock 23) | 33,241 |
| U06H | seek by simulation to floor 2 (start record 13): first frames, #13 | 22, 23 | 22,699 (#12), 23,108 |
| U06H | Take over after #60, fast-forward and after seek by simulation | 0:00:55 | 55,365 |
| E0TV (co-op host, Recorder 0.4.4, Downfall), both seats | #19, #30, #113 | 46, 70, 147 | 46,069, 70,104, 147,934 |
| E0TV | 3 s between records, then 3 s game pause, at #30 | 70 throughout (game's own clock 7 → 10) | 70,104 |
| 743C, coop_host_e17 (Recorder 0.1.0, untimed) | every record | 0 | no key 23 |

Played Take over in a window (sts2-envs PLAYED-RUNS scenario 26, 2026-12-09, Playback 0.9.112, game v0.114.0):
L865GRZWSP5A fast-forwarded to floor 5, Take over, Resume replay, Take over again, then a card played. The log said
"Run timer set to the tape's play time up to the hand-off: 0:05:17" (the replay's own clock was 0:00:28), and the top
bar's label read about 5:18 right after the move and counted on **[run]**. So the label shows the hand-off time and the
game's own clock carries on from it. The label during the replay could not be read: the replay panel (top right, 458 px
wide) covers it in a 960x600 window.
