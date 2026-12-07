# How SPGN and Cairn represent mods: a review

Status: review, 2026-12-04. Decisions taken the same day are listed first. The rest of the note is the original
review.

## Decisions (2026-12-04)

| Topic | Decision | Done |
|---|---|---|
| ModChoice (F3, C1) | Kind 16 becomes E13 part E, with the trimmed keys: 1, 2, 5, 6 (optional), 8, 9 and 11 (RNG in core 8.2 shape, run and player apart), 10 (omitted when completed); key 4 only as a debug option. It is not written when a Choice (kind 2) covers the screen. E15 is no longer a separate extension. | `cairn.md` E13 part E, `schema/spgn.cddl` `mod-choice`, core §5.2. No recorder writes it yet. |
| E14 | Console commands stay their own extension; they are unrelated to mods. | `cairn.md` E14 intro corrected |
| Header keys 130 and 131 (F4) | Dropped, with no fingerprint in their place. The other Cairn header keys keep their numbers (120, 121, 132 mirror preamble keys 20, 21, 32, and every key from 24 to 255 costs the same 2 bytes in CBOR). | Spec and CDDL; Cairn Recorder main b0291de (0.4.1 and earlier tapes still have the copies) |
| E10 and ModState (F6) | Nothing to remove: the overlap is in values, and the spec already says ModState skips the E10 duplicate. | — |
| Mid-room state (F1, F2) | No key 33. Occasion 3 holds only the changes since the built-up state (new key 7 lists what disappeared), is on by default, and is written after any save whose mod state changed, with no size threshold (`mid-room-saves.md`). | `cairn.md` E13 part B, `schema/spgn.cddl`; Cairn Recorder 0.4.5, Cairn Playback 0.9.32 |
| Debug patch map (F5) | Dropped. No key number is reserved for it; specify it again only if a real replay divergence needs per-method patch detail. Preamble keys 30 and 31 already name each mod build and the patches that belong to no loaded mod. | `mod-declared-data.md` §14 marked dropped |


Sources: `spec/core.md`, `spec/extensions/cairn.md`, `schema/spgn.cddl`, `design/mod-declared-data.md` (E13 design, §10 prototypes), `design/HANDOFF-e13.md`, `design/HANDOFF-e13-stage5.md`, `design/mod-screen-choices.md`, `design/HANDOFF-e15.md`, `design/workshop-top-25.md`, `cairn-playback/docs/UNSUPPORTED-MODS.md`, `cairn-playback/src/CairnPlayback/ScreenAnswer.cs`, `ModStateReplay.cs`, `RunSetup.cs`. Recorder `main` at 22911ab (0.4.1), Playback `main` at b37277d (0.9.25).

## The short answer

The core of the design is sound and not an accident:

- **Builds** go in the preamble.
- **Mod-owned save state** goes in kind 14.
- **A cheap digest** goes on each room entry.

That split follows a principle the E13 design states and §10 tested: "the run save is the contract". Each piece covers something no other piece does, and each was measured.

Experimentation did leave six things behind:

1. **The proposed kind 14 key 33 repeats the occasion field.** "Mid-room" is already known from the record's anchor.
2. **E15 is a separate extension, though it is a fifth part of E13.** That is why it needed a new flag on kind 14 rather than reusing the occasion field.
3. **The proposed kind 16 carries five text fields per pick.** Replay needs at most two. It is also written alongside a kind 2 Choice when the mod syncs the pick itself (Downfall).
4. **Header keys 130 and 131 copy preamble keys 30 and 31 in full.** Playback reads neither copy.
5. **The patch map has a number in the design (kind 14 key 7) but not in the spec.** It describes builds, not state, so kind 14 is the wrong record for it anyway.
6. **Stale text.** Core §5.2, the producer line and several E13 design sections describe an earlier state.

There are also gaps. Three of them matter for replay:

- A mod's own co-op network messages are not recorded.
- Declared config (part C) is not built, so Downfall's `PrismaticOption` is still unrecorded.
- Playback never checks the build hashes the Recorder writes.

