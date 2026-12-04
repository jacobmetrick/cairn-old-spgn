# Design: choices made on a mod's own screens (proposed E15)

Status: **design, with a prototype.** Nothing here is built into Cairn Recorder or Cairn Playback. A test-only probe mod
([`prototypes/mod-screen-probe/`](prototypes/mod-screen-probe/)) checked the main mechanism headless on ARAM: Mayhem
(section 7). The kind and key numbers in section 5 are proposals. They become fixed only when the recorder writes them.

Sources read on 2026-12-04, all as source code (nothing from them was run except ARAM: Mayhem inside the test
environment):

- ARAM: Mayhem (`s1f102500012/HextechRunes`, `dd79723`);
- Auto-Anthonyology (`mewcodex/AutoAnthony`, `6518a31`);
- Downfall for STS2 (`lamali292/Downfall`, `062b370`);
- The Watcher (`lamali292/WatcherMod`, `33814b7`);
- the game, v0.114.0 `sts2.dll`, decompiled as in [`HANDOFF-e13.md`](HANDOFF-e13.md).

Labels as in [`../spec/core.md`](../spec/core.md): **[decompile]**, **[source]**, **[inferred]**. **[prototype]** means
seen in the headless test of section 7.

## Summary

**The problem.** Cairn Recorder records inputs that pass through the game's synchronizers. In single player, a mod that
opens its own screen and applies the result directly leaves nothing on the tape, so Playback cannot answer the screen.
[`cairn-playback/docs/UNSUPPORTED-MODS.md`](../../cairn-playback/docs/UNSUPPORTED-MODS.md) lists the two confirmed
cases: ARAM: Mayhem's rune picks and Auto-Anthonyology's Card Tinkering.

**The recommendation is a single generic hook on the game's overlay stack.**

- **Record.** When a screen that a mod opened is pushed onto `NOverlayStack`, find the `TaskCompletionSource<T>` fields
  on the screen object. When one of them completes, write a new **ModChoice** record (kind 16) holding:
  - the mod, the call site and the screen type;
  - the result, serialized by model ID or deck index;
  - the game's RNG counters, if they moved while the screen was open.
- **Replay.** Playback waits for the same screen to be pushed, then completes the same field with the recorded result,
  and puts back any RNG counters that moved. The mod applies the result itself, by the same code path as a live pick.

This needs no adapter per mod and no change to any mod. It covers every pattern seen except one. It does not cover a
mod that edits state in its own UI without using the overlay stack and without awaiting a result (Auto-Anthonyology's
Card Tinkering). For that case the recommendation is a fallback that records state, not choices: a mid-room ModState
(the E13 part B record) taken when such a mod saves the run (section 4.3).

**Prototype result [prototype].** The probe knows no mod by name. On ARAM: Mayhem's tape it did three things:

- found `HextechRuneSelectionScreen._completionSource` (`TaskCompletionSource<IEnumerable<RelicModel>>`) on every rune
  screen;
- logged each result as model IDs;
- completed the screens by itself.

Answering with arbitrary picks, the headless replay got through 18 of 22 steps; without the probe it got through 2.

## 1. How mods wait for a choice

| Mod | Where it waits | How the screen opens | How it completes | Result type | Single-player sync |
|---|---|---|---|---|---|
| ARAM: Mayhem: runes, forges | `HextechRuneSelectionScreen` (`IOverlayScreen`) | `NOverlayStack.Push` | `_completionSource.TrySetResult([relic])`; `RelicsSelected` awaits it, then `NOverlayStack.Remove` | `IEnumerable<RelicModel>` (one relic, or none) | **none**: `SyncLocalChoice` only in co-op |
| ARAM: Mayhem: relic options | the game's `NChooseARelicSelection` | `ShowScreen` (game) | game screen | relic | **none** in single player **[source]** |
| ARAM: Mayhem: cards inside runes | `CardSelectCmd.*` | game | game | cards | already recorded |
| Auto-Anthonyology: Training Room, deck editing | `TrainingRoomOverlay` (`ColorRect`) | `NRun.Instance.GlobalUi.AddChild`, **not** the overlay stack | `TrainingSession.Commit()` changes the deck in place; then a `TaskCompletionSource<string?>` around `EventSynchronizer.ChooseLocalOption(1)` | a deck edit, not a choice | event option recorded; the edits are not |
| Auto-Anthonyology: balance confirmation | `BalanceAdjustmentOverlay` | `NOverlayStack.Push` | `TrySetResult(true)` | `bool` (confirm only) | nothing to sync |
| Downfall: Guardian's gem option | `NGemUpgradeSelectScreen` (`IOverlayScreen`) | `NOverlayStack.Push` | `SetResult([gem, holder])`, then `Remove` | `IEnumerable<CardModel>` | **yes**: vanilla `ReserveChoiceId` and `SyncLocalChoice` |
| Downfall: gem finder, Snecko pool | the game's `NSimpleCardSelectScreen` / `NChooseACardSelectionScreen` | `NOverlayStack.Push` / `ShowScreen` | game screen | cards / index | **yes** |
| The Watcher | `CardSelectCmd.*` only | game | game | cards | already recorded |

