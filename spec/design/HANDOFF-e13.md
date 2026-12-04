# Handoff: implementing E13 (mod builds and mod state)

> **Stages 1–4 are done (2026-12-04).** For the current state, the rules and what is next, read
> [`HANDOFF-e13-stage5.md`](HANDOFF-e13-stage5.md) first. This note keeps the original plan and the stage results.

For the session that starts building E13 in Cairn Recorder and Cairn Playback. Read this first, then the design:
[`mod-declared-data.md`](mod-declared-data.md) (sections cited as §n below). The survey of the Workshop's top 25 mods is
in [`workshop-top-25.md`](workshop-top-25.md).

## Where things are

| What | Where |
|---|---|
| Design, survey, this note | `spgn-spec`, branch `claude/cranky-bartik-d03783` (commits `14d3449`, `b1e2eb8`, `fc78e89`), not pushed |
| Recorder | `C:\Users\jacob\Development\cairn-recorder`, `main` at `1c37492`. Game facts in `src/CairnRecorder/GameFacts.cs`, hooks in `Patches.cs`, `RecordingSession.cs`, config in `RecorderConfig.cs`; tape layout in `src/SpgnWriter/TapeRecords.cs` and `TapeBuilder.cs`; tests in `tests/CairnRecorder.Tests` |
| E10 today | `TapeRecords.cs`: `ModifierProps` → run params key 8 (line ~28–43); read in `GameFacts.cs` |
| Playback | `C:\Users\jacob\Development\cairn-playback` (`main` at `301ce6f`): `src/CairnPlayback`, `src/Spgn` (reader, shared with the recorder's `src/Spgn`; keep them in sync) |
| Game code | `sts2.dll` v0.114.0, decompile with `DOTNET_ROLL_FORWARD=Major ilspycmd -p -o <dir> sts2.dll` (ilspycmd needs .NET 8; roll-forward works) |
| Library and mod sources read | BaseLib v3.4.9 (Workshop 3737335127, decompiled); RitsuLib `BAKAOLC/STS2-RitsuLib` `d1e0665`; ARAM: Mayhem `s1f102500012/HextechRunes` `dd79723`; Downfall `lamali292/Downfall` `062b370`; Watcher `lamali292/WatcherMod` `33814b7`; Auto-Anthonyology `mewcodex/AutoAnthony`; Ultimate Custom Run in `C:\Users\jacob\Development\ultimate-custom-run` |

## Rules that carry over

- No push, no PR, no Workshop publish without asking the user. spgn-spec is public.
- Never print Steam IDs or upload tokens. Co-op saves and tapes hold net IDs that can be Steam IDs.
- Copy tapes and saves into a scratch or `tapes/` folder before reading them. Never write into the game's or
  Spirebird's folders.
- Never stop or close the user's game. Install with `./build.ps1 -Install` (recorder `AGENTS.md` describes swapping a
  locked DLL). A full game restart loads new code.
- Every tape must still parse with `SpgnTape.Parse` with a valid CRC: `dotnet test tests/CairnRecorder.Tests -c Release`.
- Document every new number in `spec/extensions/cairn.md` when it is built (the design's Appendix A is the draft text),
  and in `schema/spgn.cddl` (Appendix B).
- Cost: send large reads (decompiled code, mod sources) to an Explore subagent that returns only the answer.

## First: check the numbers

E13's numbers wait on E12 (decision timing). E12's draft adds record keys 22–27 to every record kind and no record
kind. Before writing code, read `spec/extensions/cairn.md` on spgn-spec `main` and the E12 session's branch:
- if E12 is final and took no kind 14 and no keys 30/31: use kind **14**, keys **30**/**31**, header **130**/**131**;
- otherwise take the next free ones and update the design's Numbers section and appendices.
- If E12 ended up with a different extension number, E13 becomes the next one.

## Stages

Each stage ends in something that works and is tested on its own. Commit per stage, on a branch.

### Stage 1: inventory (§2, §14): no prototype needed

Preamble key 30 / header key 130, Session key 30 when it differs, E11 key 21 key 7.

- Per loaded mod, in preamble key 4's order: source, Workshop ID, `affects_gameplay` (only when false), first 16 bytes
  of SHA-256 of `<path>/<id>.dll` and `<id>.pck`, count of other registered assemblies (key 6).
- Key 8: hashes of every other DLL loaded from inside the mod's folder (`Assembly.Location` under `Mod.path`, plus
  `Mod.assemblies`, plus patch-method assemblies). ARAM: Mayhem's `<id>.dll` is a loader that loads its real code from
  a variant DLL, so key 4 alone misses its build.
- Key 7, patch summary: for each mod, the game methods patched by Harmony patches whose patch method's declaring type
  belongs to that mod (`AssemblyInfo.ModForType`), the count outside UI namespaces (`MegaCrit.Sts2.Core.Nodes.*`,
  audio, animation, VFX, localization), and an 8-byte digest of the sorted `<type>.<method>(<params>)\t<kind>` lines.