The recommended shape is mostly a tidy-up:

- One "Mods" extension, with parts A to E.
- An occasion value instead of key 33.
- A kind 16 that holds only what replay needs.
- Change records that hold only what changed.
- No copies of the mod-build keys in the header.

Most of the size saving is in kind 16 and in change records. The header saving is small.

## 1. Inventory: everything mod-related on a tape

"Covered elsewhere?" asks whether another part of the tape already carries the same information.

| # | Where | What | Problem it solves | Status | Size | Covered elsewhere? |
|---|---|---|---|---|---|---|
| 1 | Preamble key 4, header key 3 (core) | Loaded mods as `[id, version]` | Which mods ran | Normative, core | about 20 B per mod, written twice | Header key 3 is core's own copy. Header key 3 can also carry producer metadata, so preamble key 4 is the true list. |
| 2 | Preamble key 30, header key 130; session key 30 if changed; E11 key 21 sub-key 7 on a branch | Per-mod build: source, Workshop ID, `affects_gameplay` (only when false), first 16 B of SHA-256 of the dll and the pck, assemblies with no file, patch summary `[methods, non-UI, 8 B digest]`, other DLL hashes | Is it the same build? Is a version string enough? (ARAM's dll is only a loader.) | Built (E13 part A) | about 45 B per mod; about 550 B for 6 mods with both copies | No: key 4 has only version strings. **Header 130 duplicates preamble 30.** |
| 3 | Preamble key 31, header key 131 | Harmony patches from owners that are no loaded mod: `[owner, methods, non-UI, digest]` | Patches from outside any mod, such as tools and injectors | Built | usually absent | No. **Header 131 duplicates preamble 31.** |
| 4 | Fault record (kind 6) at run end | The patch summary changed during the run | A mod patched late, or the Workshop swapped files | Built | rare | No |
| 5 | Kind 14 ModState, occasions 1 (first save that has mod state) and 2 (resume) | Mod-owned members of the run save, by JSON Pointer, as CBOR. Key 6 names what was left out. | State a mod keeps in the save, such as ARAM's configuration and disabled IDs | Built (E13 part B); Playback applies it with `SavedProperties.Fill` | ARAM: 2.85 KB per record | Partly: `/modifiers/i` props are in E10. The Recorder skips them (`SameAsE10`). |
| 6 | Kind 14 occasion 3 | Full state again when it changed at a room entry | Debugging | Built, off by default (`mod_state_changes`) | full size each time | Mostly repeats the previous record. **It writes the whole state, not what changed.** |
| 7 | Boundary key 30 (room enter) | CRC-32C over the sorted `pointer\tjson` lines of the last save | Detecting a mod-state divergence, room by room | Built; Playback compares it | about 6 B per room, about 330 B per run | No; this is the cheap check that makes skipping full snapshots safe |
| 8 | Kind 14 keys 4 and 5 | Declared config (part C) and code contract (part D) | Live config such as Downfall's `PrismaticOption`, and state not in the save | Reserved, not built (stage 5) | — | No |
| 9 | Kind 14 key 7 (design only) | Per-method patch map | Debugging patches | Claimed in the design, missing from the spec and CDDL | 60–80 KB; rejected as a default | **Wrong record**: it describes builds, not state |
| 10 | Kind 14 key 33 (proposed, E15 part B) | `true` when the record was taken at a save in the middle of a room | Auto-Anthonyology's Training Room: state that changes off the overlay stack | Proposed | full state each time | **Repeats the occasion field, and the anchor already shows it** |
| 11 | Kind 16 ModChoice (proposed, E15) | Owner, mod, call site, screen type, field name, ordinal, typed result, RNG counters after, outcome, E12 timing | Picks on a mod's own screen that never reach `PlayerChoiceSynchronizer` (ARAM runes in single player, Card Tinkering) | Proposed; the prototype completed ARAM screens | about 150–200 B per pick (estimate) | **Repeats kind 2** when the mod also syncs the pick (Downfall, ARAM in co-op) |
| 12 | Run params key 8 (E10), in header key 5 and preamble key 5 | Modifier props, including props a mod adds in a `ToSerializable` postfix (Ultimate Custom Run) | Custom-run settings, vanilla and modded | Built | small | Overlaps item 5 for `/modifiers/i`; E10 takes precedence |
| 13 | Kind 2 Choice | A choice the mod sends through `PlayerChoiceSynchronizer`: Downfall's gem screen, ARAM in co-op (`HXTR` payload) | A mod's synced choices | Core; Playback answers mod screens through `ScreenAnswer` | — | This is the path we want mods to use |
| 14 | Kind 13 NetMessage (E1) | Teammate game messages | Co-op | Built | — | **A mod's own messages are not recorded** (Downfall's `PrismaticOption`) |
| 15 | Kind 15 ConsoleCommand (E14), key 32 | Console commands, which are available whenever the game is modded | Dev and cheat inputs | Built | — | No |
| 16 | Header key 107 (core) | Autoslay flag | An autoplay mod | Core | 1 B | No |
| 17 | Not on the tape | The `mod_state_exclude` config | Shows which mods the user excluded | **Missing** | — | **Playback cannot tell "excluded" from "has no state"** |

