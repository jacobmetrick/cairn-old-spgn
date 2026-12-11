# Hand-off: a recording format designed without SPGN's constraints (2026-12-10)

The design that answers it, with measurements: [`next-format.md`](next-format.md) (2026-12-10).

A thought experiment for a new session: if Cairn Recorder didn't have to conform to `.spgn`, what would its format be?
Nothing here is decided. The next session's job is to turn it into a design (and, if the user wants, a prototype),
checking each claim below against the code and tapes rather than taking it on trust.

## Where this came from

The C#-only seek study (`playback/docs/GAME-SEEK.md`, main e6757963, Playback 0.9.116) replaced the native simulator's
saves with the game's own room-entry saves (`RunManager.ToSave(null)`), kept from earlier clean replays
(`playback/src/CairnPlayback/GameSeekCache.cs`, flag `--cairn-game-seek`). It works: on N5WQALPVD6BR and 7X40QM2N7HKV,
seeks to floors 19, 30 and 46 matched every recorded checksum and landed in about 2.6 s, against 24–88 s of
fast-forward. Its weak point is the cold seek: a save exists only where some replay on this computer has already been.
Putting the game's saves into the tape would fix that, which raised the question of the format itself.

## Today's format, in brief (`spec/spec/core.md`)

- Magic `SPGN`, one CBOR header map, a body profile byte, one CBOR array head with the record count, the records, then a
  CRC-32C over the whole file (core.md §2).
- No compression.
- A recording in progress is a journal (body records without the container) plus a preamble that repeats most header
  facts. A finalizer turns it into a tape (core.md §11; E6 in-progress tapes).
- 19 Cairn extensions (E1–E20, `spec/spec/extensions/cairn.md`), several of them facts that belong in any header: game
  action IDs (E4), run start time (E16), the act list (E19), the build (E20).
- Optional full state dumps on checksum records: key 5 is `NetFullCombatState` as base64, key 6 the same state as text
  (core.md §6.8). Spirebird writes them by default (`dump_anchor_states`); Cairn Recorder's `dump_combat_states` is off
  by default.
- Two copies of the reader: `recorder/src/Spgn` and `playback/src/Spgn`, kept in sync by hand.
- Interop: Cairn Recorder's encoder reproduces four Spirebird tapes byte for byte (core.md, evidence levels). Spirebird
  Stats and Spire Codex journals are the other producers and consumers.

## Measurements behind the proposals (2026-12-10, game v0.114.0)

| What | N5WQALPVD6BR | 7X40QM2N7HKV |
|---|---:|---:|
| Lean tape (`.spgn`, no dumps) | 149 KB | 165 KB |
| Lean tape, gzip -9 | 39 KB | 45 KB |
| Tape with full dumps (Cairn Recorder repro mode) | 5.7 MB | 7.4 MB |
| Same, Brotli q11 one stream | 205 KB | 192 KB |
| 48 room-entry saves, raw JSON (indented, in start files) | 4.6 MB | 4.5 MB |
| Same, each gzipped alone | 465 KB | 453 KB |
| Same, gzip as one stream (32 KB window, too small) | 446 KB | 434 KB |
| Same, Brotli q11, 16 MB window, one stream | 18.5 KB | 20.3 KB |
| Same, Brotli q5 | 24 KB | 27 KB |

- Spirebird's tapes in the corpus (`cairn-tapes/spirebird`, 70 tapes): mean 8.6 MB, max 37 MB. One 11.6 MB tape is
  271 KB with Brotli in one stream.
- Consecutive saves differ by about 0.4 KB once compressed together; a save alone is about 95 KB raw, 10 KB gzipped.
- The floor-46 lesson: a game save doesn't hold the action/hook ID counters. Playback derives them from the tape
  (`playback/src/Spgn/RunCounters.cs`), and the derivation was one off (517 vs 518) after a choice the game settled by
  itself. Capturing the live counters at the save point fixed it.

