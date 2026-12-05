# Handoff: building E15 (choices on a mod's own screens)

This is for the session that builds E15 in Cairn Recorder and Cairn Playback. Read this first, then the design,
[`mod-screen-choices.md`](mod-screen-choices.md), which is cited as §n below. E15 is a proposal: no tape carries it
yet, and its numbers are not yet in [`../spec/extensions/cairn.md`](../spec/extensions/cairn.md).

> **Update 2026-12-05.** Built: Cairn Recorder 0.4.7 and Cairn Playback 0.9.42 (`cairn.md` E13 part E has the evidence).
> A faithful replay of an ARAM: Mayhem run with rerolls, recorded with 0.4.7, is still to be seen.
>
> **Update 2026-12-04.** Kind 16 is now specified as E13 part E in `cairn.md`, with trimmed keys, and that spec text
> takes precedence over the record tables below. Kind 14 key 33 is dropped: occasion 3 (changes only, on by default) covers mid-room state
> instead. See [`mod-representation-review.md`](mod-representation-review.md), "Decisions".

## The problem in one paragraph

Cairn Recorder records inputs where the game passes them through its synchronizers. In single player, some mods open a
screen of their own and apply the result directly, so nothing reaches the tape and Playback has nothing to answer the
screen with. Two cases are confirmed: ARAM: Mayhem's rune picks and Auto-Anthonyology's Card Tinkering. Both are in
`cairn-playback/docs/UNSUPPORTED-MODS.md`. E15 records those choices without an adapter for each mod.

## Where things are

| What | Where |
|---|---|
| Design | [`mod-screen-choices.md`](mod-screen-choices.md), on `spgn-spec` `main` (commit `e054bbc`) |
| Prototype source | [`prototypes/mod-screen-probe/`](prototypes/mod-screen-probe/): `Probe.cs` (about 150 lines), `.csproj`, manifest, README |
| Prototype logs | `sts2-envs\envs\e13-aram\results\probe-logonly.log` and `probe-answer.log`; check results in `results\game\check-20261204-020134.txt` (log only) and `check-20261204-020227.txt` (answering) |
| Recorder | `C:\Users\jacob\Development\cairn-recorder`. Choices are recorded through the `PlayerChoiceReceived` event in `src/CairnRecorder/RecordingSession.cs` (around lines 191 and 586) and written with `TapeRecords.Choice` in `src/SpgnWriter/TapeRecords.cs` (around line 210). The record kinds are in `src/Spgn/Records.cs`. |
| Playback | `C:\Users\jacob\Development\cairn-playback`, `src/CairnPlayback/ScreenAnswer.cs` (0.9.23 and later). `CompleteAsync<TResult>` completes a screen's task. `FindWaiting()` keeps a replay from moving past a screen that is waiting. It already names E15 as its second answer source. Choice handling is in `ReplayController.ChoiceAsync`; mod state is in `ModStateReplay.cs`. |
| Game code | `sts2.dll` v0.114.0; decompile it as in [`HANDOFF-e13.md`](HANDOFF-e13.md). The APIs used: `NOverlayStack.Push`/`Remove`/`Peek` (`MegaCrit.Sts2.Core.Nodes.Screens.Overlays`), `Rng` with `SerializableRng` and `LoadFromSerializable` (`MegaCrit.Sts2.Core.Random`), and `PlayerChoiceSynchronizer` |
| Mod sources read | ARAM: Mayhem `s1f102500012/HextechRunes` `dd79723`; Auto-Anthonyology `mewcodex/AutoAnthony` `6518a31`; Downfall `lamali292/Downfall` `062b370`; The Watcher `lamali292/WatcherMod` `33814b7`. Shallow clones are in a scratchpad, which is temporary: clone them again if needed. |

## Rules that carry over

- Use `sts2-envs` environments only. Never install into the real mods folder, and never stop or close the user's game.
- Run headless only, unless the user asks for a played run.
- Never print Steam IDs. Copy tapes before reading them. Never commit tapes.
- Run `dotnet test tests/CairnRecorder.Tests -c Release` after changes to the writer or records. Every tape must parse
  with `SpgnTape.Parse` and have a valid CRC. Keep `src/Spgn` in sync between the recorder and Playback.
- The user wants finished work merged into `main` and pushed without asking. Never publish to the Workshop without an
  explicit request.

## What the prototype proved (§7)

The probe is a test-only mod with Harmony postfixes on `NOverlayStack.Push` and `Remove`, and it knows no mod by name.
It was run on the ARAM: Mayhem tape `BC4CTTQ7JP0D…` in `e13-aram` with `sts2env.ps1 check e13-aram -NoSim`.