- Preamble key 31 / header 131: patches whose assembly belongs to no loaded mod, by Harmony owner ID.
- Hash once per launch, off the game thread, cached. No folder paths on the tape.
- Run-end check: if any mod's patch digest differs from run start, write a Fault record naming those mods.

Done when: a tape from the modded profile carries the inventory, `spgn-dump` shows it, and the tests check that a tape
with and without mods still parses and round-trips.

### Stage 2: cap E10 (§1.6, §5)

E10 copies modifier props into the preamble and header with no limit. Auto-Anthonyology saves its whole generated card
pool on its modifier (`PoolSnapshot`); ARAM: Mayhem saves its frozen configuration there. Measure both on a real run
(install the mod in a test profile, or ask the user for a run file), then apply the same 4 KB per-entry cap as E13:
over the cap, leave the property out and name it in E10's key 6 list.

Done when: the sizes are measured and written into the design, and the cap is in place with a test.

### Stage 3: prototypes (§10, open questions 1–4)

Settle these before building stages 4–5; each can be a small throwaway patch on a branch.

1. **Restore through the resume path:** in Playback, at the replay's first save point, take the run's own save, patch
   in recorded entries at their JSON Pointers, and load it through the game's resume path. Check with ARAM: Mayhem
   that its frozen configuration comes from the save, not from the player's `rune_config.json`. If this fails, the
   fallback is `SavedProperties.Fill` on each model (props only), and ARAM and Auto-Anthonyology would need a manifest
   line.
2. **Every run save write goes through `RunSaveManager.SaveRun`**, so the recorder can read the bytes RitsuLib
   injects (`_ritsulib`). Fallback: watch `current_run.save` / `current_run_mp.save`.
3. **Telling mod-added members from the game's** by the `sts2.dll` types' `[JsonPropertyName]` names, on a save with
   BaseLib `save_dict_*` and RitsuLib data in it.
4. **The game ignores an `spgn` key in a mod manifest.** Add one to a test mod and load the game.

Done when: each has a yes or no, written into the design's §10 with the evidence.

### Stage 4: mod save data and the digest (§3.1, §3.4, §4)

**Recorder side built** (cairn-recorder `ModSaveWalker.cs`, `ModStateCapture.cs`, `SpgnWriter/ModState.cs`; described
in `spec/extensions/cairn.md` E13 part B). Recorded in a running game on 2026-12-03 (ARAM: Mayhem, with a save and quit):
occasions 1 and 2 and the digest all match the save.

**Playback side built** (cairn-playback 0.9.21, `ModStateReplay.cs`, `ModStateCore.cs`, a copy of the recorder's
`ModSaveWalker.cs`). It refuses a tape whose mod state names a missing mod, applies records with `SavedProperties.Fill`
and checks the digest at each room entry. Still open:
- **The full resume-path restore.** It is needed for members other than `props`. Not needed so far: on the Downfall
  run below, BaseLib's `save_dict_*` card data came out as recorded without being put back.
- Nothing else for the "done when" runs: both pass (below).

Ultimate Custom Run run (2026-12-04, env `e13-ucr`, check env `e13-ucr-check`, tape `MD875BBXSQTX` in cairn-recorder
`tapes/e13-ucr/`): Ultimate Custom Run 1.99.0, Ironclad A1, modifiers Handpicked, Rich Loot, Card Swarm, Headstart and
Neow starter choice, a resume included. Both environments ran without BaseLib, so Spire Codex did not load (not
gameplay). Cairn Playback 0.9.24 stopped at step 4 of 42. Confirmed from the tape, the replay log and the mod's source:
- **The tape has ModState, and the "no ModState" expectation was wrong for this mod.** The mod keeps its slider values
  for the game's own modifiers (Rich Loot 3, Card Swarm 2, Headstart 5) in a side table and adds them as a
  `CustomValue` int prop through a postfix on `ModifierModel.ToSerializable`. The game's types declare no such member,
  so E10's `SavedProperties.From(modifier)` sees nothing (run params key 8 absent) and ModState records them, correctly
  under its rules, at occasions 1 and 2.
- **Playback cannot put them back.** `SavedProperties.Fill` sets declared members only, so all three entries diverge
  at step 0 ("did not take the recorded value") and the floor-1 digest differs. The mod reads the values back in a
  postfix on `ModifierModel.FromSerializable`. Possible generic fixes, neither built: the recorder takes E10's key 8
  from `ToSerializable().Props` (what the save writes) instead of `SavedProperties.From`; Playback rebuilds the run's
  modifiers through `ModifierModel.FromSerializable` with the recorded props.
