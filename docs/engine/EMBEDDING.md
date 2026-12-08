# Embedding Spire Mentor's engine in Cairn Playback: plan (not built)

*Done: cairn-sim (RUST-DRIVER.md) replaced the Python scripts named below, which are deleted.*

Goal: Playback's seek runs the tape through the engine up to the target room, loads the engine's save, and replays
from there in the game. Today that path runs outside the game: `seek.py` (Python, `uv`, a local build of the
engine) writes a start file, and Playback's headless check loads it (cairn-playback branch `claude/sim-seek-start`,
docs/PLAN.md §6).

## What has to move into the shipped mod

| Piece | Today | Size |
|---|---|---|
| Engine | `sts2_rs`, a PyO3 module built from the fork (`cairn/modifiers`) | a large Rust workspace; the content crates are the bulk |
| Tape driver: records to engine actions (card numbering, targets by uid, potion slots, reward screens, events, Crystal Sphere, SealedDeck grid order, ...) | `tape_replay.py` on `replay.py`, about 1,800 lines of Python | the part that took the most work to get right (19 of 20 tapes, plus SealedDeck) |
| Save writer: engine state to `SerializableRun` | `save_export.py`, about 300 lines, on `debug_save_parts` | small |
| Decoding the tape's game payloads | Playback already does it with the game's own reader (`TapeDecoder`); `tape-convert` reuses that code | done |

Python can't ship: players have no `uv` and no Python. So the driver has to be rewritten in either Rust or C#,
whichever way the engine is embedded. That port is the real cost, not the embedding.

## The two ways to embed

### A. Native library in the game process (cdylib + P/Invoke)

A small crate in the fork, `sts2-ffi`, builds a `cdylib` with a C ABI of about five JSON-in, JSON-out functions:
`run_new(header)`, `run_apply(actions)`, `run_state()`, `run_save()` and `run_free()`. Playback loads it from its own
mod folder (`NativeLibrary.Load` with the absolute path, through a `DllImportResolver`).

- **Speed**: no process start, no copying. A 25-floor seek takes 0.4 s in the engine anyway, so this barely matters.
- **Crashes**: an engine panic would take down the game.
  - Every entry point needs a `catch_unwind` that turns a panic into an error result, and the release profile must
    keep `panic = "unwind"`.
  - An abort, stack overflow or out-of-memory still kills the game. The engine is safe Rust, so memory corruption is
    unlikely; deep recursion has not been seen.
- **Platforms**: one native file per OS and architecture the game runs on (Windows x64 today; Linux x64 and macOS if
  Playback supports them), built in CI.
- **Distribution**: one more file in the mod folder. Steam Workshop items can carry native DLLs; some antivirus
  tools flag unsigned native DLLs less often than unsigned executables.
- **Memory**: engine states are small, and clones per room (for undo) are cheap in-process.
- **Interface**: the boundary is a few coarse calls. With the driver in Rust, one call per seek, not one per action.

### B. Helper process (an executable spoken to over stdin/stdout)

A Rust binary (`cairn-sim.exe`) ships next to the mod. Playback starts it once and sends JSON requests: "here is the
decoded tape; give me the save at record S".

- **Crashes**: they're isolated. A panic ends the helper, Playback reports it and falls back to replaying from the start.
- **Speed**: about 50 ms to start, and the decoded tape (about 1 MB of JSON for a 48-floor run) crosses a pipe once.
  That's negligible next to the game's own load.
- **Lifecycle**: the helper must die with the game: a job object on Windows (Spire Mentor's mod already does this,
  `SimJobObject.cs`), and handling for a game that is killed.
- **Distribution**: an unsigned `.exe` in a Workshop item is more likely to be quarantined by antivirus or blocked by
  SmartScreen. Linux needs the executable bit set.
- **Testing**: the same binary runs from the command line in CI and in `sts2-envs`, with no game. That's what
  `seek.py` does today.

## Where the driver goes

Either way, put the tape driver in **Rust, next to the engine**, reading the decoded-record JSONL that `tape-convert`
writes today (Playback emits the same rows from its own decoder):
- the driver's lookups (hands, piles, creature uids, reward screens) are engine calls, so in Rust they're direct;
- one implementation serves the CLI (mentor-accuracy's regression runs, CI), the helper and the cdylib;
- the Python driver stays the reference until the Rust one matches it on every tape. `sim_check.py` can run both and
  compare.

The save writer moves too: either in Rust, emitting `SerializableRun` JSON (as now), or in C#, building it from
`debug_save_parts` with the game's own types. C# follows the installed build's schema automatically. Rust keeps the
whole seek in one place and testable without the game. I recommend Rust, because the save must also be testable
offline (`seek.py` checks it against the tape's next boundary row).

## Recommendation

**A, the native library, with a CLI built from the same crate for tests.**
- The seek is a handful of coarse calls, so the in-process interface stays small.
- Each call is guarded with `catch_unwind`, so an engine failure costs a fallback to the normal seek, not the game.
- There is no helper lifecycle to manage and no executable in the Workshop item.
- If panics that escape (aborts) show up in practice, the same crate can be built as B's executable without changing
  the driver. Only the thin C ABI or stdio layer differs.

## Order of work

1. **Driver in Rust.** Write the `cairn-sim` crate in the fork with the `tape_replay.py` logic, reading tape-convert's
   JSONL. Done when it matches the Python driver on the 20 usable tapes and the SealedDeck ones, checked by `sim_check.py`.
2. **Save writer in Rust.** Port `save_export.py` and close its known gaps: relic and card props, `max_energy` and the
   history stats.
3. **CLI.** `cairn-sim seek TAPE --record S --start OUT`, replacing `seek.py` in `sts2-envs`.
4. **cdylib and the Playback side.** Add a C ABI and `catch_unwind`. Playback's tape list and seek bar get "seek by
   simulation", which falls back to today's fast-forward when the engine refuses the run (unmodelled modifier,
   co-op, unknown build) or fails.
5. **Undo.** Keep engine clones per room entry, or export every room save in one pass, keyed by tape hash, engine
   commit and build. This matches the undo design (`docs/UNDO-VIA-SIMULATOR.md` on cairn-playback's
   `claude/vibrant-fermat-6dbf28`).

## Open questions

- **Builds.** The engine models v0.111.x, v0.113.x and v0.114.0. Each Playback build targets one game build, and the
  engine is told the tape's build, not the installed one. Fine, as long as Playback refuses a seek when the two differ.
- **Upstream.** The cdylib and driver could live in the fork only, or be offered upstream. The maintainer tends to
  reimplement PRs privately, so a fork branch is the dependable home, and anything upstream is a bonus.
- **Licensing.** Spire Mentor is MIT: ship its license text with the native library.
