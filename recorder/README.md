# SPGN Recorder

A Slay the Spire 2 mod that records each run to a local `.spgn` tape, the format the
[SPGN Replay](../spgn-replay) mod replays. It only records: no stats, no uploads, no network requests.

Status: 0.1.0, built for game v0.113.0 and v0.114.0 (one build) and, as a separate build, v0.111.0. The writer is tested (see [docs/FORMAT.md](docs/FORMAT.md)).
In co-op, one player's tape also records the teammate's decisions, rewards, purchases and state (see "Co-op" in
docs/FORMAT.md); the teammate needs no mod. The co-op additions have been checked on one recorded v0.114.0 run, from the host's side.

## Using it
1. Install (below) and start the game. The game log shows `[SPGN Recorder] Loaded …`.
2. Play. Each run is journaled to `%APPDATA%\SlayTheSpire2\spgn-recorder\journals` as you go, and turned into a tape in
   `%APPDATA%\SlayTheSpire2\spgn-recorder\tapes` when the run ends (victory, defeat or abandon).
   Save and quit keeps the journal; resuming continues it. While a run is going, `tapes` also holds
   `<seed>_<character>_…_inprogress.spgn`, the run so far with its resume point marked (result "in progress"); it is
   rewritten at each room entry and on save and quit, and removed when the final tape is written.
3. To replay a tape with SPGN Replay, copy it to `%APPDATA%\SlayTheSpire2\spgn-replay\tapes` (SPGN Replay 0.1.0 lists
   that folder and Spirebird's outbox, not this mod's folder).

If Spirebird Stats is also loaded, both mods record; the log says so. This mod never writes to Spirebird's folders.
Settings are in `%APPDATA%\SlayTheSpire2\spgn-recorder\config.json`.

## Building
```powershell
.\build.ps1 -Install          # Release build, package in content/SpgnRecorder, ZIP in artifacts, install, hash check
.\build.ps1 -GameTarget v0111 -GamePath 'C:\Games\Slay the Spire 2 v0.111.0' -Install   # separate build for game v0.111.0
dotnet test tests/SpgnRecorder.Tests -c Release
```
Tests that compare against real tapes read `tapes/` at the repository root (git-ignored); copy tapes there.

## Comparing two tapes of the same run
`tools/spgn-diff` compares, for example, Spirebird's tape and this recorder's tape of one run:
```powershell
dotnet run --project tools/spgn-diff -c Release -- SPIREBIRD.spgn OURS.spgn            # unexpected differences only
dotnet run --project tools/spgn-diff -c Release -- SPIREBIRD.spgn OURS.spgn --expected # also list the known ones
```
It prints both tapes' claims (result, floor, act, score, sessions), record counts per kind, and every difference.
Known, intended differences between the two recorders (recorder name, clock readings, the audited-version list,
rollback and discarded-decision counts, the custom-run flag, combat-state dumps) are labeled expected, with the reason.
Everything else is unexpected. Records are aligned by kind and type, so one missing record shows up as one difference
instead of shifting the rest. Exit code 0 means no unexpected differences. Copy tapes out first; the tool only reads them.

## Layout
- `src/Spgn`: tape reader, copied from `spgn-replay` (container, CBOR, typed records, ID table, deck CRC, replay script).
- `src/SpgnWriter`: game-independent writer: CBOR encoder, record builders, journal, tape assembly.
- `src/SpgnRecorder`: the mod: session lifecycle, game events, Harmony hooks, game-state snapshots.
- `tests/SpgnRecorder.Tests`: round-trip tests through the reader, journal tests, byte-for-byte comparison with real tapes.

## Credits
The format comes from the documented description of Spirebird Stats tapes and from the tapes themselves. No Spirebird
code is included (Spirebird has no license).