- **Handpicked's screen is not answered.** The choice is recorded (the mod calls `SyncLocalChoice` in single player
  too). The screen is a game `NSimpleCardSelectScreen`, but the mod counts copies from clicks in its own state and
  returns that state, not the screen's result. Completing the screen's task (Playback's `ScreenAnswer`) leaves the
  state empty, and the mod throws "Handpicked received an invalid card selection". The Neow options after it are
  gone, and the replay is stuck at the next choice. Answering it would take clicks on the grid (driving the screen's
  input) or a per-mod adapter.
- Not reached: Headstart's relic screen, Neow starter choice, anything after the first event.

Fixed and passed (2026-12-04): E10 now reads `ModifierModel.ToSerializable().Props`, as this spec always said (Cairn
Recorder 0.4.1; before, `SavedProperties.From`), and the ModState E10 skip covers occasion 2 too. Cairn Playback 0.9.25
builds modifiers through `ModifierModel.FromSerializable` and compares live props in their save form. A second run
without Handpicked (tape `3LSQY8J4D56A`, Defect A1; Headstart 5, Flight, Rich Loot 3, Card Swarm 2, Sealed Deck, Neow
starter choice; a resume included; BaseLib and Spire Codex loaded) has the values in run params key 8 and no ModState
record, and replays clean, 51/51 steps; room-entry digests 3 of 4 compared (the resumed room is not checked), 0 differ.
Handpicked is the user's own change to the mod and is left to the mod: it should return its picks as the screen's
result. Not added to `docs/UNSUPPORTED-MODS.md`.

Done (2026-12-04): the Downfall "done when" run. A Guardian run in a test environment with a save and quit
(tape `ATG47Z09J41Q`, Downfall 0.1.28, BaseLib 3.4.9): occasion 1 (11 cards) and occasion 2 (38 entries, 24 of them
cards in the map point history), all BaseLib `save_dict_*`, no `props`. Cairn Playback 0.9.23 replays it clean, 83/83
steps: checksums 112/112, room-entry digests 8 of 9 compared (the ninth is the resumed room, not checked), 0 differ.
That needed Playback to answer Downfall's gem screen, which the mod shows itself and records through
`PlayerChoiceSynchronizer`. ARAM: Mayhem cannot replay: its single-player rune picks are never recorded (Cairn
Playback `docs/UNSUPPORTED-MODS.md`).

- Kind 14 ModState, occasion 1 at the first save of a run, occasion 2 after each resume; key 3 save-entries from the
  save as written.
- Mod-owned = props of mod-added models; props names a mod added to game models; JSON members the game's type does not
  declare. Modifiers included; skip a run-start modifier entry that equals E10's.
- Boundary key 30 on room entries: CRC-32C of the sorted lines.
- Change records (occasion 3) only with `mod_state_changes: true`, default off.
- Privacy rules (§6): deny-list by name, drop strings containing the user's folders, record locations of what was
  dropped in key 6. `mod_state` and `mod_state_exclude` in the recorder config.
- Playback: compare the digest at each room entry and report divergence; apply occasion 1 and 2 records as the
  prototype found; refuse a replay only when the tape uses a missing mod's content (§7.1).

Done when: tested on a run with a BaseLib or RitsuLib content mod (Downfall or the Watcher), a resume included, and on
an Ultimate Custom Run run (which must produce no ModState: E10 has it all). Both done (2026-12-04); the first Ultimate
Custom Run run showed E10 missing values a mod adds in a `ToSerializable` postfix, fixed in Cairn Recorder 0.4.1.

### Stage 5: declared config and the code contract (§3.2, §3.3)

Only Downfall needs it among the top 25 (`"spgn": {"config": ["PrismaticOption"]}`), so this comes last.
- Read `spgn.config` from the mod's manifest; BaseLib properties through `ModConfigRegistry`; `mod:`/`user:` file
  pointers.
- `SpgnModState.Capture()`/`Restore()` found by name in the mod's assemblies.
- Playback applies config in memory only and puts the player's values back before the game quits (BaseLib saves its
  config on quit).

### Optional

- Run params key 9: act model IDs at run start (§13). About 60 bytes; lets Playback refuse a tape whose acts it cannot
  build. Decide when building stage 1 or 4.
- `record_patch_map` (full method → owners map, off by default) for debugging divergence.

## Open co-op limits (not for this work)

Teammates' settings that mods send in their own network messages are not on a tape (Downfall's `PrismaticOption`,
Auto-Anthonyology). E1 records only messages through the game's `RunLocationTargetedMessageBuffer`. Mods that put the
host's or each player's settings in the save (ARAM: Mayhem, Auto-Anthonyology) are fine.

## Related sessions

Decision timing (E12) is designed in the session `decision-timing`; console commands in `console-cmds`. Spire Codex
records Harmony owners and lost hooks (`spire-codex-mod`, `ReplayRecorder.HarmonyOwners`, `HookPatcher.Restore`); E13
§14 is the comparison.