Where the files are: the kept saves are in `sts2-envs\envs\gameseek-proto\host\AppData\Roaming\SlayTheSpire2\cairn-playback\seek-cache\`,
and the repro tapes with dumps in that env's `default\1\profile1\spirebird\outbox\`. Both are test data, not committed.

## The proposals

### 1. Container: append-only chunks, compressed, indexed

- The file is a sequence of chunks, each with a length, a CRC and a Brotli-compressed body. A footer index, written on
  close, maps record numbers, floors and checkpoints to file offsets.
- A crash loses at most the last chunk. A file with no footer is "in progress"; a reader rebuilds the index by scanning.
  No journal/tape split, no finalizer, no preamble repeating the header.
- Brotli keeps its window across chunks (flushed at each chunk boundary) so consecutive snapshots compress against each
  other. `System.IO.Compression.BrotliEncoder` is part of .NET, so the mods ship no native code (Workshop rule R1).
- Random access: a seek reads one chunk, not the whole file. Today the record count in the array head and the
  whole-file CRC mean a tape must be finalized and read in full.
- Open: how much the per-chunk flush costs in size (not measured); chunk size; whether a keyframe chunk should reset
  the window so it can be decoded alone.

### 2. Checkpoints are part of the format

- The game's own save (`SerializableRun`) at every map move and at each fight's end (the `pre_finished_room` save),
  stored like video frames: a full save every N floors, a diff from the previous save in between.
- One more at recording start, so a tape that begins on a continued save carries its starting state. Playback then
  needs no run-history lookup (`RunHistoryLookup`) and no simulator for those tapes.
- Next to each checkpoint, what the save doesn't hold: the action, hook, choice and reward ID counters, each player's
  leftover combat state (`cairn_player_combat` today, `StepBack.WithCombatLeftovers`), and mod state (E13).
- Expected cost: about +12–16% on a lean tape (table above), if compressed as one stream.

### 3. Record what the game counts, instead of inferring it

- Each action's assigned action ID and hook ID, each choice's choice ID, each reward set's ID, as they happen (a few
  bytes per record).
- This removes `RunCounters`' inference, including its gap logic for choices the game settles by itself, which was
  still one off at N5WQALPVD6BR floor 46.
- Facts later added as extensions (act list, run start time, build, custom-run flag, modifier settings) go in the
  header from the start.

### 4. Two layers for inputs

- Keep the meaning layer ("played card X on target Y", "took reward Z"), for analytics, the engine, Spire Codex and
  people.
- Add the game's own serialized input beside it: the net action or player-choice bytes as the game's `PacketWriter`
  writes them, which is what the game's own `CombatReplay` stores (events: GameAction, HookAction, ResumeAction,
  PlayerChoice).
- Playback then replays exactly what the game consumed and needs no per-action decoder. The raw layer is tied to the
  game version, which is why the meaning layer stays.
- Open: whether out-of-combat inputs (rewards, shop, events, map votes) all have a net-action form; the tape already
  shows map votes as `NetVoteForMapCoordAction`.

### 5. Checks: values always, dumps by exception

- Checksum values on every action (cheap; the backbone of a check).
- Full state dumps binary only (no text copy, which roughly doubles a dump tape's raw size), as diffs inside the
  compressed stream, and written only around a checksum that already differed or when someone opts in.

### 6. Schema and versioning

- Keep CBOR, but replace numbered extensions with one registry of record kinds and keys, plus a schema version and
  capability flags in the header ("records action IDs", "has checkpoints"). Readers check capabilities, not recorder
  history. Keep the rule that readers skip unknown items.
- One reader library shared by the Recorder, Playback and tape-convert, instead of two copies kept in sync.

### 7. Co-op

- One log for the whole run, each record tagged by seat, instead of one tape per seat aligned afterwards.
- Each seat's checkpoint and counters stored side by side.

## What to keep

The CBOR body, integer keys, the meaning-level records, Recorder-owned boundaries, checksums, the mod inventory and the
mod-state records.

## The trade-off

Conforming to SPGN buys interop with Spirebird Stats and Spire Codex journals, and the byte-for-byte match with
Spirebird's encoder. So the proposal includes an exporter that writes standard `.spgn` from the new format: everything
SPGN holds can be derived from it, not the other way round. The Recorder could then write only the new format and still
hand others a `.spgn`, and Playback could keep reading old `.spgn` tapes (with no checkpoints: cold seeks fast-forward
as today).

## Suggested next steps for the new session

1. Read `spec/spec/core.md`, `spec/spec/extensions/cairn.md`, `playback/docs/GAME-SEEK.md`, `playback/src/Spgn/RunCounters.cs`
   and `recorder/docs/FORMAT.md`, and check the claims above against them.
2. Measure the open questions: Brotli with a flush per chunk (size cost), save diffs (JSON patch or binary diff) against
   the one-stream numbers, and the cost of writing a checkpoint at each map move in the game (it already runs
   `ToSave` there when saving is on).
3. Write a design doc under `spec/design/` (format layout, record registry, checkpoint encoding, the `.spgn` exporter,
   migration of existing tapes). Ask the user before building it: it changes `spec/`, `recorder/` and `playback/`
   together.

Constraints for any prototype: C# only, no native code (Workshop rules, sts2-envs `docs/MOD-RULES-COMPLIANCE.md`);
the mods' own storage; generic mod handling only (root `CLAUDE.md`); tapes and saves are the user's data, copied into
git-ignored folders for tests, never committed.
