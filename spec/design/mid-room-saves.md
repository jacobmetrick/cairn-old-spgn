# Mid-room saves and the size of mod-state changes

Status: findings, 2026-12-04. Nothing in the spec or code has changed. This note answers the open question at the end of
`design/mod-representation-review.md`: how often the game saves the run in the middle of a room, and how big the change
in mod-owned state is at each save, on ARAM: Mayhem and Auto-Anthonyology. That decides whether ModState occasion 3
("changed") can be written by default at mid-room saves (review F1, F2; `design/mod-screen-choices.md` §4.3).

Sources:

- Game: v0.114.0 decompile, every caller of `SaveManager.SaveRun`. **[decompile]**
- Mods: ARAM: Mayhem `s1f102500012/HextechRunes` `dd79723`, Auto-Anthonyology `mewcodex/AutoAnthony` `6518a31`. **[source]**
- Tapes, decoded with `tools/spgn-dump`:
  - `BC4CTTQ7JP0D` (ARAM 0.10.3, 4 rooms, one save and quit);
  - `VNGF00HFLNW3` (ARAM 0.10.3, 5 rooms);
  - `29DK4U7SKR7L` (a full winning run without mods, 51 rooms), for room counts.
  - Byte counts are CBOR sizes computed from the decoded records. The estimator gives 2,857 bytes for ARAM's entry,
    which matches the spec's 2,852-byte record. **[tape]**
- **There is no Auto-Anthonyology tape.** Its numbers are counted from source, not measured.

## The short answer

- **Mid-room saves are common, but changes in mod state at them are rare.**
  - The game saves mid-room once after each won combat and once when an ancient event finishes.
  - A full run has about 31 of these saves, about 0.6 per room.
  - On the ARAM tapes, mod state was the same at every room entry, across combats, a treasure room, an event and a
    shop.
  - ARAM's state changes at its own act-start save: 3 per run.
- **Deltas must be per saved property, not per save-entry.**
  - All of ARAM's state is one save-entry, `/modifiers/0`, so F2's "only the entries that differ" still writes
    2.9–4.4 KB each time.
  - Per saved property, the act-1 change is about 0.9 KB, and later acts are about 1.3 and 1.8 KB (from source).
- **Recommendation: on by default, with no size threshold.**
  - Write occasion 3 at a mid-room save whose digest differs from the state built up from earlier records.
  - Carry only the changed members, and within `props`, only the changed saved properties.
  - ARAM costs about 4 KB per full run, about 2–3% of a full tape.
  - Auto-Anthonyology costs about 1–2 KB per run, plus what its own checkpoints change.

## 1. When the game saves the run

Callers of `SaveManager.SaveRun` in v0.114.0 **[decompile]**:

| Caller | When | Mid-room? | Per run (full run, 51 rooms) |
|---|---|---|---|
| `RunManager.EnterMapPointInternal` | entering each room | no: this is the room-entry save behind boundary key 30 | one per room |
| `CombatManager` end of combat (after `Hook.AfterCombatVictory`, `room.MarkPreFinished()`) | each won combat, before rewards | **yes** | 28 (all combat rooms in `29DK`) |
| `EventRoom.OnEventStateChanged` | an ancient event (Neow, each act's ancient) finishes | **yes** | 3 |
| `SaveManager.IncrementNumReloads` | on load; rewrites the loaded save | no: resume, occasion 2 | one per resume |
| `Bootstrapper` | debug start | not in play | 0 |

So the game alone saves mid-room about 31 times in a 51-room run. That is up to one save in each combat room and each
ancient room, and none in the other rooms.

### Saves the mods add

| Mod | Caller | When | Per run |
|---|---|---|---|
| ARAM: Mayhem | `HextechRuneSelectionCoordinator.PersistActSelection` | after the act's rune picks are resolved, in the ancient room | 3, one per act |
| ARAM: Mayhem | `DoubleVisionRune` event transaction | only with the Double Vision rune, when an ancient event's last option commits | 0–3 |
| Auto-Anthonyology | `TrainingEvent` / `TrainingRoomOverlay` commit | leaving the Training Room (the case in `mod-screen-choices.md` §4.3) | at most one per act (`CompletedTrainingActs`) |
| Auto-Anthonyology | `FreeformEditorOverlay` | each "add to deck" in the free-form card editor | only when the player uses it |
| Auto-Anthonyology | `BalanceAdjustmentModifier` | after the player confirms a balance batch, before rewards | every second won combat, only with this custom-run modifier |

The two sets add up as follows. A combat room has 1 mid-room save, or 2 with Auto-Anthonyology's balance modifier. An
ancient room has 1–2 with ARAM. Rest sites, shops, treasure rooms and ordinary events have none, unless a mod's own
screen saves there.

## 2. Which saves change mod state

**ARAM: Mayhem [tape].**

- Both tapes have the same digest at every room entry after Neow:
  - `VNGF00HFLNW3`: 4 rooms (combat, treasure, event, combat);
  - `BC4CTTQ7JP0D`: combat, then the resume, then a shop.
- So won combats, treasure, an event and a shop changed nothing ARAM saves.
- The one change is in the Neow room, between occasion 1 and the first room entry. Occasion 1 is the vanilla
  ancient-finished save; the change came at `PersistActSelection`. The occasion 2 record on `BC4CTTQ7JP0D` shows what
  changed (§3).
- Some runes keep saved properties, such as Hubris's stacks and Goliath's base max HP. A run with those would also
  change at combat saves. Each such rune is its own small save-entry on a relic (an int or two). None was picked on these
  tapes. **[source]**

**Auto-Anthonyology [source].**

- With the balance modifier, `AfterCombatEnd` increments `CompletedCombats` before the combat save. So every won combat
  changes the digest, by one int (plus a pending key every second combat).
- Its balance checkpoint changes the deck's generated cards and `AddedPoolCardsPayload`. That is a JSON list that grows
  through the run, and the 4 KB per-property cap applies.
- A Training Room commit changes the edited cards' saved properties and `CardTinkeringRunPayload`.
- Without the balance modifier, only the Training Room and the free-form editor change state mid-room.

## 3. Sizes

ARAM: Mayhem, `/modifiers/0`, per saved property, CBOR bytes **[tape]**:

| Saved property | Occasion 1 (Neow, before the picks) | After the act-1 picks | Changed |
|---|---|---|---|
| `SavedHextechRunConfigurationSnapshotJson` | 1,482 | 1,482 | no |
| `SavedPlayerRuneConfigDisabledIdsJson` | 807 | 807 | no |
| `SavedTelemetryChoicesJson` | 40 | 413 | yes |
| `SavedSeenPlayerRuneIdsJson` | 41 | 186 | yes |
| `SavedRuneSelectionJournalJson` | 44 | 100 | yes |
| `SavedMonsterHexesByActJson` | 41 | 53 | yes |
| `SavedModActiveForRun` | 34 | 38 | yes |
| `SavedRarityByAct`, `SavedResolvedActs` | 33, 34 | 33, 34 | yes |
| 6 others | 241 | 241 | no |
| **Entry** | **2,857** | **3,447** | **7 properties, 857 bytes** |

The two largest properties are the frozen configuration. They never change during a run, and they are 80% of the
entry at the start and 66% after act 1.

What each option costs at ARAM's act-1 save:

| Occasion 3 written as | Bytes |
|---|---|
| The whole state (today's occasion 3) | 3,458 (record) |
| Changed save-entries only (review F2 as written) | 3,447, because ARAM has only one entry |
| Changed saved properties only | about 920 (857 plus about 60 for the record, pointer, owner and the `props` maps) |

Acts 2 and 3, from ARAM's source (`Mayhem/HextechMayhemChoiceHistoryState.cs`, `HextechRuneSelectionJournalState.cs`)
on top of the act-1 bytes **[source]**:

- **What changes at each act's save in single player:**
  - `SavedRarityByAct` and `SavedResolvedActs` (about 33 bytes each);
  - `SavedMonsterHexesByActJson`, a few bytes more per act;
  - `SavedSeenPlayerRuneIdsJson`, a cumulative set of every rune shown: about 145 bytes more per act;
  - `SavedTelemetryChoicesJson`, a cumulative list with one record per pick (options, pick, reroll count): about
    185 bytes per pick, 2 picks per act with the default config.
- **What changes only at act 1:**
  - `SavedModActiveForRun` freezes once.
  - `SavedRuneSelectionJournalJson` gets its character weights once. Its entries are written only on the co-op path
    (`HextechRuneSelectionCoordinator.Multiplayer.cs`), so in single player they stay empty.
- **So:** act 2 changes about 1.3 KB and act 3 about 1.8 KB. As whole entries, these would be about 3.9 and 4.4 KB.
- **Endless mode** adds about 0.5 KB per further act. The telemetry list would reach the 4 KB cap around act 10. From
  then on it is left out and named in key 6.

Per full ARAM run:

| Policy | Mid-room records | Bytes |
|---|---|---|
| Per saved property | 3 (act picks), plus one small relic entry per combat for a stateful rune | about 4 KB, plus about 50–70 B per such combat |
| Per save-entry | 3 | about 11.7 KB |
| Full state | 3 | about 11.7 KB |

Auto-Anthonyology, per full run with the balance modifier **[source, estimated]**:

- 28 combat saves, each changing `CompletedCombats`: about 60 bytes each as a property delta, about 1.7 KB in total.
- 14 balance checkpoints, each changing a few cards' saved properties and the pool payload. These cannot be sized
  without a run. The pool payload is cumulative, so it is resent whole each time it changes, up to the 4 KB cap.
- Up to 3 Training Room commits, each changing the edited cards and the run payload.
- Without the balance modifier: the Training Room commits and free-form edits only.

For scale, `29DK4U7SKR7L` (a 51-room run without mods) is 166 KB.

## 4. Recommendation

1. **Default on.**
   - Write occasion 3 at any mid-room save whose digest differs from the state built up from earlier ModState records.
   - Most mid-room saves change nothing and cost only a digest computation, no tape bytes.
   - The records that remain are 3 per run for ARAM and a few KB per run for Auto-Anthonyology.
   - That is not worth a switch users have to find, and without it the Training Room case has no record at all.
2. **Granularity: changed members, and within `props` each changed saved property by name.**
   - This is the same granularity as the 4 KB size cap.
   - Per save-entry gives ARAM nothing, since its whole state is one entry.
   - Key 7 (removed pointers) still covers entries that disappear. A saved property that disappears needs the same,
     scoped to the entry.
3. **No size threshold.**
   - The per-property cap already bounds each record.
   - Skipping small changes would drop exactly the counters a replay check needs.
   - Skipping large ones would drop Auto-Anthonyology's deck edits, which are the reason for the record.
4. **Optional, Recorder policy: at most one record per room.**
   - With Auto-Anthonyology's balance modifier, a combat room has two changing saves: the combat save and the balance
     checkpoint.
   - Holding the change until the room's last save would halve the records there. The Recorder cannot know which save
     is last, though, and writing at the next room entry gives up the mid-room point that §4.3 asks for.
   - Not worth it at these sizes. Revisit if a mod saves often within one room.
5. **Cost outside the tape.**
   - Corrected 2026-12-04: the Recorder has read `current_run.save` back after every save since 0.4.0, for the digest, so
     default-on adds only the diff. Measured outside the game for Recorder 0.4.5: read, walk, digest and diff take 2.4 ms
     on a 54 KB save and 3.1–5.8 ms on 84 KB saves, so 75–180 ms per run over about 31 saves.

**Some of these records repeat what a replay would rebuild by itself.**

- ARAM's act-pick state follows from the picks, once kind 16 records single-player picks.
- Auto-Anthonyology's `CompletedCombats` follows from the combats.
- The Recorder cannot tell such changes from ones only the record can restore, like the Training Room.
- At about 4 KB per run, writing both is the better trade than guessing.

## 5. What was not measured

- **ARAM acts 2 and 3** are not on a tape. Both tapes end in act 1, and the act 2 and 3 sizes come from ARAM's source
  (§3). Recording a run that reaches act 3 would only confirm them, so none is planned.
- **Stateful ARAM runes** were not picked on either tape. Their saved properties are an int or two each **[source]**.
- **Auto-Anthonyology** was not recorded and is not pursued further. Its record count is from source. The sizes of its
  balance checkpoints and Training Room commits are unknown.