## 2. Findings

### 2.1 Overlaps: places where fewer records or keys would carry the same information

**F1. Kind 14 key 33 duplicates the occasion field.** Key 2 already says why a ModState was written. A record written at a mid-room save is a "changed" record. Whether it falls at a room entry or mid-room is already known from its anchor: either it follows a room-enter boundary or it does not.

- Recommendation: drop key 33. Use occasion 3 ("changed since the previous kind 14") for both cases.
- When occasion 3 is written becomes Recorder policy, not format:
  - by default, at a mid-room save that changes the digest;
  - at room entries only with `mod_state_changes`.

**F2. Change records repeat the whole state.** Occasion 3 writes every entry again. For ARAM that is about 2.8 KB each time, even if one counter moved.

- Recommendation: occasion 3 carries only the entries that differ from the state built up from earlier records.
- Add a new key 7 for pointers that were removed. This takes the number the design claimed for the patch map; see F5.
- Occasions 1 and 2 stay complete. Seeking and resumes start from them.
- This matters most once mid-room change records are on by default.

**F3. Kind 16 versus kind 2, and versus an existing choice record with a source tag.**

Kind 16 is justified as its own record:

- Kind 2's payload is opaque game net data, replayed through the synchronizer.
- A mod-screen pick is replayed by completing the screen's `TaskCompletionSource`. Nothing in the game would read it as net data.
- A "source tag" on kind 2 would not remove the need for the screen type and a typed result.
- Aux (kind 5) has text type names and slots of fixed meaning, and is not an input record.

Kind 16 is too large and sometimes redundant:

- **Redundant with kind 2:** when a mod syncs the pick itself, both records are written and Playback has to choose. Recommendation: the Recorder drops a kind 16 when a kind 2 from the same owner is synced before the screen's task completes. The record is then needed only for the unsynced path. Playback's rule is that kind 2 wins, which is what `ScreenAnswer` already does. This also settles E15's open question about which record Playback prefers in co-op.
- **Too large:** replay needs only:
  - the screen type, to know which screen to wait for;
  - the field name, only when the screen has more than one pending task;
  - the result;
  - the outcome, which can be omitted when the screen completed.

  The rest can be derived or is diagnostic only:

  | Field | Why it can go |
  |---|---|
  | Key 3, mod | It is the screen type's assembly, which maps to the inventory. If the mod is not loaded, the type cannot be found either. |
  | Key 4, call site | Diagnostic only. |
  | Key 7, ordinal | Record order already gives it. |

  Recommendation: keep keys 1, 2, 5, 6 (optional), 8, 9 (optional) and 10 (omitted when completed). Move the call site to a debug option. Drop the mod and the ordinal. Estimate: saves about 80–100 B per pick, or about 1.5–2 KB on an ARAM run with about 20 rune screens.