All facts in the table are **[source]**. The file and line references are in the probe's research notes.

**What the mods have in common.**

1. **The overlay stack.** Every mod screen seen except one is an `IOverlayScreen` pushed with `NOverlayStack.Push`.
   The exception is Auto-Anthonyology's Training Room.
2. **A field on the screen.** The result is produced by completing a `TaskCompletionSource<T>` held in a field of the
   screen object. The caller awaits its `Task`.
3. **Rerolls stay inside.** Rerolls and other secondary buttons never complete the task; only the final pick does.
   ARAM: Mayhem's single-player reroll draws from the seeded `Rng.Niche` while the screen is open **[source]**.
   Auto-Anthonyology's identity reroll uses `Random.Shared`, which is not seeded **[source]**.
4. **Options are rolled before the screen opens,** with the game's seeded RNG: ARAM: Mayhem's `Rng.Niche`, Downfall's
   `PlayerRng.Rewards` and `Rng.UpFront` **[source]**. A replay that reaches the screen in the same state therefore
   offers the same options.

## 2. Options for capturing the choice

### A. Patch `TaskCompletionSource<T>.SetResult` (rejected)

- It is in CoreLib and precompiled (ReadyToRun), and runs for every async operation in the game.
- For reference-type `T`, one shared body serves every instantiation, so the patch would fire for every task in the
  process. Value-type `T` needs one patch per type.
- Nothing at that call says which screen or mod completed it.

It is expensive and blind; the screen hook (C) reaches the same tasks without these costs.

### B. Force the mod's co-op path in single player (rejected)

The idea: make `IsMultiplayer()` return true at the mod's call site, so its `SyncLocalChoice` runs and the existing
Choice record (kind 2) captures the pick.

- **ARAM: Mayhem breaks.**
  - `ObtainResolvedRuneSelectionsAsync` and `SelectLocalAndSyncAsync` throw when no network session is connected.
  - The co-op reroll uses a stable hash instead of `Rng.Niche`, so forcing co-op changes the options offered.
  - **[source]**
- **Auto-Anthonyology** would run, but it only rebroadcasts an edit that is already applied, and it moves the saved
  choice-ID counters.
- Every mod needs its own call site, so this is an adapter per mod in disguise. It also changes the game the player
  plays, which a recorder must not do.

### C. Hook the overlay stack and watch the screen's task (recommended)

Postfix `NOverlayStack.Push(IOverlayScreen)`. Skip screens whose type is in `sts2.dll`, unless a mod opened them
(next paragraph). Then:

1. **Find the task.** Look for instance fields of type `TaskCompletionSource<>` on the screen's type and its base types.
2. **Attach a continuation** to each field's `Task`. When it completes with a result, write the ModChoice record. When it
   is cancelled, write the record with outcome "cancelled" (section 5).
3. **Find who opened it.** Walk the stack at `Push`; the first frame in an assembly that is neither the game, Harmony nor
   a Cairn mod is the **call site**. Its assembly names the mod, through E13's map from assembly to manifest ID.

**Game screens opened by a mod.** Examples are ARAM: Mayhem's `NChooseARelicSelection` and Downfall's
`NSimpleCardSelectScreen`.

- The call site tells the hook which mod opened the screen, so it can record these too.
- A screen opened inside `CardSelectCmd` with Playback's selector in place is already covered by kind 2. The hook skips a
  push whose stack holds `CardSelectCmd` or a `PlayerChoiceSynchronizer` frame **[inferred]**.

