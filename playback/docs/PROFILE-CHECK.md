# Where a headless check's time goes: a CPU profile (2026-12-10)

GAME-SEEK.md approach (a) asks whether replaying a tape through the game's model with no screens (no nodes) would be a
fast enough C#-only seek. FAST-HEADLESS.md found that pacing no longer limits a headless check: the time is synchronous
work inside each step. This profile splits that work, to estimate what a screen-free replay would cost.

## Method

- **Build and envs.** Cairn Playback 0.9.117 (main at 6c5c685e), game v0.114.0, sts2-envs `-Lean` (no full state
  dumps). Tape N5WQALPVD6BR (single-player victory, 48 floors, 51 rooms, 630 replay steps, 1707 records). Two envs:
  - `profile-bare`: Cairn Playback and Cairn Recorder only.
  - `profile-check`: what `sts2env.ps1 new` gives by default: also BaseLib, SpireCodex (from the installed game's
    mods) and the Spirebird template.
- **Profiler.** `dotnet-trace` 10.0 attached by PID to the headless, muted game (Godot .NET 9), profiles
  `dotnet-sampled-thread-time` (managed stacks of every thread, about every 3 ms here) and `gc-collect`, plus
  `Microsoft-Windows-DotNETRuntime:0x20000000D9:5` (method loads, so stacks get names). Three catches, all confirmed:
  - The rundown that names methods at the end of a trace never reached the file: the trace must be stopped while the
    game still runs (here at step 560 of 630), and method names come from the method-load events instead.
  - The sampler cannot sample while the runtime is suspended for a GC, so GC time comes from the GC pause windows
    (`GC/SuspendEEStart` with reason GC to `GC/RestartEEStop`), not from samples.
  - The sampler's own suspensions show up as non-GC `SuspendEE` events; they are filtered out by reason.
- **Step windows.** A scratch build (not merged) wrote each replay step's start and end time and kind from
  `StepTimings`. Each sample on the game thread is put in its step; each step kind's logged wall time is split by its
  samples, after taking out the GC pauses inside it.
- **Categories**, from each sample's stack:
  - *Recorder* and *other mods*: any frame from that mod's assembly (they only hook the game).
  - *Checksum*: any `ChecksumTracker`, `NetFullCombatState` or `XxHash` frame.
  - *Logging*: any `GD.Print` or game `Logging` frame.
  - Otherwise the nearest owned frame from the leaf: *Playback* (its own code, `Spgn` included), *nodes/Godot* (the
    Godot binding and the game's `Nodes`, `Vfx`, `Assets` and `mega_text` code), or *game logic* (the rest of
    `sts2.dll`).
- **Overhead.** Traced, the bare env's steps took 36.8 s twice; untraced 30.6 s. So the profiler adds about 20%. The
  shares below are from the traced runs. Time Godot spends in native code with no managed frame on the stack is not
  sampled, and is spread over the categories in proportion; the check renders about 1,560 frames, so this is small.

The traced runs were clean (630/630, 666 checksums compared, 0 differ). One more traced launch stalled before step 1
on the known preload race (`Invalid Task ID`, FAST-HEADLESS.md "Stalls"); the env's watchdog relaunched it clean.

## The split (bare env, average of two traced runs)

Milliseconds per step, and share of that step kind's wall time:

| Step kind | Steps | ms/step | Nodes/Godot | Game logic | Checksum | Logging | Playback | Recorder | GC |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| Card play | 415 | 35.6 | 21.4 (60%) | 6.6 (19%) | 0.9 (2%) | 4.4 (12%) | 0.3 (1%) | 0 | 2.1 (6%) |
| Turn start | 111 | 93.2 | 62.5 (67%) | 18.2 (20%) | 2.2 (2%) | 3.3 (4%) | 0.6 (1%) | 0 | 6.6 (7%) |
| Map move | 47 | 112.4 | 85.1 (76%) | 12.1 (11%) | 0.9 (1%) | 9.0 (8%) | 1.8 (2%) | 0 | 3.7 (3%) |
| Room entry | 51 | 67.3 | 35.3 (52%) | 13.0 (19%) | 0 | 3.1 (5%) | 1.4 (2%) | 0 | 14.5 (22%) |
| End of turn | 43 | 24.0 | 13.1 (55%) | 3.7 (15%) | 1.8 (8%) | 3.4 (14%) | 0.3 (1%) | 0 | 1.7 (7%) |
| End of combat | 27 | 23.4 | 12.4 (53%) | 3.2 (13%) | 0.5 (2%) | 5.7 (24%) | 0.6 (2%) | 0 | 1.2 (5%) |
| Other (1013 records) | 1013 | 1.3 | 63% | 16% | 1% | 12% | 5% | 0 | 1% |
| **All steps (36.8 s)** | | | **23.3 s (63%)** | **6.4 s (17%)** | **0.75 s (2%)** | **3.2 s (9%)** | **0.44 s (1%)** | **0** | **2.6 s (7%)** |

Logging varied between the two runs (2.2 s and 4.2 s): it is file output.

What is inside each category:

- **Nodes/Godot (63%).** Assets loaded on the spot (`AssetCache.LoadAsset`, about 3.8 s: the price of
  `skipCombatPreload`); card nodes moved between piles and redrawn (`CardPileCmd.MoveCardNodeToNewPileBeforeTween`,
  `NCard.Update*`, `NPlayerHand.AddCardHolder`); creature, room and background creation (`NCreature.Create`,
  `NCombatRoom.Create`, `NCombatBackground.AddLayer`); node pooling (`NodePool.DisconnectIncomingAndOutgoingSignals`);
  orb and card-fly VFX; text sizing (`MegaLabelHelper.EstimateTextSize`). About 1.8 s is Playback's input path into the
  screens (`ReplayController.Issue`) and 0.6 s its node search (`UiDriver.FindAll`).
- **Game logic (17%).** Mostly hook iteration (`CombatState.IterateHookListeners` → `get_Players` →
  `get_Creatures`, about 2.7 s), then map path pruning, localization formatting, JSON saves. About three quarters of
  these samples sit under a node frame. About half of all game-logic time is the model queried *by the screens*:
  `NCard.UpdateVisuals`, the cost colors, `NIntent.UpdateVisuals`, `NHandCardHolder.ShouldGlowGold`,
  `NEndTurnButton.HasPlayableCard`. The other half is model work reached directly or through a node that drives it (a
  tween's await resuming a command, `NMapScreen.TravelToMapCoord`, an event or reward button).
- **Checksum (2%).** `NetFullCombatState.FromRun` and serialization after every action, plus Playback's compare.
  About 1.2 ms an action. It is not where the time goes.
- **Logging (9%).** About 1.4 s is Playback's own log lines (`ModEntry.Log`, `ReplayLog.Line`), the rest the game's
  (asset warnings, card plays, monster moves).
- **Playback (1%)** and **Cairn Recorder (0%).** Their own code is negligible. A Lean Recorder does nothing heavy
  during a replay.
- **GC (7%).** 2.6–2.9 s of pauses, 27–31 gen-2 collections, most of them during room entries.

### Third-party mods in the default env

In `profile-check` (one traced run) the steps took 52.2 s against 36.8 s bare. 18.8 s (36%) of it ran under the
third-party mods: Spirebird's `RunResetPolicy.AtomicWrite` and `CaptureHistory` (by their names, a file write after each run save; 9 s
from the start of the launch), its recorder's `OnChecksumGenerated` (1.7 s), SpireCodex's reflection
(`Reflect.GetMember`, 2.9 s) and BaseLib's `CardModifier` hook (2.0 s). The 50–90 s per tape measured so far was in
envs with these mods. A check's speed depends as much on which mods an env carries as on Playback.

## What a screen-free replay (approach A) would cost

Per this 48-floor tape, from the bare env's 36.8 s (traced; 30.6 s untraced):

| Part | Today | Screen-free (estimate) |
|---|---:|---:|
| Nodes/Godot | 23.3 s | 0 |
| Game logic queried by the screens | about 3.2 s | 0 |
| Game logic that runs the game | about 3.2 s | about 3 s |
| Checksums | 0.75 s | 0.75 s |
| Logging | 2.2–4.2 s | about 1 s (Playback's lines; the asset warnings go) |
| Playback's own code | 0.44 s | about 0.5 s (a new driver, same order) |
| GC | 2.6 s | about 1–1.5 s (inferred: most allocation is node building) |
| Pumping continuations, one Godot frame each (about 1,560) | in the above | about 0.5 s (inferred) |
| **Total** | **36.8 s** | **about 6–7 s traced, so about 5–6 s untraced (range 4–8 s)** |

So a screen-free replay of a whole 48-floor run would take about **4–8 s**: about **5x** faster than today's
fast-forward without third-party mods (31–37 s), and 8–15x faster than the 50–90 s measured in envs with them. It
would still be about **5–10x slower than the Rust engine** (0.5–1.2 s). Per room that is about 0.1 s, so a cold seek to
floor 24 would take about 2–4 s, the same as approach C's 2.6 s for a floor already reached.

This assumes the third-party mods' hooks stay quiet. They hook the model (run saves, checksums), not only the screens,
so a screen-free replay would still run them unless it also turns saving off; in the default env they alone took
18.8 s.

## Verdict on approach A

Not worth prototyping now. The profile confirms that screens are most of the cost (63% node and Godot work, plus
about half of the game logic, which is the screens querying the model), so a screen-free replay would really be about
5x faster. But it would land at 4–8 s per run, still an order of magnitude from the engine, and its cost is high:
a second driver that re-implements every screen's model-side effect, and Harmony guards on the hundreds of
`TestMode` node paths without `TestMode`'s logic changes (GAME-SEEK.md). Approach C already lands on any floor reached
once in 2.6 s. The same profile points at cheaper wins inside today's fast-forward, each a switch like those in
FAST-HEADLESS.md: card-node visual refreshes and the model queries they make (`NCard.Update*`, cost colors, glow,
several seconds), assets loaded on the spot (about 3.8 s), Playback's own log lines (about 1.4 s), and, in an env,
third-party mods (about a third of the wall time). Revisit A only if a cold seek on the Workshop build must be well
under 10 s after those.