- **Key 9 has its own RNG shape.** It is keyed by stream name and mixes run and player streams. Core RNG maps (§8.2) are keyed by uint enum and split by player. Recommendation: use the core RNG-map shape, and only for streams that moved. It is verification, not input, so it stays optional.

**F4. Header 130 and 131 copy the preamble.** About 550 B for 6 mods. Playback reads neither copy. The header is the summary for tools that list tapes without reading the body. Such tools need "which mod set and builds", not every hash.

- Recommendation (revised 2026-12-04): drop header keys 130 and 131, and add no fingerprint. Header key 3 already lists mod IDs and versions for tools that list tapes. An 8 B fingerprint, to group tapes made with identical builds, could be added later if a tool ever needs one.
- The saving is small, about 0.3% of a 150 KB tape. Its main value is one copy instead of two.

**F5. The patch map has no proper home.** It describes builds, not state. Recommendation at review time: a debug-only preamble key 33, `record_patch_map`, never on by default. That frees kind 14 key 7 for F2. **Decided 2026-12-04: dropped**, with no number reserved.

**F6. E10 and ModState overlap, and the overlap is acceptable.** E10 holds run-setup input, which a vanilla custom run needs too. Kind 14 holds what mods saved. The only overlap is props a mod adds on modifiers present at start, and the Recorder already removes it (`SameAsE10`). The spec already states the rule: `cairn.md` E13 part B says ModState skips the E10 duplicate. Nothing should be removed from either section, because the overlap is in values, not in fields. (Corrected 2026-12-04: the first version of this note said the rule existed only in code.)

**F7. Placing the digest on the boundary is right.** The room-enter boundary is where the tape already keeps its checks: RNG and state anchors. A digest on kind 14 would need a record at every room. Keep it as it is.

### 2.2 Gaps: things a replay or a mod author still needs

**G1. A mod's own co-op network messages** (E13 §10 question 5): Downfall's `PrismaticOption`, Auto-Anthonyology. E1 records only the game's own message types. This needs a short investigation into whether mod `INetMessage` types go through the same handler E1 patches. If they do, E1 can record them with the owning mod. This is the largest remaining co-op hole.
**Done 2026-12-04** ([`mod-net-messages.md`](mod-net-messages.md)): not through E1's existing patch, but every teammate message passes `NetMessageBus.SendMessageToAllHandlers`, so E1 now records mod types from there with the owning mod (key 7) and a before-the-run flag (key 8); Cairn Recorder 0.4.2, Cairn Playback 0.9.28; seen in a played co-op run ([`e1-mod-net-messages-results.md`](e1-mod-net-messages-results.md)). Auto-Anthonyology's Training Room was never a gap: it syncs through the game's `PlayerChoiceSynchronizer`, which is already recorded as Choice records.

**G2. Declared config (part C) and the code contract (part D)** are stage 5. *Update: part C is built (Recorder 0.4.3, Playback 0.9.29; cairn.md E13 Part C); part D is not.* Until part C exists, Downfall's single-player `PrismaticOption` is unrecorded. The format slots (kind 14 keys 4 and 5) are fine.

**G3. Playback ignores the build hashes.** The design's refuse/warn matrix (`mod-declared-data.md` §7) is not built. Today `RunSetup` compares only `[id, version]`. Recommendation: compare preamble key 30 with the loaded builds. Warn on a dll or pck hash difference; also warn on a patch summary difference (non-UI count or digest).

**G4. `mod_state_exclude` is not recorded.** *Update: done, key 6 `"<mod ID>: excluded"` (Recorder 0.4.3, Playback 0.9.29).* Recommendation: add the excluded mod IDs to kind 14 key 6, with reason `excluded`. This costs a few bytes and lets Playback say "not recorded on purpose".

**G5. Mid-session file swaps** (§10 question 6). They are caught only through the patch digest at run end and the session-30 diff on a resume. This is enough. A changed dll whose patches are the same does not change replay.