**Confirmed [prototype]:**

1. **Discovery is generic.** On every push of `HextechRunes.HextechRuneSelectionScreen`, a reflection scan for
   `TaskCompletionSource<>` fields found exactly one, `_completionSource : TaskCompletionSource<IEnumerable<RelicModel>>`.
2. **The recorder half works.** A continuation on that task read the pick as model IDs, for example
   `[RELIC.TRANSMUTE_GOLD_RUNE]`.
3. **The Playback half works.** Calling `TrySetResult` from outside, one frame after the push, made ARAM: Mayhem apply
   the pick and remove its own screen. The headless replay got through **18 of 22 steps, against 2 of 22 without the
   probe**. The picks were arbitrary (the first relic in the screen's `_relics`), so the state still diverged at the
   first checksum. Each mode was run once.
4. **Moving on cancels the screen.** Without the probe, both screens were cancelled (`TaskStatus.Canceled`), after
   0.16 s and after 20.7 s. ARAM: Mayhem's `AfterOverlayClosed` cancels a task that is still pending when the overlay
   is closed **[source]**, and the overlay is closed when Playback moves on to the next recorded input. Playback's
   `ScreenAnswer.FindWaiting()` (0.9.23) now guards against this.

**Not proven:**

- A faithful replay. No tape holds the real picks yet.
- Restoring RNG counters (§4.2).
- Downfall's gem screen through E15.
- Auto-Anthonyology's screens.
- Why the first rune screen of each run is cancelled within 0.2 s, in both modes, even when the probe answers. It may be
  ARAM: Mayhem replacing an intro screen, or Playback clearing the stack **[inferred]**. Find out before building
  Playback's wait (stage 3).

## Proposed extensions

### E15 part A: the ModChoice record, kind 16 (§5)

Kind 16 is the next free record kind: E13 has kind 14 and E14 has kind 15. A new kind is preferred to an Aux type,
because the result is typed and is an input to Playback, not information. Readers skip unknown kinds (core 9.1).

| Key | Name | Content |
|---|---|---|
| 1 | anchor | as on every record |
| 2 | owner | the local player's net ID |
| 3 | mod | manifest ID of the mod whose code opened the screen (the E13 part A map from assembly to manifest ID) |
| 4 | call site | `Namespace.Type.Method` of the first stack frame at `Push` that is not the game's, Harmony's or a Cairn mod's |
| 5 | screen | full type name of the screen |
| 6 | field | name of the `TaskCompletionSource` field |
| 7 | ordinal | how many times this call site has opened a screen in the run, from 0 |
| 8 | result | typed map (below); missing unless key 10 is 0 |
| 9 | rng after | stream name → counter, only for the streams that moved while the screen was open |
| 10 | outcome | 0 completed, 1 cancelled, 2 faulted, 3 no task found |
| 22–28 | E12 timing | as on every record |

**Result (key 8):** key 1 is the value type, key 2 the value.

| Value type | Value (key 2) |
|---|---|
| 0 | none, or an empty list |
| 1 | model IDs (relics, potions, powers, canonical cards) |
| 2 | indexes into the owner's deck, before the choice |
| 3 | combat cards, as `[pile type, index]` pairs |
| 4 | int |
| 5 | bool |
| 6 | text |
| 7 | list of int |
| 99 | unsupported: key 2 holds the type name of `T`, key 3 its `ToString()`; for diagnosis only |

A `CardModel` is resolved in this order: deck, then combat piles, then canonical (type 1).

### E15 part B: mid-room ModState, key 33 on kind 14 (§4.3)

This is for mods that edit state in their own UI and never complete a task. The case seen is Auto-Anthonyology's
Training Room and deck editor: a `GlobalUi` child, not on the overlay stack, ending in a bare `SaveManager.SaveRun`.

- **Recording.** Hook `SaveManager.SaveRun`. When it runs outside a room boundary and the mod-owned digest (as for
  boundary key 30) has changed, write a ModState record (kind 14) with key **33** set to true.
- **Replay.** Playback applies the record at that point on the tape, with `SavedProperties.Fill`, as for E13 part B.
- **Limit.** It restores saved properties only. Cards added to or removed from the deck are not covered; the room-entry
  digest still reports them.

Before using key 33, check that it is free on kind 14 in `cairn.md`. Keys are per kind, so E14's preamble and session
key 32 does not clash.

### What E15 changes for readers

Nothing changes for a reader that does not know E15: it skips kind 16 and ignores key 33, and replays as it does today,
stopping at the mod's screen. Add an E15 row to the table in `cairn.md` (kind 16; kind 14 key 33) once the recorder
writes them, with "What / Why / Without it" taken from §5 and §6.

## Stages

### Stage 1: Recorder, the ModChoice writer

1. Add a postfix on `NOverlayStack.Push(IOverlayScreen)`.
   - Skip screens of the game's own types, unless a mod frame opened them.
   - Skip a push made from inside `CardSelectCmd` or `PlayerChoiceSynchronizer`; kind 2 already covers those
     **[inferred]**.
2. Find the call site by walking the stack, and map its assembly to a manifest ID with the E13 part A inventory.
3. Find the `TaskCompletionSource<>` fields, as in `Probe.TcsFields`, and attach a continuation to each one. Write
   kind 16 on completion. Marshal the write back to the recorder's thread, the same way the recorder handles
   `PlayerChoiceReceived`.
4. Take an RNG snapshot at the push and again at completion. Read every run and player stream through its
   `SerializableRng`, and write key 9 only if a counter moved.
5. Add tests: tapes with kind 16 parse, and a round trip of every value type.
6. **Done when:** an ARAM: Mayhem run recorded in a new environment has one kind 16 record per rune pick, and its
   model IDs match the picks in the mod's own log.

### Stage 2: Recorder, mid-room ModState

1. Hook `SaveManager.SaveRun`. Outside a room boundary, write kind 14 with key 33 when the mod-owned digest changed.
2. **Done when:** a run that uses Auto-Anthonyology's deck-view editor has the mid-room record, and a run without
   mods produces the same tape as before.

### Stage 3: Playback

1. Read kind 16 in `src/Spgn` and keep the two copies in sync.
2. On a kind 16 record, wait for a push of the recorded screen type from the recorded call site, with the same
   10-second timeout as `ChoiceAsync`. Resolve the result against live objects, restore the RNG counters in key 9 with
   `Rng.LoadFromSerializable`, then call `ScreenAnswer.CompleteAsync`.
3. If the screen is still on the stack one frame after it was answered, remove it.
4. When the mod also calls `SyncLocalChoice` (Downfall's pattern), treat the kind 2 record that follows as satisfied by
   the live `PlayerChoiceReceived` event, and compare the two payloads.
5. Check that the recorded result is among the screen's options. If it is not, report a divergence and apply it anyway.
6. Apply a kind 14 record with key 33 at its place on the tape.
7. **Done when:** the stage 1 ARAM: Mayhem tape replays with no divergence. Check that rerolls were used in that run, so
   the RNG restore is exercised.

### Stage 4: spec and docs

- Move §5 and §6 into `spec/extensions/cairn.md` as E15, with evidence labels, and add the kind to the CDDL in
  `schema/spgn.cddl`.
- Update `UNSUPPORTED-MODS.md`: ARAM: Mayhem becomes supported once stage 3 passes. Auto-Anthonyology becomes partly
  supported (saved properties only).

## Open questions and known limits

- **Handpicked** (Ultimate Custom Run, the user's own change to that mod; see [`HANDOFF-e13.md`](HANDOFF-e13.md)). It
  counts its picks in its own state from clicks on the game's `NSimpleCardSelectScreen`, and returns that state, not the
  screen's result. Completing the task leaves its state empty, and the mod throws. E15 records the task's result, so it
  does not fix this; the fix belongs in the mod. A mod built like this is the main limit of the "complete the task"
  approach.
- **Unseeded randomness inside a screen,** such as Auto-Anthonyology's identity reroll with `Random.Shared`, cannot be
  replayed. Only its effect on saved state can be restored, through part B.
- **Private field names change between mod builds.** The record keeps the field name, and E13 keeps the build hash, so
  Playback can report "field not found in build X" instead of guessing.
- **Screens with no `TaskCompletionSource`,** for example ones that report through a signal or event. These are
  recorded with outcome 3 and no result. The replay still stops at them, but it names the mod and the screen.
- **Co-op.** ARAM: Mayhem already syncs its picks in co-op (kind 2, with an `HXTR`-magic payload). Recording kind 16 for
  the local seat as well is harmless **[inferred]**. Decide which of the two records Playback prefers.

## Test environments

| Environment | State |
|---|---|
| `e13-aram` | ARAM: Mayhem 0.10.3 and Cairn Playback 0.9.21 (as installed at the prototype; check before reuse). The probe has been removed, and `tapes\` holds only `29DK4U7SKR7L…` again. Create a new environment for stage 1's recorded run rather than reusing this one. |

To run the probe again, build it as its README says. Copy the DLL and its manifest into an environment's
`game\mods\ModScreenProbe\`, and add `answer.txt` to switch on answering. Then run `sts2env.ps1 check NAME -NoSim`
and read `probe.log` beside the DLL.
