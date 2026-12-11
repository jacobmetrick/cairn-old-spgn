# A Cairn tape format without SPGN's constraints: design (2026-12-10)

Status: **design only, nothing built.** It answers `HANDOFF-next-format.md`. Game version for every claim: v0.114.0.

## 0. Decisions (the user, 2026-12-10)

- **The new format stands alone.** A new recorder and a new playback are built on `.cairn` only, wholesale, not by
  migrating the current mods piece by piece. Nothing in the new world writes `.spgn`.
- **SPGN interop is not a priority.** A `.spgn` exporter is a stretch goal for later; importing Spirebird `.spgn` tapes
  into the new playback is a later goal too. Cairn-written `.spgn` tapes (with Cairn's E extensions) are not supported
  any further: only the user made them.
- **Numbering is a convention, not a constraint.** Where the new format records what a `.spgn` tape records today, it
  reuses SPGN's numbers for it; it is free to restructure everything else.
- **Name:** the format is Cairn; the magic is `CAIRN`, the file extension `.cairn`.
- **A new repository** (decided 2026-12-10): the new work goes to a new `jacobmetrick/cairn`; this repository becomes `cairn-old-spgn` (section 11.2).

## 1. What changed from the hand-off

Checked against `spec/spec/core.md`, `spec/spec/extensions/cairn.md`, `recorder/docs/FORMAT.md`,
`playback/src/Spgn/RunCounters.cs` and `playback/docs/GAME-SEEK.md`. Most claims hold (container layout, no
compression, 19 extensions E1–E20 with no E15, dump keys 5 and 6, the dump defaults of both recorders, the two reader
copies, the byte-for-byte match with four Spirebird tapes). Corrections:

1. **"+12–16% on a lean tape" compares compressed saves with an uncompressed tape.** 48 saves in one Brotli stream
   (16–19 KB) are 10–13% of a lean `.spgn` (146–161 KB). Against the lean tape *compressed* the same way (29–32 KB)
   they add **48–60%**. The useful number is the total: a compressed tape with all 48 checkpoints is **46–51 KB, about
   a third of today's uncompressed lean tape** (section 7).
2. **Cairn Recorder already records the action and hook IDs** (E4: action key 6; E5: hook IDs on `hook_action`,
   `action_resumed`), and choice records carry their choice ID (core 6.4). `RunCounters` uses them when present. What
   is *not* recorded is: choices the game settled by itself (they reserve a choice ID, and inside a card play they take
   an action ID on resume, with no record), and reward set IDs. Proposal 3 is therefore two new records and counters
   at checkpoints, not a rewrite (section 5).
3. **The floor-46 miss (518 vs 517) was `combat.lastExecutedActionId`** (GAME-SEEK.md, step 2), the action counter,
   on a Cairn Recorder tape that has E4 IDs. The tape's derivation could not place the action ID of a game-settled
   choice's resume. Same conclusion as the hand-off, sharper cause.
4. **Random access by chunk is not needed.** With one Brotli window across chunks a chunk cannot be decoded alone,
   and a keyframe that resets the window costs 2.5–2.8× in size (section 7.1). But decoding a whole run is cheap: the
   largest Spirebird tape (36 MB raw) decodes in 12 ms, a dump tape in 4 ms, a lean tape in 0.3 ms. A seek decodes
   from the start of the stream and parses only from the checkpoint on.
5. **Not every out-of-combat input is a net action** (open question 4). Map votes, treasure relic picks, the next-act
   vote, potions and console commands are; rewards, the shop, events (Neow included), rest sites and chests are net
   *messages*, whose receive handlers only act for a remote sender. Each still has a serialized form (section 6).
6. Smaller: GAME-SEEK.md gives a kept save as about 70 KB (game JSON); the hand-off's 95 KB is the indented
   `cairnstart.json` file. Compact JSON of the save plus counters is 40–41 KB. The hand-off's 7X40QM2N7HKV one-stream
   figure (20.3 KB) was of the whole start files; the save and counters alone are 16.3 KB.

## 2. Goals and non-goals

Goals: exact, fast seek to any room on any tape without a replay having been there; one file that is valid at every
moment (no finalizer); a crash loses at most the current record; counters recorded, not inferred; smaller files than
today, dumps included; one reader, shared by the new recorder, the new playback and the tools.

Non-goals: SPGN interop (the exporter and the Spirebird import are later goals, sections 9 and 10); reading
Cairn-written `.spgn` tapes; replacing SPGN for other producers; mid-combat seek points (the game has no combat save;
GAME-SEEK.md (b)); decoding a chunk alone.

Constraints: C# only, using what the game's runtime already ships (`System.IO.Compression.Brotli.dll` and
`System.IO.Compression.Native.dll` are in the v0.114.0 Windows build; the game itself uses `GZipStream` from the same
native library); generic mod handling only; mod storage per Workshop rule R5.

