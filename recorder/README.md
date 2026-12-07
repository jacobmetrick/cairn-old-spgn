# Cairn Recorder

A Slay the Spire 2 mod that records each run to a local `.spgn` tape, the format the
[Cairn Playback](../spgn-replay) mod replays. It only records: no stats, no uploads, no network requests.
It was called SPGN Recorder (mod ID `SpgnRecorder`, folder `%APPDATA%\SlayTheSpire2\spgn-recorder`) before; the first
launch after the rename copies that folder's settings and unfinished-run journals and leaves the folder and its tapes
as they were.

Status: 0.5.1, built for game v0.113.0 and v0.114.0 (one build) and, as a separate build, v0.111.0. The writer is tested (see [docs/FORMAT.md](docs/FORMAT.md)).
In co-op, one player's tape also records the teammate's decisions, rewards, purchases and state (see "Co-op" in
docs/FORMAT.md); the teammate needs no mod. The co-op additions have been checked on one recorded v0.114.0 run, from the host's side.
Dev console commands are recorded too, with a header summary that tells whether a run used the console ("Dev console commands" in docs/FORMAT.md).

**Mod authors:** [docs/MOD-AUTHORS.md](docs/MOD-AUTHORS.md) says what Cairn records about a mod, what (if anything) a mod
needs to do to replay faithfully, and how to check it. Popular mods that have not yet declared their run-changing
config get a built-in declaration from `src/CairnRecorder/ModDeclarations.json`, used only while their manifest has no
`"spgn"` key.

**Mod state:** the parts of the run save that mods own are recorded at the run's first save and on a resume, and after
that, by default, only what changed, after each save that changed them (ModState occasion 3; "Mod state" in
docs/FORMAT.md). Set `mod_state_changes` to `false` in `config.json` to record only the run start, the resume and the
room-entry digests.

## Using it
1. Install (below) and start the game. The game log shows `[Cairn Recorder] Loaded …`.
2. Play. Each run is journaled to `%APPDATA%\SlayTheSpire2\cairn-recorder\journals` as you go, and turned into a tape in
   `%APPDATA%\SlayTheSpire2\cairn-recorder\tapes` when the run ends (victory, defeat or abandon).
   Save and quit keeps the journal; resuming continues it. While a run is going, `tapes` also holds
   `<seed>_<character>_…_inprogress.spgn`, the run so far with its resume point marked (result "in progress"); it is
   rewritten at each room entry and on save and quit, and removed when the final tape is written.
3. Replay a tape with Cairn Playback (formerly SPGN Replay); its README says which folders it lists. SPGN Replay 0.1.0
   listed only `%APPDATA%\SlayTheSpire2\spgn-replay\tapes` and Spirebird's outbox, so with that version copy the tape there.

While Cairn Playback (0.9.10 or later) replays a run, nothing is recorded. If you press Take over, or an in-progress
tape's replay reaches its resume point, the rest of the run is recorded as a new tape that starts with the replayed
tape's records up to that point (see "Replays and branched tapes" in docs/FORMAT.md). The replayed tape is never changed.

If Spirebird Stats is also loaded, both mods record; the log says so. This mod never writes to Spirebird's folders.
Settings are in `%APPDATA%\SlayTheSpire2\cairn-recorder\config.json`.

## Building
```powershell
.\build.ps1 -Install          # Release build, package in content/CairnRecorder, ZIP in artifacts, install, hash check
.\build.ps1 -GameTarget v0111 -GamePath 'C:\Games\Slay the Spire 2 v0.111.0' -Install   # separate build for game v0.111.0
dotnet test tests/CairnRecorder.Tests -c Release
```
Tests that compare against real tapes read `tapes/` at the repository root (git-ignored); copy tapes there.
On Linux the projects build against the native Linux game (`data_sts2_linuxbsd_x86_64`), by default in Steam's
folder `~/.local/share/Steam/steamapps/common/Slay the Spire 2`; pass `-p:Sts2Path=...` for another copy, and
`-p:Sts2DataFolder=data_sts2_windows_x86_64` to build against a Windows copy of the game instead.

### Game versions
`GameVersions.props` lists the game builds the mod compiles for, oldest first, as major.minor
(`<Sts2GameVersions>0.111;0.113</Sts2GameVersions>`). A build is listed only when the game changed something the
recorder has to handle; v0.114 changed nothing, so it builds as `v0113`. The project and `build.ps1` read this list;
nothing else names the versions.
- `GameTarget` is the version without its dot (`v0111`, `v0113`). It defaults to the newest entry; any other value fails
  the build. `build.ps1` also checks the game at `-GamePath`: the target must be the newest entry at or below its version.
- Building for a target defines one flag per listed build up to and including it: `v0113` defines `STS2_0111_OR_LATER`
  and `STS2_0113_OR_LATER`; `v0111` defines only `STS2_0111_OR_LATER`.
- Code for something a build introduced goes under that build's flag, `#if STS2_0113_OR_LATER`, and the older fallback
  under `#else` or `#if !STS2_0113_OR_LATER`. The flag stays on for every later build, so later versions need no edits.
- The newest target builds into `bin/Release` and packages `content/CairnRecorder`, whose manifest `min_game_version`
  must be that version (`build.ps1` checks). Older targets build into `bin/Release-vMMMM` and get a generated
  `content/CairnRecorder-vMMMM` with `min_game_version` set to that version.

To add a game build, for example 0.115: append it (`0.111;0.113;0.115`), set `min_game_version` in
`content/CairnRecorder/CairnRecorder.json` to `0.115.0`, and put what 0.115 changed under `#if STS2_0115_OR_LATER`.
The previous newest build becomes `-GameTarget v0113`, built against a copy of that game. `AuditedGameVersions`
(`src/SpgnWriter/TapeRecords.cs`) lists the exact game versions checked, separately.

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

`--rules FILE` takes the expected differences from a JSON rule file instead (the built-in Spirebird rules then apply
only when the two tapes come from different recorders, if the file says so); `RuleFile.cs` documents the format.
`--pairs ORIGINALS_DIR RERECORDS_DIR --rules FILE --out DIR` is the round-trip check: each tape in RERECORDS_DIR, a
replay recorded again with the test option `record_replays`, is paired with the tape it replayed (same seed and
recording player), compared, and written up in `DIR\summary.md` with one `.diff.txt` per pair. sts2-envs runs it as
`sts2env.ps1 rerecord ENV` with its `tools\rerecord-rules.json`. `--width N` shows longer strings (default 60).

## Layout
- `src/Spgn`: tape reader, copied from `spgn-replay` (container, CBOR, typed records, ID table, deck CRC, replay script).
- `src/SpgnWriter`: game-independent writer: CBOR encoder, record builders, journal, tape assembly.
- `src/CairnRecorder`: the mod: session lifecycle, game events, Harmony hooks, game-state snapshots.
- `tests/CairnRecorder.Tests`: round-trip tests through the reader, journal tests, byte-for-byte comparison with real tapes.

## Credits
The format comes from the documented description of Spirebird Stats tapes and from the tapes themselves. No Spirebird
code is included (Spirebird has no license).