**Screens that use no `TaskCompletionSource`.** Some screens signal a result in another way, such as a Godot signal or
an event. The hook records the push, the call site and the remove, but no result. A replay that then stops shows which
mod and screen are involved, which is better than today's silent gap.

**Cost.** One stack walk and one reflection scan per mod screen opened, which happens a few times per run.

### D. Hook each mod's own methods (fallback only)

Examples are `HextechRuneSelectionScreen.RelicsSelected` and `NGemUpgradeSelectScreen.CardsSelected`. This gives exact
types and meaning, at the price of code per mod that breaks when the mod changes. Keep it for a popular mod that C cannot
cover. Today there is none.

### E. Ask mod authors to sync in single player as well

This remains the advice in [`mod-declared-data.md`](mod-declared-data.md) section 12: send the choice through
`PlayerChoiceSynchronizer` in single player too, as Downfall does. It makes the choice appear as a kind 2 record with no
Cairn code. It does not, by itself, let Playback answer the mod's screen, because Playback's `ReplaySelector` only serves
`CardSelectCmd`. Option C's replay half is needed for that as well (section 3).

## 3. Replay: answering the screen

Two ways were considered.

**Complete the same task (recommended).** Playback installs the same `Push` postfix.

1. When the next unread record is a ModChoice, Playback waits for a push of the recorded screen type from the recorded
   call site. This works like `ChoiceAsync` waiting for a `ChoiceRequest`, with the same 10 s timeout and the same
   divergence report.
2. On the next frame it deserializes the result against live objects (section 5) and calls `TrySetResult` on the
   recorded field.
3. The mod's own code applies the pick and removes the screen. For example, ARAM: Mayhem's `SelectSinglePlayerRuneAsync`
   calls `RelicCmd.Obtain`. The pick is therefore applied exactly as a live pick, including the mod's own bookkeeping.
4. Some screens remove themselves before setting their result, and do not remove themselves when completed from outside.
   Downfall's gem screen is one. If the screen is still on the stack one frame after completion, Playback calls
   `NOverlayStack.Remove` on it.

**Drive the UI (rejected as the main path).**

- It needs a driver for each screen layout: buttons, card holders, the reroll flow.
- It does not work for free-form editors.
- It is the path `UiDriver` uses for the game's own reward screens, and the reason that code is long.

Use it only for confirm-only overlays that have no task. Auto-Anthonyology's balance confirmation has a task, `bool`, so
it does not need this.

**Order of records.** If the mod also calls `SyncLocalChoice` (Downfall), a kind 2 Choice record follows the ModChoice.

- While answering the screen, the mod's own `SyncLocalChoice` raises `PlayerChoiceReceived` again.
- Playback therefore marks the kind 2 record as satisfied when it sees that live event, instead of trying to fulfil it.
  It compares the two payloads and reports a divergence if they differ.

**Why the prototype's screens were cancelled.** Without the probe, both screens were cancelled within 0.2 s and 20 s of
opening **[prototype]**.

- The cause is the screen's `AfterOverlayClosed`, which cancels a task that is not yet resolved **[source]**.
- That runs when the overlay stack is cleared, which happens when Playback moves on to the next recorded input (the map
  move).
- So Playback must not advance past a pending ModChoice. Today it has no record to wait on, so it moves on.

## 4. Risks

### 4.1 Determinism

The recorded result is a model ID, such as `RELIC.HEAVY_HITTER_RUNE`. It is not an index into the options shown.
Applying it is correct even if the options on the screen differ.

When the replay's state is already off, the options may differ. Playback then reports a divergence and still applies the
recorded result, as it does for card rewards today. To check this, it looks for the result among the screen's list
members, the same search the probe's `Candidate` does.

### 4.2 Randomness rolled while the screen is open

ARAM: Mayhem's single-player reroll draws from `Rng.Niche` while the screen is open **[source]**. The picked relic is
still right, but the stream is in the wrong place for everything after it.

- **What to record.** At `Push` and again at completion, read the counter of every run-level and player-level RNG stream.
  The game's `Rng` serializes to `SerializableRng`, which holds the seed and counter **[decompile]**. If any counter
  changed, store the after values in the record (key 9).
- **What Playback does.** It sets those counters with `Rng.LoadFromSerializable` just before completing the task. That
  covers any number of rerolls on any seeded stream, with no knowledge of the mod.