## 3. Layout

All container integers little-endian. CRC is CRC-32C as in core 2.1.

```
file    = lead, { chunk }, [ trailer ]
lead    = "CAIRN", u8 major, u8 minor, u8 flags                      (8 bytes)
chunk   = u32 length L, u8 kind, u8 cflags, u16 reserved,
          u32 first record number, L bytes payload, u32 CRC-32C       (CRC over kind..payload)
trailer = u64 offset of the index chunk, "CAIRN", 3 zero bytes,
          u32 CRC-32C of the 16 bytes before it                       (20 bytes)
```

| Chunk kind | Payload | Notes |
|---|---|---|
| 1 header | CBOR map (section 4), uncompressed | First chunk. Written at recording start. A resumed session adds a Session record, never a second header. |
| 2 body | the bytes a `BrotliEncoder` produced up to a `Flush` | Concatenated in file order they form one Brotli stream per *segment*. `cflags` bit 0 = first chunk of a segment (new encoder). |
| 3 tail | raw CBOR records, uncompressed | The current room's records, appended and flushed one by one (as today's journal). Replaced by a body chunk at the next room boundary. |
| 4 index | CBOR map, uncompressed | Written on close (section 3.2). |

Decoded body = a sequence of CBOR records (section 5), no array head, no count.

### 3.1 Writing