**G6. Things no record can solve; they belong in the mod-author checklist** (`mod-declared-data.md` §12):

- unseeded `Random.Shared`;
- screens with no task;
- state kept only in the mod's own objects (Handpicked);
- deck adds and removes made outside the save path.

The checklist should also say: "route single-player picks through `PlayerChoiceSynchronizer`". That makes kind 16 unnecessary for that mod.

**G7. Co-op clients record no ModState.** A client writes no run save. This is by design: the host's tape has it. Say so in the spec.

### 2.3 Consistency

**C1. E13 and E15 should be one extension.** Both answer "what did mods do that the game's own records miss". They share the inventory: E15 attributes picks to mods through E13 part A. E15's mid-room state is a kind 14 occasion. Recommendation:

- One Cairn section, "Mods (E13)", in five parts: A builds, B state, C declared config, D code contract, E screen choices (kind 16).
- E15 stays a name for the experiment, not a separate spec section. E14 (console commands, kind 15) has nothing to do with mods and stays separate.
- E-numbers record when work was done, while spec sections should be organized by subject.

**C2. Key 30 means different things in different records**: the inventory on the preamble and session, the digest on the boundary. Keys are per kind, so this is legal. Recommendation: say in the spec that keys 30–39 are the mod block on every kind:

| Record | Key | Meaning |
|---|---|---|
| Preamble and session | 30 | inventory |
| Preamble and session | 31 | unattributed patches |
| Boundary | 30 | digest |

No renumbering is needed.

**C3. Kind numbers.** Keep kinds 13–16. Core §9.3 already scopes kinds 13 and above to the producer in header key 6.

- Moving them to 128 or above, as open question 1 suggests, would cost 1 extra byte on every such record. CBOR codes 0–23 in the initial byte.
- E1 writes many records in co-op, so that extra byte adds up.
- If open question 1 is adopted, reserve 13–23 for Cairn by agreement rather than moving.

**C4. The CDDL lets different producers write different Cairn kinds.** Kinds 14 and 15 accept only `cairn-recorder`; kind 13 also accepts `spgn-recorder`. Make them one rule.

**C5. The player key differs from record to record**:

| Record | Player key |
|---|---|
| RewardClaim | 9 |
| ShopBuy | 8 |
| RestOption | 5 |
| ConsoleCommand | 4 |
| ModChoice (proposed) | 2 |

Renumbering the existing records is optional. For the new kind 16, follow whichever rule is chosen. Kind 2's owner is key 3, which is the closest model.

**C6. Mods are referred to in two ways.** Kind 14 entries and kind 16 name a mod by manifest ID; the inventory is matched by position to preamble key 4. Both are fine, because the positional one sits in the same record as key 4. Keep manifest IDs as the rule for records: they survive a resume whose mod list differs.

**C7. Stale text:**

- Core §5.2 lists only kind 13 as used by Cairn.
- The producer line in `cairn.md` (L14) has no E13.
- The start of E14 in `cairn.md` (L627) calls E13 a proposal on a branch.
- `mod-declared-data.md`:
  - §1.6 says ARAM's runes go through the synchronizer. That is false in single player.
  - §3.2 says the manifest key "needs a test". §10 has since tested it.
  - §4 says occasion 1 is the first room's save. As built, it is the first save that has mod state.
  - §5 says the cap is per entry. As built, it is per member or property.
  - §7.1 plans the resume-path restore. Playback uses `Fill`.
- `workshop-top-25.md` still opens with "23 of 25". After its own correction the number is lower.

## 3. Recommended target shape

