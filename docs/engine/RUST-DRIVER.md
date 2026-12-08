# The tape driver in Rust: measurements and plan

**Status (2026-12-05): done.** cairn-sim is the only tape driver; the Python driver and its comparison scripts
are deleted (§6). The Python file names below are history.

This follows `EMBEDDING.md` (option A: a native library in the game process, with a CLI from the same crate).
Changes to that plan are marked **Change**.

## 1. Where a Python replay spends its time

Measured by `bench_driver.py` (wall clock, `time.perf_counter`, a timing proxy on every `RunManager` call).

Six tapes that replay to the end (2026-12-05, `replay` profile engine, `.venv/Scripts/python bench_driver.py ...`).
Seconds per whole tape. "step" = `take_action` (and `debug_win_combat`); "getters" = every other `RunManager` call
(`available_actions`, `debug_save_parts`, `combat_state`, ...); "driver" = the rest of the Python, with the timing
proxy's own cost (0.7 us a call) taken out. A cargo build was running at the same time, so the absolute numbers
are a little high; the split is what matters.

| tape | rows | floors | load JSONL | step | state_to_dict | getters | driver | total | engine calls |
|---|---|---|---|---|---|---|---|---|---|
| 5FR49WVKDAD7 | 1334 | 33 | 0.01 | 0.02 | 0.10 | 0.04 | 0.12 | 0.30 | 9,471 |
| RUTS54Z312JV | 1830 | 48 | 0.01 | 0.03 | 0.15 | 0.05 | 0.15 | 0.40 | 13,936 |
| 29DK4U7SKR7L | 2079 | 48 | 0.01 | 0.03 | 0.21 | 0.07 | 0.18 | 0.51 | 15,764 |
| D6GZXMY4FSE9 | 2429 | 48 | 0.01 | 0.03 | 0.24 | 0.06 | 0.20 | 0.57 | 18,477 |
| ST60VAQ1W5RV | 2831 | 48 | 0.02 | 0.04 | 0.36 | 0.07 | 0.26 | 0.77 | 22,777 |
| ER0ZY92QYFGU | 3407 | 48 | 0.02 | 0.05 | 0.43 | 0.07 | 0.29 | 0.89 | 28,307 |

What this says:
- **Engine stepping is 3-6% of a replay** (0.02-0.05 s for a whole run). The earlier cProfile estimate of about
  1.0 s "in the engine" counted the marshaling as engine time.
- **`state_to_dict` is the largest share, about 45%**: the driver asks for the whole combat state as a Python dict
  to read the hand, piles and encounter. In Rust the driver reads the `CombatState` directly, so this mostly goes.