- **Unseeded RNG.** Randomness from `Random.Shared` or `System.Random` can never be reproduced. Its effect has to come
  from the state, as in 4.3. Auto-Anthonyology's identity reroll is such a case.

### 4.3 Mods with no recognisable pattern

Auto-Anthonyology's Training Room is the case seen.

- It changes the deck in place from a `GlobalUi` child.
- Its deck-view editor ends in a bare `SaveManager.SaveRun`, with no event, action or task **[source]**.
- The edited cards are saved properties (`UNSUPPORTED-MODS.md`).

No choice hook can see this, but the state can be recorded. Hook `SaveManager.SaveRun`.

- **When the run is saved outside a room boundary,** compute E13's room-entry digest (boundary key 30) over the
  mod-owned save-entries. If it changed since the last record, write a ModState record (kind 14) with a new key marking
  it as mid-room (section 5).
- **On replay,** Playback applies it at that point on the tape with `SavedProperties.Fill`, as it does for part B today.

**Limits** **[inferred]**:

- It restores saved properties only. Cards added or removed through such a UI would need the deck itself in the record.
  The room-entry digest at the next room still reports that case.
- A mod that never saves mid-room is still caught only by the digest at the next room.

### 4.4 Other risks

- **Reflection on private fields.** A mod can rename `_completionSource` in any update. The record names the field, so
  Playback reports "field not found" instead of guessing. E13 already records each mod's build hash, so the report can
  say the build changed.
- **More than one task field per screen.** Each field is recorded on its own. Playback completes the one recorded.
- **Generic result types not listed in section 5.** These are recorded with their type name and `ToString()` for
  diagnosis only. Playback reports them as unsupported.
- **Co-op.** In co-op, ARAM: Mayhem syncs its choices with the payload already on the tape (kind 2, magic `HXTR`). The
  hook would record a ModChoice for the local seat as well. On replay, Playback uses whichever record it can answer.
  Teammates' picks keep arriving as kind 2 through `PlayerChoiceMessage`, as now **[inferred]**.
- **Privacy.** The records hold model IDs and indexes only, the same kind of data as a Choice record.

## 5. On the tape: ModChoice, kind 16 (proposed E15)

> **Superseded 2026-12-04.** Kind 16 is now specified as E13 part E in
> [`spec/extensions/cairn.md`](../spec/extensions/cairn.md), with fewer keys than below. Keys 3 (mod) and 7 (ordinal)
> are dropped. Key 4 (call site) is a debug option only. Key 6 is written only when the screen has more than one task.
> Key 10 is omitted when the screen completed. RNG uses core's shape: run streams in key 9, player streams in key 11.
> No kind 16 is written when a Choice record covers the screen. See
> [`mod-representation-review.md`](mod-representation-review.md).

There are two ways to store it.

- **An Aux record** (`type: "mod_choice"`). Aux types are free strings, and its keys are slots of fixed meaning (data,
  index, data2). The result here is structured and typed, and Playback must treat it as an input, not as information.
  It fits badly.
- **A new kind (recommended).** It follows the rule "add, never repurpose" ([`cairn.md`](../spec/extensions/cairn.md)).
  Kind 16 is the next free kind. Readers that do not know it skip it, as core 9.1 requires.

| Key | Name | Type | Notes |
|---|---|---|---|
| 1 | anchor | as every record | |
| 2 | owner | net ID | the local player |
| 3 | mod | text | manifest ID of the mod at the call site (E13 part A map) |
| 4 | call site | text | `Namespace.Type.Method` of the first mod frame at `Push` |
| 5 | screen | text | full type name of the screen |
| 6 | field | text | name of the `TaskCompletionSource` field |
| 7 | ordinal | uint | how many times this call site has opened a screen in this run (from 0) |
| 8 | result | map, below | missing if key 10 is not 0 |
| 9 | rng after | map: stream name → counter | only the streams that moved while the screen was open |
| 10 | outcome | uint | 0 completed, 1 cancelled, 2 faulted, 3 no task found |
| 22–28 | E12 timing | | as on every record |

**Result (key 8)**, as a CBOR map. Key 1 holds the value type:

| Value type | Meaning | Other keys |
|---|---|---|
| 0 | none or empty list | |
| 1 | models by ID: relics, potions, powers, canonical cards | key 2: list of ModelId strings |
| 2 | deck cards | key 2: list of indexes into the owner's deck, in the order before the choice |
| 3 | combat cards | key 2: list of [pile type, index] |
| 4 | int | key 2 |
| 5 | bool | key 2 |
| 6 | text | key 2 |
| 7 | list of int | key 2 |
| 99 | unsupported | key 2: `T`'s full name; key 3: `ToString()` |

For deck and combat cards, Playback finds the same `CardModel` instance by position, as `NetPlayerChoiceResult` already
does for deck cards **[decompile]**. A `CardModel` held in a task's result is resolved in a fixed order:

1. the owner's deck;
2. the combat piles;
3. if neither holds it, it is a canonical card (value type 1).

**Mid-room ModState (section 4.3).** Proposed boundary-independent key **33** on kind 14: true when the record was
taken at a mid-room save, not at a room entry.

**Preamble.** Nothing new. The mods are already listed in preamble key 4 and their builds in key 30 (E13).

## 6. Without it

Runs played with ARAM: Mayhem cannot be replayed past the first rune screen; the same probably holds for its Extra
Expansion Pack. Auto-Anthonyology's edits show up only as a mod-state divergence at the next room. A mod screen that
Playback does not know about stops a replay with no explanation.

## 7. Prototype results (2026-12-04, v0.114.0)

**Setup.**

- Environment: `sts2-envs` `e13-aram`, with ARAM: Mayhem as installed there and Cairn Playback 0.9.21.
- The probe is in [`prototypes/mod-screen-probe/`](prototypes/mod-screen-probe/). It is about 150 lines, with Harmony
  postfixes on `NOverlayStack.Push` and `Remove`.
- Tape: the abandoned ARAM: Mayhem run of 2026-12-04 (`BC4CTTQ7JP0D…`), copied into the environment.
- `sts2env.ps1 check e13-aram -NoSim`, headless. Each run ran once.

| Run | Probe mode | Probe log | Check result |
|---|---|---|---|
| 1 | log only | 2 pushes of `HextechRunes.HextechRuneSelectionScreen`, field `_completionSource: TaskCompletionSource<IEnumerable<RelicModel>>`; both cancelled (0.16 s and 20.7 s after the push), then removed | stuck at 2/22 steps |
| 2 | answer with the first relic in a list member of the screen (`_relics`) after 20 ms | 3 pushes. The first was cancelled before the answer (`TrySetResult` returned false). The next two were completed with `RELIC.TRANSMUTE_GOLD_RUNE` and `RELIC.BROKEN_GOLDEN_CROWN_RUNE`, each logged as the result and followed by the screen's own `Remove` | stuck at 18/22 steps |

**What this shows.**

- A mod screen and its awaited task can be found with no knowledge of the mod, in the headless game.
- The completed value can be read as model IDs, which is the recorder half.
- Completing the task from outside makes the mod apply the pick and close its own screen, which is the Playback half.

**What it does not show.**

- Faithful replay. No tape has the real picks, because the recorder does not write them yet, so the first divergence (the
  state checksum after the Neow event) is unchanged.
- That RNG counters can be restored (4.2).
- Downfall's or Auto-Anthonyology's screens.
- Why the first screen of each run is cancelled within 0.2 s. It may be ARAM: Mayhem replacing an intro screen, or
  Playback clearing the stack **[inferred]**. Playback's wait (section 3) has to tell these apart, for example by waiting
  for the push whose task is still pending one frame later.

## 8. Next steps (not planned)

1. **Recorder.** Add the hook from option C, the ModChoice writer, the RNG-counter diff and the mid-room ModState. Add
   tests that tapes containing kind 16 parse with `SpgnTape.Parse`.
2. **Record a real ARAM: Mayhem run** in a test environment with that build. Check that the result keys match the picks
   shown in the mod's log.
3. **Playback.** Add the wait-and-complete step (section 3), RNG restore and the follow-up kind 2 matching. Re-run
   step 2's tape until it replays with no divergence.
4. **Downfall.** Check the gem screen: its result comes in as kind 2, and its screen is answered by kind 16.
5. **Spec.** Move sections 5 and 6 into `spec/extensions/cairn.md` as E15, and update `UNSUPPORTED-MODS.md`.