| Item | Today | Target |
|---|---|---|
| Spec home | E13 section plus a separate E15 proposal | One "Mods" section, parts A–E. The key 30–39 mod block is documented. |
| Builds | Preamble keys 30 and 31; header keys 130 and 131 copy them | Preamble keys 30 and 31 unchanged. Header keys 130 and 131 are dropped. |
| Patch map | Design: kind 14 key 7 | Dropped; no number reserved |
| ModState occasions | 1 first, 2 resume, 3 changed (full state, debug), plus the proposed key 33 | 1 first and 2 resume, both complete. 3 holds only changed entries, plus key 7 for removed pointers. Key 33 is dropped. When records are written is Recorder policy. |
| ModState key 6 | Private, local-path and too-large values | Also lists excluded mods (`mod_state_exclude`) |
| E10 and ModState | `SameAsE10`, in code and in the spec | Unchanged |
| Digest | Boundary key 30 | Unchanged |
| Kind 16 | 10 keys plus timing; written next to kind 2 | Keys 1, 2, 5, 6?, 8, 9? (core RNG shape) and 10 (omitted when completed). Not written when kind 2 covers the pick. Call site only as a debug option. |
| Kind numbers | 13–16 | Unchanged; stated as producer-scoped |

Size: roughly neutral to smaller.

- Savings:
  - about 0.5 KB per tape from dropping the header copies;
  - about 80–100 B per mod-screen pick;
  - a few KB per mid-room change record (deltas instead of full state).
- Additions: a few bytes for excluded mods.
- These are estimates from the design's own numbers. Nothing has been measured on a tape.

## 4. Migration list (if accepted)

### Spec (spgn-spec)

1. `cairn.md`:
   - Merge E15 into E13 as part E (kind 16, trimmed as in §3).
   - Add a "mod key block" paragraph.
   - Update the summary table and the producer line.
   - Remove the stale paragraph at the start of E14.
2. `cairn.md` E13 part B:
   - Occasion 3 means changed entries only.
   - Kind 14 key 7 lists removed pointers.
   - Key 6 gains reason `excluded`.
   - State that a co-op client writes no ModState.
3. `cairn.md` E13 part A:
   - Drop header keys 130 and 131.
   - ~~Preamble key 33 is the debug patch map.~~ Dropped (F5).
4. `core.md` §5.2: list Cairn kinds 13–16 as producer-scoped.
5. `schema/spgn.cddl`:
   - kind 16 (trimmed);
   - kind 14 key 7 (removed pointers); no key 33;
   - ~~preamble key 33 (debug patch map)~~ dropped (F5);
   - drop header keys 130 and 131;
   - one producer rule for kinds 13–16.
6. Design docs:
   - Fix the stale sections in `mod-declared-data.md`.
   - Update the HANDOFF-e15 records to the trimmed kind 16 and occasion 3.
   - Fix the headline count in `workshop-top-25.md`.
7. Mod-author checklist: add "sync single-player picks", unseeded RNG, and screens with no task.

### Recorder (cairn-recorder)

1. Header: stop copying keys 30 and 31 (`TapeBuilder.cs:78-80`).
2. Kind 14:
   - Occasion 3 writes only changed entries (diff against the state built up from earlier records) and the removed pointers.
   - The new default policy writes occasion 3 at mid-room saves that change the digest. This needs the `SaveManager.SaveRun` hook E15 part B planned.
3. Kind 14 key 6: add excluded mods.
4. ~~Move the patch map option to preamble key 33.~~ Dropped (F5): nothing to build.
5. Kind 16, when built: the trimmed keys; drop the record when a kind 2 from the same owner is synced during the screen's lifetime; RNG in the core shape.

### Playback (cairn-playback)

1. Compare preamble key 30 with the loaded builds, as in design §7 (G3).
2. Kind 14: rebuild state by applying occasion 3 changes on top of the earlier records; report `excluded` mods as not recorded on purpose.
3. Kind 16 reader feeding `ScreenAnswer.CompleteAsync`. Kind 2 wins when both are present.

### Open, needs investigation first

- ~~G1: are a mod's net messages recordable through E1's existing patch?~~ Answered: not that patch, but through the message bus; built (see G1).
- ~~How often mid-room saves happen, and how big the changes are, on ARAM and Auto-Anthonyology tapes.~~ Answered in [`mid-room-saves.md`](mid-room-saves.md): about 4 KB per ARAM run of change-only records; it recommends occasion 3 on by default, per saved property, with no size threshold. Not decided yet.