- **The driver's own Python is about a third.** Loading the JSONL is about 2%.
- A whole 48-floor tape takes under 1 s in Python. Speed was never what argued for Rust; shipping without Python is.
  In the game the costs that remain are writing the rows (Playback's decoder, measured in step 5) and the game's
  own load of the save.

**Change:** none to the plan. The port doesn't need to chase speed: a close port that keeps the dict-shaped views
where that keeps it simple is fine, and the hot path (hand and pile lookups) is the place to read engine structs
directly.

## 2. Shape of the port

**Crate.** `crates/cairn-sim` in the fork (branch `cairn/seek-ship`), depending on `sts2-core`, `sts2-content` and
`sts2-wire`, never on PyO3. `crate-type = ["rlib", "cdylib"]`, plus a `cairn-sim` binary.

| Module | Ports | Notes |
|---|---|---|
| `tape` | `tape_replay.load`, `undo_to_save` | rows stay `serde_json::Value`, as tape-convert writes them |
| `driver` | `replay.Driver` (the parts `TapeDriver` uses) and `tape_replay.TapeDriver` | calls `sts2_core::run_manager::RunManager` directly; dict-shaped views come from `sts2_wire::emit` |
| `history` | `history_start.py` | mid-run tapes; the run history is an input, not a file lookup |
| `save` | `save_export.py` | step 3 |
| `seek` | `seek.py` | hand-off points, start file |
| `ffi` | new | C ABI, every entry in `catch_unwind` |

**Port style.** A close, function-for-function port, keeping the Python's names, so the two can be read side by
side and a fix found in one can be found in the other. Python dict views of engine state (`available_actions`,
`reward_screen_entries`, `state_to_dict`, ...) map to the same `serde_json::Value`s, because `sts2-py` already
builds them from `sts2_wire::emit`; a view that `sts2-py` builds inline moves into `sts2-wire` (or `cairn-sim`) so
there is one copy.

**Parity.** `cairn-sim replay TAPE` prints the same result JSON as `tape_replay.py` (status, floor, last record,
decisions, plays, checks, divergences). `parity.py` runs both on every tape in `work/tapes/jsonl` and diffs.

**Result (fork 13fc94e, mentor-accuracy 7b4f700).** `cairn-sim replay` gives the same result as `tape_replay.py` on all
90 tapes `tape_run_all` runs (89 to the end, 1 diverged), every field identical, divergence details and the three
mid-run tapes' start reports included. `cairn-sim run-all` reproduces all 124 rows of `tape-results.json`.
Time over the 90 tapes: Python 40.7 s, Rust 34.0 s (one process per tape), 23 s for `run-all` in one process; a whole
48-floor tape takes about 0.6 s. That's only slightly faster than Python, which the split above doesn't explain
(engine stepping is about 5% of the Python run): the port probably still builds dict-shaped views (state as JSON)
where Python did. Fast enough for an in-game seek, so left as a follow-up.

`sim_check.py` (sts2-envs' simulator step) now replays tapes with `cairn-sim` when it's built
(`.cache/spire-mentor/sts2-rs/target/replay/cairn-sim.exe`, or `CAIRN_SIM`), and with `tape_replay.py` otherwise or with
`--driver python`.

## 3. Should the Python driver go? (the user asked, 2026-12-05)

Yes, once the Rust driver matches it on every tape:
- Two copies of the same 2,600 lines of tape logic would drift, and every fix (there were dozens this month) would
  have to land twice.
- Until parity, Python is the reference and `parity.py` compares the two.
- After parity, `tape_run_all.py` becomes `cairn-sim check-all` (same `tape-results.*`), the results file becomes a
  golden test in the fork, and `tape_replay.py`, `save_export.py` and `seek.py` are deleted. `replay.py` stays
  only as long as `run_all.py` (Spire Codex journals) is still wanted.
- What would be lost: the interactive diagnostics in `work/` (peek, rngwalk, decktrace, ...), which step the engine
  from Python. Keep them by exposing the Rust driver through `sts2-py` (`TapeDriver` stepping one row at a time,
  with the engine reachable), not by keeping a second driver.

## 4. The C ABI (step 5)

One request/response call, JSON in and out, so the interface never has to change shape:

```c
int32_t cairn_sim_call(const char *method, const uint8_t *req, size_t req_len, uint8_t **resp, size_t *resp_len);
void    cairn_sim_free(uint8_t *resp, size_t resp_len);
```

- `method`: `version` (engine commit, supported builds, modelled modifiers), `handoffs` (hand-off points of the
  rows), `seek` (rows + target record (+ run history) -> start file JSON, or a refusal).
- Return 0 with a response, 1 with `{"error": ...}` (refusal or divergence), 2 for a caught panic. Every call is in
  `catch_unwind`; the release profile keeps `panic = "unwind"`.
- Playback decodes the tape with its own `TapeDecoding` (the code tape-convert links) and writes the rows with its
  `TapeRows.cs`, the one row writer: tape-convert compiles that file too (since Playback 0.9.42), so fix rows there. It
  makes one call per seek.

## 5. Status (2026-12-05, fork branch `cairn/seek-ship`)

- **Save writer, seek and C ABI are in `cairn-sim`** (`save`, `seek`, `ffi` modules; `cairn-sim seek` takes
  seek.py's options). `save_parity.py` compares every hand-off save with `seek.AllDriver`'s: on the 87 tapes Python
  can export (3,227 saves) they differ only in the fields the Rust writer adds (card and relic props, per-floor
  player stats, the gap list, and potion ids such as `SHIP_IN_A_BOTTLE` that save_export.py's `snake` got wrong).
  The 3 mid-run tapes, where seek.py raises `KeyError: 'action'` on the fast-forward's moves, export in Rust.
- Every Rust start file matches the tape's next state checkpoint, or differs only by an effect of entering the room
  (the save is written before it): 3,188 match, 103 such room-entry differences, 0 mismatches.
- Gaps still open: relic props the engine doesn't model (skins, Archaic Tooth / Dusty Tome / Pael's Tooth cards,
  Golden Compass, Sea Glass, Touch of Orobas, Pael's Wing, Fur Coat's coords); history choices (card, relic, potion,
  event, rest and ancient choices, potions used, transforms are written as a removal and a gain).
- **Speed.** A Rust replay of ER0ZY92QYFGU takes 0.31 s wall (77 ms of it process start) against Python's 0.69 s in
  process. Most of the earlier Rust time was `number_new_cards` building the whole combat state on every row of a
  fight; it now reads the card uids off the engine.

## In the game (2026-12-05, sts2-envs `simseek-native`, v0.114.0)

Cairn Playback (branch `claude/sim-seek-native`) installed by extracting its release zip into the environment's mods folder
(CairnPlayback.dll, CairnPlayback.json, cairn_sim.dll 8.8 MB at engine 9270f4e, LICENSE-spire-mentor.txt), then
`.\sts2env.ps1 check simseek-native -NoSim -SimSeek 20`:
- Playback loaded `cairn_sim.dll` from its own folder, the engine made the floor-20 save in-process, and the game loaded it.
- 29DK4U7SKR7L (from record 781) and ER0ZY92QYFGU (from record 1228) replay to the end (717/717 and 1354/1354 steps),
  every decision matching. The full tapes replay clean.
- The first state checksum after the hand-off differs (records 786 and 1230). **Python seek.py's saves at the same floor
  give exactly the same differences**, so this is an existing save-fidelity gap, not something the port introduced.
  Follow-up: find which field differs (`diag/dumpsummary.py` on a repro build), as was done for N5WQALPVD6BR.
- **Resolved (2026-12-05, env `simseek-cksum`, repro dumps).** Five gaps, each found by `diag/dumpsummary.py`:
  - Playback `RunCounters` (load side): an action resumed after a choice made in combat takes a new action ID, and a
    choice the game settles itself leaves a gap in the choice IDs (Spirebird tapes record no `action_resumed`); a
    rest-site HEAL always opens a reward set (`HealRestSiteOption`, empty or not); and every counter restarts at a
    resume (ER0ZY92QYFGU resumed at record 1021), so counting runs from the last `SessionRecord`.
  - Engine: Book of Five Rings' counter is the game's running `CardsAdded` (the engine reset it at 5).
  - Save writer: Pael's Legion's / Byrdpip's `Skin` from `RunRngSet::named`; and `cairn_player_combat` (turn
    number, energy, stars as the last fight left them, a key the game skips), which Playback puts back on the
    player, since the game keeps `PlayerCombatState` after a fight and the checksum reads it.
  - Result: 29DK4U7SKR7L and ER0ZY92QYFGU from floors 8, 20, 33 and 40 and nine sweep cases (simseek-sweep.md)
    replay with 0 differing checksums.

Not covered in the game yet: mid-run tapes (the engine refuses without the run history; Playback doesn't pass it),
Linux and macOS builds of the library.

## 6. The Python driver is gone (2026-12-05)

Parity held on every tape, so §3 was carried out:
- **Deleted**, their job done: `tape_replay.py` (driver), `history_start.py` (mid-run fast-forward), `save_export.py`
  (save writer), `seek.py` (hand-offs and start files), `parity.py` and `save_parity.py` (Python against Rust: 90/90 tapes
  identical, 3,227 saves identical up to the gaps the Rust writer closed), and `bench_driver.py` (the timing in §1).
  They are in git history (mentor-accuracy e404c87 and earlier).
- **Golden test** in the fork (`cairn/modifiers` 0377446c), `crates/cairn-sim/tests/golden.rs`: `tests/golden/tape-results.json` holds the
  `tape-results.json` rows (tape file names left out), and `CAIRN_TAPES=<mentor-accuracy>/work/tapes cargo nextest run
  -p cairn-sim` fails when any tape's row moves; skipped without `CAIRN_TAPES`, since the tapes are user data. The
  committed, anonymised fixture `tests/fixtures/first-floors.jsonl` always runs against
  `tests/fixtures/first-floors.result.json`. `CAIRN_GOLDEN_UPDATE=1` rewrites both after a deliberate change.
- **`tape_run_all.py`** is a thin wrapper: inventory and conversion (tape-convert), run histories copied from the game,
  then `cairn-sim run-all`, then `tape-results.md`. **`cairn-sim seek`** replaces seek.py (README).
- **Diagnostics** step the same driver from Python: `sts2_rs.TapeDriver(jsonl_text, history=None)` in `sts2-py`
  (`step()`, `run_to(s)`, `row`, `rm`, `piles()`, `combat()`, `actions()`, `belt`, `num_of`, `result()`), and
  `sts2_rs.tape_deck_crc`, `tape_why_not`, `TAPE_RUN_RNG`, `TAPE_PLAYER_RNG`. The scripts that were loose in `work/`
  are now in `diag/`; the one-off before/after-take hooks (rsdbg, zwdbg, phdbg) became `diag/rowdbg.py`, which looks
  before and after each row (the binding steps rows, not single actions).
- **Kept:** `replay.py`, `journal.py`, `run_all.py`, `inventory.py`, `trace.py`: the Spire Codex journal driver, which
  `sim_check.py` still uses for `.jsonl` journals in a test environment. `sim_check.py` replays tapes with the
  cairn-sim binary when built, else with `sts2_rs.TapeDriver` (`--driver exe|module`).

## 7. No Python (2026-12-07)

The last Python left the everyday checks. `tapes.why_not` was the only use of the engine's Python module (`sts2_rs`,
`uv sync`, about 10 minutes and `PYO3_PYTHON` per worktree); the rest of the glue only ran tape-convert and cairn-sim.

- `tape_run_all.py` + `tapes.py` became `tape-run-all.ps1` on `cairn-sim run-all --spgn ... --md` (inventory,
  conversion, run histories copied from the game, the rows, `tape-results.md`; the hand triage is `triage.json`).
- `sim_check.py` became `sim-check.ps1` on `cairn-sim check` (headers, conversion, the run-history lookup, one
  `cairn-sim replay` process per tape, the result files and `summary.json`). Its `--driver module` is gone.
- `cairn-sim why-not` prints the rule (`run_all::why_not`) for one header: the reason and exit code 1, or nothing
  and 0.
- `probe.py` and `diag/` (on `sts2_rs.TapeDriver`/`RunManager`) were retired, in git history before this change.
- `pyproject.toml` and `uv.lock` are gone; `setup-worktree.ps1` builds cairn-sim instead of `uv sync`.
- Checked: on the same copies of `work/tapes`, `tape-results.json` was identical to `tape_run_all.py`'s (Python wrote
  CRLF line ends, cairn-sim LF), and `tape-results.md` differed only in its "Generated by" line; the converted tapes
  and copied histories were identical. `sim-check.ps1` gave the same result files and lines as `sim_check.py` on
  envs reg-cairn114, full-1206-resume, v0114-resume2 and resume-cksum and on the three mid-run tapes (history in the
  target folder, in the harness's copies, and none).

The engine fork's `sts2-py` crate (and its `tape_why_not`) stays for the fork's own Python users; nothing here uses it.