- **Body chunks at room boundaries.** The writer feeds each record to the encoder, and at each room entry (before the
  room's checkpoint record) flushes, then writes the encoder's output as one body chunk. Measured: +6–8% over one
  stream, against +65–75% for a flush per record (section 7.2).
- **Per-record durability through tail chunks.** Between room boundaries, each record is also appended as a tail chunk
  and flushed to disk. At the next boundary the writer truncates the file back to the end of the last body chunk and
  writes the new body chunk (whose content includes those records). A crash leaves body chunks followed by tail
  chunks; the reader takes both. A torn last chunk fails its CRC and is dropped (at most one record).
- **Segments.** A resumed session (save and quit, crash) cannot continue the old encoder, whose state was in memory. It
  starts a new segment: a body chunk with `cflags` bit 0 and a fresh encoder. The window resets only there (a handful
  of times per run at most), and the tail chunks a crash left are re-encoded into the new segment first.
- **Encoder settings: quality 5, window 22 (4 MB).** q11 is 10–15% smaller but costs 70–120 ms per save alone on
  this machine, q5 1.5–3.6 ms. Window 20 already holds the previous save (the saves alone measured the same at windows
  20, 22 and 24); 22 leaves room for dump tapes. Encoding runs off the game thread (as today's in-progress snapshots).
- **Repack on close (best effort, the writer SHOULD do it):** when a run ends, the writer re-encodes the body as one
  q11 segment with the same chunk boundaries (1–4 s on a full run, off the game thread; measured gain 10–15%), writes
  it to a temporary file beside the tape, then replaces the tape. The index records `repacked`. If the game quits
  first, the next launch repacks closed tapes that lack it; a failed repack leaves the q5 file, which is still valid.
  Readers never depend on it.

### 3.2 Reading and the index

- A file with a valid trailer is closed; its index chunk gives, per segment, the file offset of its first chunk, and per
  checkpoint and room: record number, floor, room type, and the byte offset of the record in the decoded segment. A
  seek decodes the segment up to that offset (milliseconds) and parses from there.
- A file without a trailer is in progress (today's E6 result 3 without a separate snapshot file). The reader scans
  chunk headers (one 12-byte read per chunk, ~50 per run), drops a bad last chunk, decodes, and builds the index
  itself. Nothing else differs.
- Integrity: each chunk's CRC replaces the whole-file CRC. The index holds a SHA-256 of the decoded records for tools
  that want a content hash (the seek cache key, branched tapes' E11 reference).

## 4. Header

One CBOR map, keys from one registry (section 5.1). It holds what today is split over header, preamble and late
extensions, all known at recording start:

- schema version (uint) and **capability flags** (array of uint): 1 action IDs, 2 hook IDs, 3 choice IDs and settled
  choices, 4 reward set IDs, 5 checkpoints, 6 raw inputs, 7 checksums, 8 full-state dumps, 9 decision timing (E12),
  10 attention and offers (E17), 11 mod state (E13 B), 12 co-op seat logs. **Until the first Workshop release**
  every reader handles every capability, so writers set the flags and readers don't check them. From that release on,
  anything added where SPGN would have added an extension gets a new flag, and readers test flags, not recorder
  versions.
- seed, game version, commit, build (platform, `main_assembly_hash`, E20), model-ID hash, vocabulary (`net:` + version).
- run params with custom-run flag (E8), modifier settings (E10), start time (E16), acts (E19).
- recorder `[name, version]`, unlock state (core 4.5, E9 per player), mod inventory with builds and Harmony summary
  (E13 A), declared mod config (E13 C), console settings (E14 A), branched-from reference (E11).
- result, claims and integrity counts move to the index (known only at close); a reader of an in-progress file counts
  them itself, as `spgn-info` does today.

## 5. Records

Each record is a CBOR map with integer keys, key 0 = kind, as today (core 5, CBOR profile of core 3 unchanged:
definite lengths, no floats, no tags, insertion order free). **By convention, a record or key that holds what a
`.spgn` tape holds today keeps SPGN's number** (extensions included), which also keeps a later exporter simple. It is
not a constraint: records can be merged, split or dropped where that is cleaner (for example the preamble and the
NetIdTable fold into the header, section 4). Readers skip unknown kinds and keys (core 9).

### 5.1 One registry

A `registry.md` in the new format's spec lists every kind and key once, with its type, the capability flag that
promises it, and where the convention came from (core section or E entry). New numbers are taken there; there are no
extensions. SPGN's `core.md` and `cairn.md` stay as they are, describing `.spgn`.

### 5.2 New record kinds

| Kind | Name | Keys |
|---|---|---|
| 20 | Checkpoint | 1 point (0 recording start or resume, 1 map move / room entry, 2 fight end `pre_finished_room`); 2 floor; 3 save encoding (0 = the game's `SaveManager.ToJson` of `SerializableRun`, UTF-8); 4 save (bytes); 5 counters (5.3); 6 per-player combat leftovers (today's `cairn_player_combat`); 7 mod state (E13 part B's records, as bytes, keyed by mod); 8 the game's save schema version |
| 21 | ChoiceReserved | 1 owner net ID; 2 choice ID; 3 action ID of the action it was made in (absent outside combat); 4 action ID its resume took. A choice the game reserved and settled by itself (`CardSelectCmd.FromHand` with no more cards than must be picked), written at the next record. |
| 22 | RewardSetBegun | 1 owner net ID; 2 reward set ID (`RewardsSetSynchronizer.BeginRewardsSet`), empty sets included (rest-site heal). |

New keys on existing kinds: **40** raw input (6), **41** a checkpoint reference on a Boundary record (the record
number of the room's checkpoint, so a tool that walks rooms finds it without the index).

### 5.3 Counters

Checkpoint key 5 = `{1: next action ID, 2: next hook ID, 3: {net ID: [next choice ID, next reward set ID]}}`, read at
the save point: `ActionQueueSet._nextId`, `ActionQueueSynchronizer._nextHookId` (both reflected today in
`GameSeekCache`), `PlayerChoiceSynchronizer` and `RewardsSetSynchronizer.GetNextRewardIds()`. With kinds 21 and 22 and
the existing E4/E5 IDs, every counter between checkpoints is "one past the highest seen". `RunCounters`' inference
stays only for old tapes. If a reflected field is renamed in a patch, the writer leaves key 5 out and clears flag 4,
not the whole checkpoint.

### 5.4 Checkpoint encoding

**Full saves, no diffs.** Measured (7.1): inside a shared Brotli window a JSON patch saves nothing (16.7 vs 16.3 KB;
18.8 vs 18.5 KB), a line diff is worse (20.9 vs 18.4 KB), and both add a patch format, its version drift and a chain to
walk. Diffs pay only when each save is compressed alone (98 KB of gzipped patches against 391 KB of gzipped saves),
which this format never does. A checkpoint decodes to a save the game loads as is.

Where: one at recording start (point 0; a resumed save then carries its starting state, so Playback needs no run
history lookup), one at every map move, one at each fight end (point 2), and one at each resume (the save the game
loaded). Writing cost: the game already runs `RunManager.ToSave` at those points when saving is on; the recorder must
call it itself only on runs with saving off (replays). Serializing measured 0.1–2 ms per save, compression 1.5–3.6 ms
at q5, both off-thread except `ToSave`.

### 5.5 Checks

- Checksum records (kind 7) on every action, as today.
- Full dumps: key 5 as a CBOR **byte string** (the `NetFullCombatState` bytes, not base64), key 6 (the text copy) not
  written. Opt-in, or automatic around a checksum that differed (a replay can write a branched tape with them).
  Compressed, a full-dump tape is 190–230 KB already (7.3), so opt-in is cheap; the text copy only doubled raw size.

## 6. Two layers for inputs

The meaning-level records stay (Action, Choice, RewardClaim, ShopBuy, RestOption, Aux, E13 E screen choices). Key 40
adds, beside each, the game's own serialized form, written with the game's `PacketWriter`:

`40 = [form, type name, bytes]`, form 0 = net action (`INetAction`), 1 = player choice (`NetPlayerChoiceResult`),
2 = net message (`INetMessage`).

Survey of v0.114.0 `sts2.dll` (ilspycmd), every input outside combat:

| Input | Game entry point (local player) | Serialized form | How a replayer feeds it |
|---|---|---|---|
| Map move | `MapSelectionSynchronizer.OnLocalPlayerVotedFor` | net action `NetVoteForMapCoordAction` | enqueue |
| Next act | `ActChangeSynchronizer.SetLocalPlayerReady` | net action `NetVoteToMoveToNextActAction` | enqueue |
| Treasure relic | `TreasureRoomRelicSynchronizer.PickRelicLocally` | net action `NetPickRelicAction` | enqueue |
| Potion use or discard | action queue | `NetUsePotionAction`, `NetDiscardPotionGameAction` | enqueue |
| Console command | action queue | `NetConsoleCmdGameAction` | enqueue |
| Reward take / skip set | `RewardsSetSynchronizer.SelectLocalReward`, `SkipLocalRewardsSet` | message `RewardSelectedMessage` (set ID, index), `RewardSetSkippedMessage` | call the local method with the decoded index |
| Card reward pick, any card or relic select (events, smith, mend, Neow's picks) | `CardReward`, `CardSelectCmd`, `RelicSelectCmd` through `PlayerChoiceSynchronizer` | player choice `PlayerChoiceMessage` / `NetPlayerChoiceResult` | `ReceiveReplayChoice` (as UndoAndRedo does) |
| Shop purchase | `MerchantSynchronizer.PurchaseLocalEntry` | message `MerchantEntryPurchasedMessage` | local method |
| Shop card removal | `RewardSynchronizer.DoLocalCardRemoval` | message `CardRemovedMessage`, then a player choice | local method, then choice |
| Event option (Neow is an event) | `EventSynchronizer.ChooseLocalOption` | message `OptionIndexChosenMessage` (type Event) or `VotedForSharedEventOptionMessage` | local method |
| Rest site option / leave | `RestSiteSynchronizer.ChooseLocalOption`, `BeforeLocalRestSiteExited` | message `OptionIndexChosenMessage` (type RestSite), `RestSiteSkippedMessage` | local method |
| Chest open, Crystal Sphere | `OneOffSynchronizer.DoLocalTreasureRoomRewards`, `DoLocalCrystalSphereRewards` | `TreasureChestOpenedMessage`, `CrystalSphereRewardsMessage` | local method |
| Reward results (gold, relic, potion obtained, gold lost) | `RewardSynchronizer.SyncLocal*` | `RewardObtainedMessage`, `GoldLostMessage` | none: results of the inputs above, kept for checks |

Findings:

- **Every out-of-combat input has a serialized form**, but only five are net actions. The rest are messages the game
  builds even in single player and hands to `NetSingleplayerGameService.SendMessage`, which is empty. Their receive
  handlers apply the input for the *sender* as a remote player, so they cannot drive the local player in a replay.
- So "no per-action decoder" holds for combat and for the five net actions; out of combat the raw layer needs a fixed
  table of about ten message types, each decoded with the game's own `Deserialize` and passed to the matching local
  method. That is still far less than today's screen driving, and it is version-checked by the type name.
- The game's own `CombatReplay` covers combat only (`CombatReplayEventType`: GameAction, HookAction, ResumeAction,
  PlayerChoice). Nothing in the game records the out-of-combat messages; the recorder must capture them itself.
- Capture: Harmony postfixes on the local entry points above (about twelve methods). Patching
  `INetGameService.SendMessage<T>` instead would need one patch per message type instantiation; the entry points are
  simpler and also carry the local context. Mods' own messages stay with E1 (kind 13), handled generically.
- The raw layer is tied to the game version (`vocabulary` and build in the header). A replayer on another version uses
  the meaning layer, as today.

## 7. Measurements

Tool: `spec/design/prototypes/next-format-measure` (output in `results-2026-12-10.txt`). Data: copies of the Cairn
Recorder lean tapes of N5WQALPVD6BR and 7X40QM2N7HKV, their repro tapes with full dumps, their 48 kept room-entry
saves each (`gameseek-proto` env), and the largest Spirebird tape in the corpus. .NET 9 `BrotliEncoder`; times on this
machine. Saves measured as compact JSON of the save plus `cairn_counters`, 40–41 KB each.

### 7.1 Saves alone (48 per run)

| | 7X40QM2N7HKV | N5WQALPVD6BR |
|---|---:|---:|
| raw (compact JSON) | 1,978 KB | 1,927 KB |
| each gzipped alone | 391 KB | 383 KB |
| each Brotli q11 alone | 325 KB | 318 KB |
| one stream, q11 | 16.3 KB | 18.5 KB |
| flush per save, q11 / q9 / q5 | 18.4 / 19.6 / 20.3 KB | 20.2 / 22.3 / 23.0 KB |
| flush per save, keyframe (window reset) every 16 / every 8 saves | 32.0 / 51.3 KB | 33.5 / 52.4 KB |
| flush per save, window 20 / 22 / 24 | 18.4 KB each | 20.2 KB each |
| JSON patch between saves: raw / each gzipped | 464 / 98 KB | 457 / 97 KB |
| first save + patches, one stream q11 / flush per save | 16.7 / 19.1 KB | 18.8 / 21.1 KB |
| full every 8 + patches, window reset at each full | 53.4 KB | 54.8 KB |
| line diff of indented JSON, flush per save | 20.9 KB | 23.0 KB |
| encode one save alone: q5 / q11 | 3.6 / 120 ms | 1.5 / 72 ms |

### 7.2 A whole tape: lean records plus the 48 saves

| | 7X40QM2N7HKV | N5WQALPVD6BR |
|---|---:|---:|
| today's lean `.spgn` (uncompressed) | 161 KB | 146 KB |
| lean records only, one stream q11 | 32.3 KB | 28.8 KB |
| lean records only, flush per record | 66.1 KB | 56.8 KB |
| lean + saves, one stream q11 | 47.8 KB | 46.0 KB |
| lean + saves, **chunk per room**, q11 | **50.9 KB** (49 chunks) | **49.6 KB** |
| lean + saves, chunk per room, q5 | 57.7 KB | 57.2 KB |
| lean + saves, chunk every 64 records | 50.2 KB | 48.7 KB |
| lean + saves, chunk per record | 83.4 KB | 76.1 KB |
| lean + (full save every 8, patches between), chunk per room | 52.1 KB | 51.2 KB |

### 7.3 Chunk size on dump tapes (records with full `NetFullCombatState` dumps)

| | N5WQALPVD6BR dumps | 7X40QM2N7HKV dumps | largest Spirebird |
|---|---:|---:|---:|
| raw | 5,594 KB | 7,192 KB | 36,196 KB |
| one stream (q11; Spirebird q9) | 200.0 KB | 187.8 KB | 282.6 KB |
| flush per 16 KB raw | 224.1 (+12%) | 215.2 (+15%) | 314.2 (+11%) |
| flush per 64 KB raw | 210.9 (+5%) | 201.1 (+7%) | 302.1 (+7%) |
| flush per 256 KB raw | 204.2 (+2%) | 193.1 (+3%) | 289.3 (+2%) |
| flush per 1 MB raw | 201.5 (+1%) | 189.7 (+1%) | 284.3 (+1%) |
| flush per record | 252.3 (+26%) | 245.6 (+31%) | 340.1 (+20%) |
| q5, one stream | 228.9 KB | 216.5 KB | 299.8 KB |

Decoding a whole one-stream file (q5): 0.3 ms for a lean tape, 4.0–4.3 ms for a dump tape, 11.6 ms for the 36 MB
Spirebird tape.

### 7.4 What the numbers decide

- A flush costs a few hundred bytes; per room it is +6–8%, per record +65–75%. Hence body chunks per room and raw tail
  chunks for durability (3.1).
- Window resets are what cost (2.5–2.8× at every 8 saves); decoding is so cheap that keyframes buy nothing.
- Diffs buy nothing inside the window; full saves stay.
- q5 vs q11: +13–15% on the whole tape for 30–50× less CPU. q5 live, q11 repack on close.
- With every checkpoint, the new tape is a third of today's lean tape; with dumps too, about 200 KB against 6–7 MB.

Not measured: the time of `ToSave` itself at a map move in a live game (the game already calls it there when saving is
on); co-op saves; tapes from other game versions; macOS and Linux builds' shipping of `System.IO.Compression.Native`
(checked on Windows only).

## 8. Co-op

Each machine records its own file (a seat cannot see the others' local inputs before they arrive), as today, with the
seat's net ID in the header. Records already carry owners (E2) and teammates' messages (E1). New here: every checkpoint
is the full multiplayer save (`current_run_mp`), which holds all players, and its counters list every player's choice
and reward set IDs. One merged log per run is left open: it needs a merge tool over seat files, and the host's file
alone already holds every action (they pass through the host's queue), so the gain is small.

## 9. Later: a `.spgn` exporter (stretch goal)

Not part of the first build. If Spirebird Stats or Spire Codex users want a run, a `cairn-tool export` would decode the
records, drop what SPGN has no place for (checkpoints, settled choices, reward set records, raw inputs), turn dump bytes
back into base64, rebuild the preamble, NetIdTable and header from the header map, and write the SPGN container with
its count and CRC. The numbering convention (section 5) keeps that a filter rather than a translation. Output would be
core SPGN plus whatever E entries still match; byte-identity with Spirebird is not a goal.

## 10. Old tapes

- **Cairn-written `.spgn` tapes:** not read by the new mods, not migrated. The current Cairn Recorder and Playback
  stay as they are for them, frozen (their docs say so), until the user retires them.
- **Spirebird `.spgn` tapes (later goal):** an importer turns one into a `.cairn` file with no checkpoints, no raw
  inputs and only the capability flags its records support. The new playback would then fast-forward through it once
  and write the checkpoints it reached into the file (the same saves `GameSeekCache` keeps today), so a second seek is
  fast. That needs the new playback to drive the game from meaning-level records alone, which it must do anyway for any
  tape whose raw layer is from another game version.
- Tapes are the user's data: an import writes a new file and never changes the source.

## 11. Building it

### 11.1 What is new and what is ported

The current mods are about 33,000 lines of C# (`recorder/src`, `playback/src`). Much of that exists because of SPGN:
two reader copies, `RunCounters`' inference, `ChoiceIdSettle`, `CancelledActionIds`, `RunHistoryLookup`, journals,
finalizers and in-progress snapshots, the engine-backed seek (`SimSeek`, `EngineStates`, `CombatLoader*`, native
`cairn_sim`), the run-history inference of tapes that start mid-run. None of it is needed with checkpoints and
recorded counters. What carries over, rewritten against the new reader:

- **Recorder:** the Harmony capture points (`Patches.cs`, `SidePatches.cs`, `ConsolePatches.cs`), game facts
  (`GameFacts.cs`), mod inventory, declared config and mod state (`ModBuilds`, `ModStateCapture`, `ModSaveWalker`,
  `ModChoices`, `ModNetMessages`), decision timing and attention (`FocusWatch`, `SideData`). New: the writer (3.1),
  checkpoints and counters (5.3, 5.4), the raw input layer's twelve capture points (6).
- **Playback:** the game-side load path (`SavedRun`, `RunSetup`, `LoadGuard`, `ResumeReload`), checksum and state
  checks (`ChecksumCheck`, `StateCheck`, `CombatDump`), screen driving for tapes without a usable raw layer
  (`UiDriver`, `ScreenAnswer`, `RewardScreen`, `RoomScreens`, `ReplayChoices`), the overlay and tape browser, co-op
  replay, mod replay (`ModStateReplay`, `ModChoiceReplay`, `DeclaredConfigReplay`), console replay, step back.
  New: seek by checkpoint as the only seek (GAME-SEEK.md (c) with the saves in the tape), feeding raw inputs
  (net actions enqueued without synchronizing, choices through `ReceiveReplayChoice`, messages through the local
  methods of section 6).
- **Tools:** one `cairn-tool` (info, dump, verify, later import and export) on the shared reader, replacing
  `tape-convert` and `spgn-info`/`spgn-dump`.
- **Spec:** a new spec for `.cairn` (container, registry, CBOR profile, vectors with a CDDL schema), written from this
  doc and SPGN's core text where it still applies (CBOR profile, records, boundaries, checksums).

Neither mod needs native code or the engine: seek is by the game's own saves. That removes the Workshop blocker that
GAME-SEEK.md started from.

### 11.2 Where: a new repository or this one

A new repository fits the decisions:

- The new mods share no code at runtime with the old ones, and the old ones stay frozen for old tapes.
- The engine subtree (`engine/`, Rust) is not needed by either new mod. It stays where it is for analytics and the
  Spire Mentor fork.
- The old spec, vectors and SPGN tooling would be noise beside the new ones.
- New mod IDs and Workshop items are needed anyway (a different format is a different product for anyone holding
  tapes).

Costs: the test environments (`sts2-envs`, its builds, tapes sync and the solomon CI) and this repo's working rules
(`CLAUDE.md`, `tools/check-touched.ps1`, `.githooks`) point here and would need an equivalent; ported code loses its
`git blame` (the commit message of each port can name the source commit).

Suggested layout: `format/` (spec, registry, vectors, schema), `src/Cairn.Tape/` (the shared reader and writer,
compiled as source into each mod), `recorder/`, `playback/`, `tools/cairn-tool/`, `docs/`. Mod IDs and names are the
user's call (for example "Cairn Recorder 2"; the file format is Cairn either way).

### 11.3 Order inside the wholesale build

One build, in dependency order, each step with its own tests:

1. Format spec, registry and `Cairn.Tape` (writer, reader, index, crash recovery) with vectors and fuzzed torn files.
2. Recorder: header, meaning-level records, checkpoints and counters, writer on a background thread.
3. Playback: open, index, seek by checkpoint, replay by meaning-level records with checks; this already beats the
   current Playback's cold seek.
4. Raw input layer in both (capture, then feeding), checked against the meaning layer on the same tapes.
5. Co-op, mods, console, step back, overlay polish; then `cairn-tool`. Exporter and Spirebird import afterwards.

## 12. Test environment and migration measures

The new world needs what `sts2-envs` gives the old one: sandboxed game installs per game build, headless runs, test
tiers (T0 fast checks per folder, replay sweeps, CI on solomon), tapes synced to CI. Suggested: keep `sts2-envs` as the
shared host (its game builds, env template and sandboxing are not SPGN-specific; a second copy of the builds would be
tens of GB), add the new world's envs, tests and CI lane under their own names there, and freeze the old lanes as the
baseline. A separate env repository is the alternative if the two worlds' tooling diverges too far.

### 12.1 Three measures, old against new, kept from the first build on

A table regenerated by one command and kept in the new repository (`docs/MIGRATION-MEASURES.md`), with the old
world's numbers as fixed baselines:

| Measure | Old baseline | New |
|---|---|---|
| Tape size | each scenario's `.spgn` (lean, and with dumps where one exists) | its `.cairn` (q5 live and q11 repacked) |
| Seek to a room | old Playback on the same run: fast-forward from the start (cold), kept game save (warm, `--cairn-game-seek`), simulator seek where it works; floors 19, 30, 46 and the last room | new Playback, checkpoint seek, from a cold start |
| Replay coverage | per scenario: steps and checksums the old Playback replays clean (today's sweeps and `regression/manifest.json`) | the same counts on the scenario's `.cairn` |

Coverage is the gate: the new world replaces the old only when every scenario the old one replayed clean replays clean
in the new one, and each scenario it did not is listed with why.

### 12.2 Scenarios and re-recording them

Every scenario we have a tape for is to be covered: the Cairn Recorder tapes in `cairn-tapes/recorder` (57), the
Spirebird corpus (70), `sts2-envs` played, smoke, synthetic and regression tapes, co-op pairs, mods, console and
branched tapes. The first task is an inventory: one list of scenarios, each with its source tape, game build, mods,
mode and what it exercises.

To get each one as a `.cairn` without playing it again by hand, an env runs **both worlds at once**: the old Cairn
Playback replays the old tape, and the new Recorder, loaded beside it, records the run it drives. The result is the same
run as a `.cairn`, made by the real game, and it is checked twice: the old Playback's checksums during the recording,
and the new Playback's replay of the new file. This needs the new Recorder to record during a replay (the old one does,
with `record_unsaved_runs`) and the old mods' builds kept runnable locally (built from `cairn-old-spgn` at a fixed
commit into the env's mods). Scenarios the old Playback cannot replay clean are played again by hand or by a scripted
run, and listed. Spirebird tapes go the same way, which makes their later import (section 10) a fallback rather than
a need.

## 13. Open questions for the user

1. The new repository's visibility and local folder (sections 11.2 and the move).
2. The new mods' IDs and names, and whether the old Cairn Recorder stays on the Workshop alongside (it is not
   published yet, so it could simply be replaced).
3. Whether the new playback should keep step back inside a fight (today it needs the engine or an in-game re-feed of
   the room; GAME-SEEK.md "What remains") in its first version or later.
4. `sts2-envs` as the shared host for both worlds, or a separate env repository (section 12).
