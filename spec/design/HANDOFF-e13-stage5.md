# Handoff: E13 after stage 4 (mod builds and mod state)

For the session that continues E13 in Cairn Recorder, Cairn Playback and this spec. State as of 2026-12-04. Stages 1–4
are built, tested in a running game, merged and pushed. What is left is stage 5 and a few smaller items below.

Read in this order:
1. This note.
2. [`mod-declared-data.md`](mod-declared-data.md), the E13 design (cited as §n): §3.2 and §3.3 for stage 5.
3. `spec/extensions/cairn.md`, E10 and E13 (what is built, and the rules a writer follows).
4. [`HANDOFF-e13.md`](HANDOFF-e13.md) stage 4, for the full results of the test runs. Its "Where things are" table and
   rules date from before stage 1; this note replaces them.

Related design: [`mod-screen-choices.md`](mod-screen-choices.md), proposed E15 (choices on a mod's own screens). It is a
proposal from another session, not part of E13.

## Where things are

| What | Where |
|---|---|
| Spec | `C:\Users\jacob\Development\spgn-spec`, `main` at `577a68b` (pushed). E13 in `spec/extensions/cairn.md` |
| Recorder | `C:\Users\jacob\Development\cairn-recorder`, `main` at `22911ab`, **0.4.1** (pushed). Mod state: `src/CairnRecorder/ModSaveWalker.cs`, `ModStateCapture.cs`, `src/SpgnWriter/ModState.cs`; E10: `GameFacts.ModifierProps`; session start and the E10 skip: `RecordingSession.cs` |
| Playback | `C:\Users\jacob\Development\cairn-playback`, `main` at `b37277d`, **0.9.25** (pushed). Mod state: `ModStateReplay.cs`, `ModStateCore.cs`; E10 restore: `RunSetup.ModifierWithProps`; mod screens: `ScreenAnswer.cs`; unsupported list: `docs/UNSUPPORTED-MODS.md` |
| Both mods installed | In the real game's `mods` folder, with matching hashes |
| Test environments | `C:\Users\jacob\Development\sts2-envs` (`sts2env.ps1`, see its README) |
| Tape tool | `C:\Users\jacob\Development\spgn-spec\.build\spgn-dump\spgn-dump.exe summary\|dump <tape>` |
| Game code | `sts2.dll` v0.114.0. One type at a time: `DOTNET_ROLL_FORWARD=Major ilspycmd -t <full type name> sts2.dll` |
| Mod sources | Downfall `lamali292/Downfall` `062b370` (a Workshop copy, 0.1.28, in `sts2-envs\mod-builds\workshop\`); ARAM: Mayhem `s1f102500012/HextechRunes` `dd79723` (Workshop copy there too); Auto-Anthonyology `mewcodex/AutoAnthony` `6518a31`; Ultimate Custom Run in `C:\Users\jacob\Development\ultimate-custom-run` (the user's local build 1.99.0, branch `integration`) |

## Rules

- Never stop or close the user's game. Install with `./build.ps1 -Install`; the recorder's `AGENTS.md` describes
  swapping a locked DLL.
- Never print Steam IDs or tokens.
- Tapes and saves are the user's data. Copy them into `tapes/` (git-ignored) or scratch before reading. Never commit
  them. Never write into the game's or Spirebird's folders.
- Spirebird has no license: never copy its code.
- The mods make no network requests.
- ARAM: Mayhem only in sts2-envs test environments, with its telemetry off (see `mod-builds\workshop\README-workshop.txt`).
- `src/Spgn` is shared by the recorder and `spgn-replay`; keep them in sync, and avoid changing it.
- No Workshop publish.
- Merge into `main` and push when tests pass and the real-game test is green.
- English; separate confirmed facts from inferences in docs.
- Tests: `dotnet test tests/CairnRecorder.Tests -c Release` (134 pass) and `dotnet test tests/CairnPlayback.Tests -c
  Release` (161 pass, 18 skipped).

## Decisions the user made

- **No per-mod work in Cairn.** Fix things generically, or list the mod as unsupported. Don't build adapters for one
  mod.
- **Unsupported mods are listed by hand, with reasons**, in cairn-playback `docs/UNSUPPORTED-MODS.md`: ARAM: Mayhem
  (single-player rune picks never reach the tape) and Auto-Anthonyology (Card Tinkering edits). ARAM: Mayhem: Extra
  Expansion Pack is listed as probably affected.
- **Ultimate Custom Run's Handpicked is not on that list.** It is the user's own change to the mod. Its screen keeps the
  picks in the mod's own state and returns that state, not the screen's result, so Playback's `ScreenAnswer` leaves it
  empty and the mod throws. The fix belongs in the mod: return the picks as the screen's result.

## What stage 4 established

All confirmed in running games unless marked.

- **Downfall** (Guardian, with a resume, tape `ATG47Z09J41Q`): clean 83/83; checksums 112/112; room-entry digests 8 of
  9 compared, 0 differ. BaseLib's `save_dict_*` data came out right without the resume-path restore.
- **Ultimate Custom Run** (Defect, with a resume, tape `3LSQY8J4D56A`): no ModState, slider values in E10 run params
  key 8, clean 51/51; digests 3 of 4 compared, 0 differ. The resumed room's digest is never compared; that is by design.
- **E10 reads `ModifierModel.ToSerializable().Props`** (Recorder 0.4.1). A mod can add values there in a postfix (Ultimate
  Custom Run adds its sliders to the game's own modifiers), which `SavedProperties.From` misses. Playback rebuilds
  modifiers with `ModifierModel.FromSerializable`, where such a mod reads them back. The ModState E10 skip now covers
  resumes (occasion 2) as well as run start.
- **Playback's `ScreenAnswer`** (0.9.23–0.9.24) answers a mod's screen that works like the game's card screens, from a
  choice the mod sends through `PlayerChoiceSynchronizer`. `ScreenAnswer.CompleteAsync<TResult>` is the one entry point,
  kept separate from where the answer comes from, so a proposed E15 record could feed it. A replay that reaches a mod
  screen with no recorded choice stops there, naming the screen.
- **Mod state Playback cannot apply** (entries without `props`, or outside the run's live models) is listed once in
  the log and not waited on.

## Next: stage 5, declared config and the code contract (§3.2, §3.3)

Only Downfall needs it among the top 25 (`"spgn": {"config": ["PrismaticOption"]}`).

- Read `spgn.config` from the mod's manifest. Entries are BaseLib properties (through `ModConfigRegistry`) or `mod:` /
  `user:` file pointers.
- Find `SpgnModState.Capture()` / `Restore()` by name in the mod's assemblies.
- Playback applies config in memory only, and puts the player's values back before the game quits (BaseLib saves its
  config on quit).
- The game ignores an `spgn` key in a mod manifest: confirmed (§10, prototype 4), offline and in a running game.
- Done when: Downfall's `PrismaticOption` is recorded and restored in a real run, and a mod with no `spgn` key still
  produces the same tape as now.

## Smaller open items

- **The full resume-path restore** (§10 prototype 1). Needed only if a mod's state is in members other than `props`.
  Nothing has needed it so far.
- **Downfall's Snecko pool pick** goes through `ScreenAnswer` on the game's `NChooseACardSelectionScreen`. It is built
  but has not been seen in a real replay.
- **Auto-Anthonyology** is unsupported from its source alone; there is no tape of it.
- **READMEs for Recorder 0.4.1 and Playback 0.9.25** do not mention the E10 change yet (the commit messages and this
  spec do).
- **For E15, if it goes ahead:** Handpicked shows that completing the screen's task is not enough when a mod keeps the
  answer in its own state.

## Test environments in use

| Environment | What it is |
|---|---|
| `e13-downfall`, `e13-downfall-check` | Downfall 0.1.28 run and its replay check |
| `e13-ucr`, `e13-ucr-check` | Ultimate Custom Run 1.99.0 runs and their replay check. The `e13-ucr` game was left running |
| `e13-aram` | ARAM: Mayhem 0.10.3, telemetry off. Its `tapes\` also holds a copy of `BC4CTTQ7JP0D`; deleting it was refused, so it is still there |

Working with them:
- `sts2env check` refuses while that environment's game is running. Replay in a separate check environment instead,
  and never close the user's game.
- `sts2env new` and `mods` copy Cairn Recorder, Cairn Playback and Spire Codex from the real game's `mods` folder, and
  BaseLib from the Workshop. Spire Codex needs BaseLib, so keep BaseLib. Other mods, such as Ultimate Custom Run, are
  copied in by hand.
- Tapes go to `envs\<name>\host\AppData\Roaming\SlayTheSpire2\cairn-recorder\tapes`. Copy them into cairn-recorder
  `tapes\` before reading them (`tapes\e13-downfall\`, `tapes\e13-ucr\`; the ARAM tapes are in `tapes\e13-live\`).
