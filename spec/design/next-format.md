# A Cairn tape format without SPGN's constraints: design (2026-12-10)

Status: **design only, nothing built.** It answers `HANDOFF-next-format.md`. Building it changes `spec/`, `recorder/`
and `playback/` together, so the user decides first. Game version for every claim: v0.114.0. Working names: the format
is "Cairn tape", the file extension `.cairn`; both are open.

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
today, dumps included; one reader; `.spgn` still available to others through an exporter.

Non-goals: replacing SPGN for other producers; mid-combat seek points (the game has no combat save; GAME-SEEK.md (b));
decoding a chunk alone.

Constraints: C# only, using what the game's runtime already ships (`System.IO.Compression.Brotli.dll` and
`System.IO.Compression.Native.dll` are in the v0.114.0 Windows build; the game itself uses `GZipStream` from the same
native library); generic mod handling only; mod storage per Workshop rule R5.

## 3. Layout

All container integers little-endian. CRC is CRC-32C as in core 2.1.

```
file    = lead, { chunk }, [ trailer ]
lead    = "CRNT", u8 major, u8 minor, u16 flags                      (8 bytes)
chunk   = u32 length L, u8 kind, u8 cflags, u16 reserved,
          u32 first record number, L bytes payload, u32 CRC-32C       (CRC over kind..payload)
trailer = u64 offset of the index chunk, "CRNE", u32 CRC-32C of the 12 bytes before it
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
- **Optional repack on close**: rewrite the body as one q11 segment with the same chunk boundaries (1–4 s on a full
  run, off-thread). Never required: a file that is never repacked is valid.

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
  10 attention and offers (E17), 11 mod state (E13 B), 12 co-op seat logs. Readers test flags, not recorder versions.
- seed, game version, commit, build (platform, `main_assembly_hash`, E20), model-ID hash, vocabulary (`net:` + version).
- run params with custom-run flag (E8), modifier settings (E10), start time (E16), acts (E19).
- recorder `[name, version]`, unlock state (core 4.5, E9 per player), mod inventory with builds and Harmony summary
  (E13 A), declared mod config (E13 C), console settings (E14 A), branched-from reference (E11).
- result, claims and integrity counts move to the index (known only at close); a reader of an in-progress file counts
  them itself, as `spgn-info` does today.

## 5. Records

Each record is a CBOR map with integer keys, key 0 = kind, as today (core 5, CBOR profile of core 3 unchanged:
definite lengths, no floats, no tags, insertion order free). **Kind and key numbers are SPGN's, extensions
included**, so most records are byte-identical to their `.spgn` form and the exporter is a filter. Readers skip unknown
kinds and keys (core 9).

### 5.1 One registry

`spec/registry.md` (new) lists every kind and key once, with its type, the capability flag that promises it, and
where it came from (core section or E entry). New numbers are taken in the registry, not in an extension. The E
entries stay as history in `cairn.md` and keep describing `.spgn`.

### 5.2 New record kinds

| Kind | Name | Keys |
|---|---|---|
| 20 | Checkpoint | 1 point (0 recording start or resume, 1 map move / room entry, 2 fight end `pre_finished_room`); 2 floor; 3 save encoding (0 = the game's `SaveManager.ToJson` of `SerializableRun`, UTF-8); 4 save (bytes); 5 counters (5.3); 6 per-player combat leftovers (today's `cairn_player_combat`); 7 mod state (E13 part B's records, as bytes, keyed by mod); 8 the game's save schema version |
| 21 | ChoiceReserved | 1 owner net ID; 2 choice ID; 3 action ID of the action it was made in (absent outside combat); 4 action ID its resume took. A choice the game reserved and settled by itself (`CardSelectCmd.FromHand` with no more cards than must be picked), written at the next record. |
| 22 | RewardSetBegun | 1 owner net ID; 2 reward set ID (`RewardsSetSynchronizer.BeginRewardsSet`), empty sets included (rest-site heal). |

New keys on existing kinds: **40** raw input (6), **41** a checkpoint reference on a Boundary record (the record
number of the room's checkpoint, so `spgn`-level tools can find it).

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
- q5 vs q11: +13–15% on the whole tape for 30–50× less CPU. q5 live, optional q11 repack.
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

## 9. The `.spgn` exporter

`tape-convert export <file.cairn> <out.spgn>`, also a library call for Playback and the Recorder:

1. Decode all segments (and tail chunks), parse records.
2. Drop kinds 20–22 and keys 40–41. Turn checksum key 5 bytes back into base64 text; key 6 stays absent (valid).
3. Build the preamble (kind 0) and NetIdTable (kind 11) from the header map (same keys), and Session records' copies of
   resumed facts, as the Recorder writes them today.
4. Write the SPGN container: header map (core 4, extensions as today), body array with its count, CRC-32C. A file
   without a trailer exports with result 3 (E6).

Since numbers are shared, the output equals what today's Recorder writes for the same run, and the existing
byte-for-byte tests against Spirebird tapes carry over as exporter tests. Spirebird Stats and Spire Codex get `.spgn`
files as today; the Recorder could write `.cairn` only and export on demand or at run end.

## 10. Migration of existing tapes

- **Readers keep both.** The one reader library (below) opens `.spgn` and `.cairn`; Playback treats a `.spgn` as a
  `.cairn` with no checkpoints and no raw inputs (flags off), so cold seeks fast-forward as today.
- **Import** (`tape-convert import`): records copied as they are, header and preamble merged into the header map,
  base64 dumps turned into bytes (lossless; key 6 dropped, it is derivable). Flags set from what the tape holds
  (E4 present → action IDs, and so on).
- **Backfill checkpoints** after a clean replay: Playback's kept saves (`GameSeekCache`) are exactly these checkpoints,
  with their counters. A replay that ran clean can write them into the imported file (a new segment per insertion
  would break record order, so backfill rewrites the body once). Old tapes become seekable after one replay; new ones
  from the start.
- The original `.spgn` is never changed; tapes remain the user's data.

## 11. One reader

`shared/Tape/` (new top folder), compiled as source into both mods and `tape-convert`, replacing `recorder/src/Spgn`
and `playback/src/Spgn`, which are kept in sync by hand today. Source inclusion, not a shared DLL, so neither mod
depends on the other being installed.

## 12. Open questions for the user

1. Build it? A prototype touches `spec/` (registry, format text, vectors), `recorder/` (writer, capture patches) and
   `playback/` (reader, checkpoint seek, raw-input feeding): one branch, all three T0s.
2. Order of work, suggested: (a) checkpoints and counters as an SPGN extension first (kinds 20–22 inside today's
   container, uncompressed or gzip-wrapped): it gives cold seek with no format change; (b) the container and
   compression; (c) the raw input layer, which is the largest piece (twelve capture patches, a message table, and a
   replay path beside screen driving).
3. Names: format, magic and extension.
4. Whether the Recorder should keep writing `.spgn` beside `.cairn` until Spirebird Stats and Spire Codex read the new
   format, or export only on demand.
