# SPGN core format 0.2

Status: **draft**, describing the format as Spirebird's recorder (`spirebird-recorder` 0.8.0, shipped in Spirebird
Stats 1.1.0 and 1.3.0) writes it. This document is ours, not Spirebird's. Spirebird publishes no specification and no source,
so everything here was learned from tapes, from notes taken while reading a decompile of Spirebird Stats, and from two
independent implementations (Cairn Recorder and Cairn Playback) that read and write the format.

The key words MUST, MUST NOT, REQUIRED, SHOULD, SHOULD NOT, RECOMMENDED, MAY and OPTIONAL are to be read as described
in [RFC 2119](https://www.rfc-editor.org/rfc/rfc2119) and [RFC 8174](https://www.rfc-editor.org/rfc/rfc8174) when, and
only when, they appear in all capitals.

Extensions are in [`extensions/`](extensions/). Machine-readable schemas are in [`../schema/`](../schema/).

## 0. Evidence labels

Spirebird's recorder is not ours, so every fact about it carries one of these labels:

| Label | Meaning |
|---|---|
| **[tape]** | Confirmed on tapes Spirebird wrote. Cairn Recorder's encoder reproduces four Spirebird tapes **byte for byte** (4,878 records, header, container and CRC), and Cairn Playback decodes every action and choice payload on three of them. This is the strongest evidence. |
| **[decompile]** | From notes taken on 2026-11-14 while reading a decompile of Spirebird Stats 1.1.0 (class and method names such as `SpgnFinalizer.Build`), re-checked on 2026-11-29 against Stats 1.3.0 by diffing the two decompiles. It says what the code does, not what its author intends. |

**Spirebird Stats 1.3.0** still ships recorder `0.8.0`. Every CBOR write and every format constant in its
`Spirebird.Recorder` is the same as in 1.1.0, so there are no record or field changes. It differs in three
behaviours, each noted where it applies: a reset-policy entry in header key 3 (4.0.1), a longer list of audited game
builds (4.4), and treasure relics recorded for every pick round (6.6). **[decompile]**
| **[inferred]** | Reasoned from the above or from the game, not confirmed. Treat as a guess. |

Normative statements (MUST, SHOULD) are requirements this document proposes for every producer and reader. Where
Spirebird's tapes are known not to meet one, the text says so.

## 1. Overview

A tape is a recording of one Slay the Spire 2 run. It holds the seed and starting parameters, every player input
(game actions, choice results, out-of-combat decisions) and periodic ground truth (RNG counters, state anchors,
optional checksums and combat-state dumps), so a replayer can re-run the game and detect divergence. **[decompile]**

The file is a small binary container around CBOR ([RFC 8949](https://www.rfc-editor.org/rfc/rfc8949)) data: a CBOR
header map and a CBOR array of records.

## 2. Container

All multi-byte container integers are **little-endian** unsigned. (CBOR's own integers inside the header and body are
big-endian, as RFC 8949 requires.) **[tape]**

| Offset | Size | Field | Value |
|---|---|---|---|
| 0 | 4 | magic | ASCII `SPGN` (`53 50 47 4E`) |
| 4 | 1 | format major | `0` |
| 5 | 1 | format minor | `2` |
| 6 | 4 | header length *H* | u32 LE |
| 10 | *H* | header | exactly one CBOR data item, a map (section 4) |
| 10+*H* | 1 | body profile | `V` (`0x56`): CBOR body |
| 11+*H* | 4 | body length *B* | u32 LE |
| 15+*H* | *B* | body | one CBOR array head with *N* items, then the *N* records (section 5) |
| 15+*H*+*B* | 4 | CRC | u32 LE, CRC-32C of every preceding byte (offset 0 to 15+*H*+*B*−1) |

The file ends after the CRC. Total size is 19+*H*+*B* bytes. **[tape]**

- A writer MUST write the body array with a **definite** length *N* equal to the number of records. **[tape]**
- A reader MUST reject a file whose magic is not `SPGN` or whose format major it does not support (section 10).
- A reader MUST reject a body profile other than `V`. Spirebird's self-check also accepts `C`, which it never writes
  and whose meaning is unknown. **[decompile]**
- A reader SHOULD check the CRC, and MUST report a mismatch. It MAY still decode a tape with a bad CRC (for example to
  show what is there), but MUST NOT treat it as intact.
- The header length *H* and body length *B* are authoritative. A reader SHOULD report a header item that does not end
  exactly at 10+*H*, or records that do not end exactly at the body's end.

### 2.1 CRC-32C

The checksum is CRC-32C (Castagnoli): reflected polynomial `0x82F63B78`, initial value `0xFFFFFFFF`, final XOR
`0xFFFFFFFF`. The check value of ASCII `123456789` is `0xE3069283`. **[tape]** (checked on every real tape.)

CRC-32C is also used for the deck checksum (section 8.1).

## 3. CBOR profile

What both known producers write, and what readers MUST accept: **[tape]**

- Definite-length items with the shortest-form head for every integer and length (RFC 8949 "preferred
  serialization"). Writers SHOULD keep to this; readers MUST NOT require it.
- Value types used: unsigned and negative integers, text strings (UTF-8), byte strings, arrays, maps, `true`, `false`.
  `null` is not written; an absent value is an absent key. No floats and no tags appear on any tape.
- Maps in the header and records have **integer keys**, except where a map is keyed by data (player net IDs, RNG
  stream numbers), which are integers too.
- **Map key order is the writer's insertion order, not sorted.** For example, Spirebird writes aux records with keys
  in the order `0,1,2,3,4,6,5`. A reader MUST NOT depend on key order. A writer that wants byte-identical output with
  another producer MUST copy its order.
- A writer MUST NOT write duplicate keys in one map.

Readers MUST be able to skip any well-formed CBOR item, including indefinite-length items, floats, tags and simple
values, wherever they appear inside a record or the header (section 9).

## 4. Header

The header is a map with integer keys. **[tape]** for keys and value types; meanings as labelled.

| Key | Name | Type | Content |
|---|---|---|---|
| 1 | seed | text | Run seed, e.g. `"FNLLXR25XG54"`. |
| 2 | game version | text | The game's release version, e.g. `"v0.111.0"`. |
| 3 | mods | array of `[id, version]` | Every loaded mod, both text, from `ModManager.GetLoadedMods()`, **followed by producer metadata entries** (4.0.1). **[decompile]** |
| 4 | enum version | uint | Always `0`. Meaning **[inferred]**: a version for the enum numbering in the format. |
| 5 | run params | map | See 4.1. |
| 6 | recorder | `[name, version]` | The producer. Spirebird: `["spirebird-recorder", "0.8.0"]`. See 4.2. |
| 7 | claims | map | See 4.3. |
| 9 | integrity | map | See 4.4. |
| 100 | model ID hash | uint (32-bit) | The game's `ModelIdSerializationCache.Hash`, a fingerprint of the content-ID table. **[decompile]** |
| 101 | git commit | text | Game build commit, e.g. `"41cef1ea"`. |
| 102 | anchor model | uint | Always `0`. Meaning unknown. |
| 103 | vocabulary | text | `"net:" + game version`, e.g. `"net:v0.111.0"`. Names the ID vocabulary of the payloads **[inferred]**. |
| 104 | locked epochs | array of text | OPTIONAL. Present when non-empty. Of the run's merged unlock state, not each player's (4.5). **[decompile]** |
| 105 | unseen encounters | array of text | OPTIONAL. Present when non-empty. Merged, as key 104 (4.5). **[decompile]** |
| 106 | first-run profile | bool | OPTIONAL. Present only when `true`: the run is the profile's first run, the game's tutorial run (4.5). **[decompile]** |
| 107 | Autoslay | bool | OPTIONAL. Flags runs played with an autoplay mod. **[decompile]**; not seen on a tape. |

Key 8 is unused on every tape seen. Keys 1–7, 9 and 100–103 are always present on Spirebird tapes. **[tape]**

### 4.0.1 Producer metadata in the mods list (header key 3)

Header key 3 is not only the loaded mods. A producer can append entries of the same `[id, value]` shape that describe
the run, not a mod. Known entries:

| Id | Value | Producer | Written when |
|---|---|---|---|
| `spirebird-reset-policy` | `v1:<runId>:<allowed\|no_resets>:<clean\|loss>` | Spirebird Stats 1.3.0 (recorder 0.8.0) | Spirebird's run-reset policy feature is active for the run. `allowed`/`no_resets` says whether floor resets are allowed; `clean`/`loss` whether the policy was violated. From `RunResetPolicy.TapeTag`, appended after the loaded mods when the tape is finalized. **[decompile]** |

- These entries appear **only in header key 3**. Preamble key 4 is written at run start, straight from the loaded-mod
  list, and never holds them. **[decompile]**
- A reader MUST NOT treat every key-3 entry as a loaded mod. It SHOULD recognise known metadata ids, and SHOULD compare
  header key 3 with preamble key 4 when it needs the real mod list.
- The second element of a metadata entry is not a version; it is defined by the entry.
- A producer adding a metadata entry SHOULD give it an id that cannot be a mod id, for example one starting with its
  own producer name.

### 4.1 Run params (header key 5, preamble key 5)

| Key | Type | Content |
|---|---|---|
| 1 | array of text | Character model IDs in player-slot order, e.g. `["CHARACTER.IRONCLAD"]`. |
| 2 | uint | Ascension. |
| 3 | uint | The game's `GameMode` enum value **as numbered by the recording build**. The numbering changed between builds: v0.111 has `None, Standard, Daily, Custom` (custom = 3); v0.113 has `None, Standard, Daily, Dread, Blitz` and keeps custom apart. **[tape]** for v0.111 values; the enum lists are from the game. |
| 4 | array of text | Modifier model IDs, e.g. `"MODIFIER.SEALED_DECK"`. |
| 5 | bool | Daily run. |
| 6 | uint | Player count. |

**Gap: modifier settings.** Key 4 names each modifier, not its settings. A modifier can have saved properties: the
game's `[SavedProperty]` members, kept in the run save and in the run-history file as `modifiers[].props`. In v0.114.0
exactly one modifier has one: the custom-run "character cards" modifier (`CharacterCards`) names the character whose
cards it adds (`CharacterModel`), and the game throws if it is used without that value. A reader cannot set up such a
run from a core tape alone; the game's run-history file for the seed has the value. **[decompile]** of the game
v0.114.0 (`SavedProperties`, `ModifierModel.ToSerializable`, `CharacterCards`); **[tape]**: Cairn Playback refused a
custom-run tape with this modifier when the run-history file was missing. Cairn's extension E10 records the settings
(run params key 8).

### 4.2 Recorder (header key 6, preamble key 6)

`[name, version]`, both text. The name identifies the **producer**: the program that wrote the tape and whose
definitions apply to any number not defined in this core document (section 9.3).

Known names:

| Name | Producer |
|---|---|
| `spirebird-recorder` | Spirebird's recorder (in Spirebird Stats). Versions seen: `0.8.0`, in Stats 1.1.0 and 1.3.0. The recorder version does not identify the Stats build; the `spirebird_stats` entry in the mods list does. |
| `cairn-recorder` | Cairn Recorder. See [`extensions/cairn.md`](extensions/cairn.md). |
| `spgn-recorder` | Cairn Recorder's former name (tapes written before 2026-11-29). Same producer. |

A producer MUST write key 6 in the header and preamble. Names are compared exactly (case-sensitive, ordinal).

### 4.3 Claims (header key 7)

What the producer claims about the run's outcome, known only when the tape is finalized.

| Key | Type | Content |
|---|---|---|
| 1 | uint | Result: `0` victory, `1` defeat, `2` abandoned. Other values are not defined by the core. |
| 2 | uint | Floor reached (total floor). |
| 3 | uint | Score. |
| 4 | uint | Act index. |

### 4.4 Integrity (header key 9)

| Key | Type | Content |
|---|---|---|
| 1 | uint | Sessions: the number of session records (kind 4) + 1. **[tape]**: equals the count on every tape seen. |
| 2 | uint | Rollbacks: resumes that went back in time. **Spirebird writes 0 on every tape**, including tapes with rollbacks; **[inferred]** from the decompile, its scan stops at the preamble (see the open questions). |
| 3 | uint | Discarded decisions: inputs undone by a reload. Spirebird always writes 0. **[tape]** |
| 4 | bool | Multiplayer: any non-single-player net service or more than one player. **[decompile]** |
| 5 | uint | Faults: the number of fault records (kind 6). |
| 6 | bool | Incomplete: the tape is known to miss part of the run (fault, truncated journal, resumed without a journal). |
| 7 | bool | Unaudited game version: the build is not in the producer's own list of checked builds. Each producer has its own list, so two producers can disagree on the same build. Spirebird's list is below. |

**Spirebird's audited list.** The flag is `true` when no list entry is a **substring** of the game version
(`version.Contains(entry)`), so `v0.113.1` would also match, say, `v0.113.10`. **[decompile]**

| Spirebird Stats | Recorder | Entries |
|---|---|---|
| 1.1.0 | 0.8.0 | `1.08`, `1.0.8`, `v1.08`, `v0.108.0`, `0.108.0`, `0.109.1`, `v0.109.1`, `0.110.1`, `v0.110.1` |
| 1.3.0 | 0.8.0 | the 1.1.0 entries, plus `0.113.0`, `v0.113.0`, `0.113.1`, `v0.113.1` |

The list changed without a recorder version change, so a reader that needs to know which list a tape was flagged with
MUST take the Stats version from the `spirebird_stats` entry in the mods list (header key 3 or preamble key 4), not
from header key 6.

### 4.5 Unlock state (header keys 104–106, preamble keys 12–14)

These keys describe the **run's merged unlock state**, the game's `RunState.UnlockState`: key 104 lists every epoch not
in it, key 105 every encounter not in it, key 106 says its number of runs is 0. Both Spirebird and Cairn read it this
way. **[decompile]**

**The gap.** The game does not offer cards from the merged state. Each player has their own `Player.UnlockState`,
filled from that player's own profile through the run lobby and kept in the run save. Card offers (card rewards,
shops, Neow bundles such as Scroll Boxes) use the owning player's state. `RunState.UnlockState` is the union of every
player's: the union of epochs and seen encounters, and the highest number of runs. (From the v0.114.0 game's own
code, not Spirebird's: `StartRunLobby.GeneratePlayers`, `Player.CreateForNewRun`, `ScrollBoxes.GenerateRandomBundles`,
`new UnlockState(IEnumerable<UnlockState>)`.)

- **Single player:** the union of one player is that player's state, so keys 104–106 are enough to recreate it
  (with all epochs and encounters of the recording build, a reader can take the complement). The number of runs is
  known only as zero or not zero.
- **Co-op:** keys 104–106 cannot recreate any one player's state. A replayer has to guess: the union for every player,
  or the replaying profile's unlocks. Either guess can change card offers wherever two players' unlocks differ. The
  effect is most visible for character pools filtered by epochs, such as the Fool's, which drops its Fool2/5/7 epoch
  cards for a player who has not revealed them. A different pool size changes which card a random pick lands on.
  Seen in the game on 2026-11-30: a 3-player tape replayed with other unlocks gave the Fool a Scroll Boxes bundle with
  Ki Whip where the recorded run had Ki Hop, and diverged from there.
- **Neither producer** of core tapes records per-player unlocks. Spirebird tapes cannot carry them. Cairn writes them as
  an extension ([`extensions/cairn.md`](extensions/cairn.md), E9).

A replayer of a tape without per-player unlocks SHOULD say which unlocks it assumed and that card offers can differ.

**The first run.** A run whose unlock state has number of runs 0 is the profile's **first run**, the game's tutorial
run. It is a standard run: the game has no tutorial mode, seed or game-mode value, and no screen is skipped or added.
What makes it different is rules keyed on the number of runs (from the v0.114.0 game's code):

- in a standard, non-custom game, Act 1's normal fights, events and elites come in a fixed order
  (`Overgrowth.ApplyActDiscoveryOrderModifications`);
- the first two unknown (`?`) rooms are events and the third a fight (`UnknownMapPointOdds.Roll`);
- an Ironclad player with 0 runs and no revealed epochs gets fixed card, potion and relic rewards from the first
  normal fights, the first two elites and the first boss (`RewardsSet.TryGenerateTutorialRewards`);
- in single player, the first chest holds Gorget (`TreasureRoomRelicSynchronizer.TryGetRelicForTutorial`).

Some rules read the run's merged state and some a player's own, so in co-op they can apply to one player and not
another. The number of runs counts finished runs (wins plus losses), so the rules last through a Save & Quit and end
only when the run ends. Turning off the game's tutorial popups, or resetting them, does not change these rules.

A replayer MUST give each player the recorded number of runs: E9 where present, otherwise 0 when key 106 is set. A
simulator that does not model these rules MUST NOT simulate a first-run tape. The tutorial popups are profile
interface, not run state or decisions; a tape does not record them, and a replayer SHOULD keep them from waiting for
input. **[decompile]**

## 5. Records

The body array holds the records in the order they were written. Each record is **one CBOR map** with integer keys:

- Key `0` is the record **kind** (uint).
- Key `1` is the record's **anchor** (uint), except in the preamble (kind 0), where key 1 is the seed (section 5.2).
- The other keys belong to the kind.

**Records carry no length prefix and no type-length framing of their own.** A record is exactly one self-delimiting
CBOR data item, so its extent is found by parsing it. A reader that does not know a kind finds where the record ends by
skipping one well-formed CBOR item with a generic CBOR parser; no schema is needed (section 9.1). **[tape]**

### 5.1 Anchors

An anchor is a counter the producer increments for each record it writes, starting at 1 after the preamble. **[tape]**

- A **checksum record (kind 7) reuses the anchor of the record before it**: it describes the state after that record.
  On a Spirebird tape every checksum repeats the previous anchor. **[tape]**
- A **session record (kind 4) restarts the count**: its own anchor is `1`, and the records after it continue from 2.
  **[tape]** (2 resets on FNLLXR25XG54, and no other decrease.)
- Anchors are therefore **not unique** on a tape. A reader MUST NOT use an anchor alone as a record ID. To refer to a
  record, use its index in the body array, or an anchor together with the kind and the session it falls in.

### 5.2 Kind registry

| Kind | Name | Section | Written by Spirebird |
|---|---|---|---|
| 0 | Preamble | 6.1 | yes, first record |
| 1 | Action | 6.3 | yes |
| 2 | Choice | 6.4 | yes |
| 3 | Boundary | 7 | yes |
| 4 | Session | 6.5 | yes, on resume |
| 5 | Aux | 6.6 | yes |
| 6 | Fault | 6.7 | when the recorder faults |
| 7 | Checksum | 6.8 | yes |
| 8 | RewardClaim | 6.9 | yes |
| 9 | ShopBuy | 6.10 | yes |
| 10 | RestOption | 6.11 | yes |
| 11 | NetIdTable | 6.2 | yes, second record |
| 12 | PlayResolved | 6.12 | when a card is auto-played |
| 13 and up | not defined by the core | | |

Kinds 13 to 17 are used by Cairn Recorder ([`extensions/cairn.md`](extensions/cairn.md)): 13 NetMessage (E1),
14 ModState and 16 ModChoice (E13), 15 ConsoleCommand (E14), 17 ConsoleResult (E14 part B). They are meaningful only on tapes whose producer is Cairn
(section 9.3).

Order: the preamble MUST be the first record. Spirebird writes the net-ID table second and the run-start boundary
third. **[tape]**

## 6. Record kinds

Keys marked *opt* are OPTIONAL: absent when there is no value. Unmarked keys are always present on Spirebird tapes.
Key layouts are **[tape]** unless labelled; meanings are from the decompile notes and from what the values line up
with in the game.

**Net IDs.** Player identifiers (`owner`, player-keyed maps) are the game's player **net IDs**, 64-bit unsigned. In
single-player runs the local player's net ID is `1` **[tape]**. In online co-op they can be platform account IDs (for example
Steam IDs), so tapes can identify players. **[inferred]** for the co-op case.

**Payloads.** Action, choice (and Cairn kind-13) payloads are byte strings holding **the game's own network
serialization** (`PacketWriter`: bit-packed, least-significant bit first, no alignment between fields). Their layout is
defined by the game build, not by this spec, and changes between builds. Model IDs inside payloads are written as a
category net ID and an entry net ID, which MUST be resolved against the tape's own net-ID table (6.2), not the running
game's. Type IDs shift between builds; type **names** are stable, and readers SHOULD map by name. **[tape]**

### 6.1 Preamble (kind 0)

Written once when recording starts. It repeats most header facts, so a journal can be finalized into a tape without
the game.

| Key | Type | Content |
|---|---|---|
| 1 | text | Seed (**not** an anchor). |
| 2 | text | Game version. |
| 3 | text | Git commit. |
| 4 | array | Mods, as header key 3. |
| 5 | map | Run params (4.1). |
| 6 | `[name, version]` | Recorder (4.2). |
| 7 | uint | Model ID hash. |
| 8 | uint | Start time, Unix seconds. |
| 9 | bool | Resumed: recording started on a resumed run. |
| 10 | bool | Multiplayer. |
| 11 | bool | Unaudited game version. |
| 12 | array of text | *opt* Locked epochs, as header key 104 (4.5). **[decompile]** |
| 13 | array of text | *opt* Unseen encounters. **[decompile]** |
| 14 | bool | *opt* First-run profile, as header key 106 (4.5). **[decompile]** |

### 6.2 NetIdTable (kind 11)

| Key | Type | Content |
|---|---|---|
| 2 | text | The game's net-ID vocabulary as text (below). |

The text is line-based (`\n`, a trailing `\r` is tolerated). **[tape]**

- Lines starting with `#` carry space-separated `key=value` pairs: `game_version`, `hash` (`0x`-prefixed hex),
  `entry_id_bits`, `category_id_bits`, `epoch_id_bits`.
- A line `CATEGORIES`, `ENTRIES` or `EPOCHS` starts that section.
- Other lines are `<id> : <name>`. IDs in each section are dense, from 0.
- There is no property-name section, so payloads that reference saved card properties cannot be resolved from the
  tape alone. **[tape]**

### 6.3 Action (kind 1)

A game action as it starts executing. **[decompile]** hooked on the game's `ActionExecutor.BeforeActionExecuted`.

| Key | Type | Content |
|---|---|---|
| 2 | uint | Net action type ID in the recording build. Prefer key 5. |
| 3 | uint | Owner net ID. |
| 4 | bytes | Payload: `action.ToNetAction()` serialized with `PacketWriter`. |
| 5 | text | Net action type name, e.g. `NetPlayCardAction`. |

Game actions with no network form are recorded as aux `hook_action` instead (6.6).

### 6.4 Choice (kind 2)

A player choice result.

| Key | Type | Content |
|---|---|---|
| 2 | uint | Choice ID. |
| 3 | uint | Owner net ID. |
| 4 | bytes | Payload: the game's `NetPlayerChoiceResult`, serialized with `PacketWriter`. |
| 5 | uint | The game's `PlayerChoiceType` value. |
| 6 | text | *opt* Event page key, for choices inside events. |

### 6.5 Session (kind 4)

Marks a resumed play session after save and quit.

| Key | Type | Content |
|---|---|---|
| 1 | uint | Anchor, always `1` (5.1). |
| 2 | uint | Unix time of the resume, in seconds (not an index). **[tape]** |
| 3 | map | Run RNG counters (8.2). |
| 4 | map | Player RNG counters (8.2). |

**Resume semantics** (**[inferred]** from the game's save points, consistent with every resume on the test tapes):
the game saves on room entry and resumes a saved run from that save. So:

- the records between the **last room-entry boundary before a session record** and that session record describe play
  the reload undid; a replayer MUST NOT replay them;
- the run-start, room-enter (and, in combat, combat-start) boundaries right after a session record are the game's
  reload echoing those events, not new rooms.

### 6.6 Aux (kind 5)

Out-of-combat decisions and events the action stream misses. The aux type in key 2 selects the meaning of the other
keys.

| Key | Type | Content |
|---|---|---|
| 2 | text | Aux type (below). |
| 3 | uint | Owner net ID. |
| 4 | any | *opt* Data (usually text). |
| 5 | int | *opt* Index. |
| 6 | any | *opt* Data 2 (usually text). |
| 7 | int | *opt* Gold. |

Spirebird writes the keys in the order 0, 1, 2, 3, 4, 6, 5, 7, leaving out absent ones. Aux types seen on Spirebird
tapes: **[tape]**

| Type | Keys seen | Meaning |
|---|---|---|
| `event_option` | 4 event ID, 5 option index, 6 page | An event option chosen by the local player. |
| `rest_option` | 4 option ID | A rest-site option. |
| `treasure_relic` | 4 relic ID (empty if none), 6 pick result type | A treasure-room relic, one record per pick result. On builds where a chest has several pick rounds (`RelicsAwarded(results, isFinalRound)`, for example v0.114 Blitz), Stats 1.3.0 ignores `isFinalRound` and records every round, so a room can hold more than one set of `treasure_relic` records. Same layout. **[decompile]** |
| `card_select` | 4, 5, 6 | A card selection screen result. |
| `shop_purchase` | 6 entry kind (`card`, `relic`, `potion`, `card_removal`), 7 price | A purchase summary (ShopBuy has the details). |
| `reward_obtained` | 4, 6 | A relic or potion reward obtained. |
| `reward_skipped` | | A relic or potion reward skipped. **[decompile]** |
| `crystal_sphere_board` | 4 board, 5 divinations | The Crystal Sphere minigame board: items `Type[detail]@x,y+WxH` joined by `;`. |
| `crystal_sphere_click` | 4 `x,y`, 5 divinations left, 6 tool | A Crystal Sphere click. |
| `hook_action` | | A game action with no network form (not replayable from the payload). **[decompile]** |

A reader MUST ignore aux types it does not know.

### 6.7 Fault (kind 6)

| Key | Type | Content |
|---|---|---|
| 2 | text | The recorder's error message. |

After a fault the recorder stops recording that session and marks the tape incomplete (integrity 6). **[decompile]**

### 6.8 Checksum (kind 7)

The game's own `ChecksumTracker` value after an action. Shares the previous record's anchor (5.1).

| Key | Type | Content |
|---|---|---|
| 2 | uint | Checksum ID. |
| 3 | uint | Checksum value. |
| 4 | text | Context. |
| 5 | text | *opt* The full `NetFullCombatState`, base64. Spirebird writes it only while its own `dump_anchor_states` setting is on; that is the default, and it makes tapes a few MB per run. Spirebird's config calls the dump the emulator's ground truth: without it a divergence can be located by its checksum but not diffed. A tape without keys 5 and 6 is valid. **[decompile]** |
| 6 | text | *opt* The same state as readable text. |

### 6.9 RewardClaim (kind 8)

A reward claimed or skipped.

| Key | Type | Content |
|---|---|---|
| 2 | uint | Reward set index: the game's `Reward.RewardsSetIndex`, a fixed sort order per reward type (gold 1, potion 2, relic 3, special card 4, card 5, card removal 7). **[inferred]** from Cairn's reading of the game. |
| 3 | uint | Reward type: `1` card, `2` gold, `3` potion, `4` relic, `5` card removal, `6` special card. |
| 4 | text | *opt* Model ID. |
| 5 | bool | *opt* Upgraded. |
| 6 | bool | *opt* Skipped (present only when `true`). |
| 7 | uint | *opt* Gold amount. |
| 8 | array of uint | *opt* Deck indices (card removal). |

Order: a card reward's choice record comes before its claim. A skipped card reward's claim can come after the next
map vote. **[tape]**

### 6.10 ShopBuy (kind 9)

| Key | Type | Content |
|---|---|---|
| 2 | uint | Entry kind: `0` character card, `1` colorless card, `2` relic, `3` potion, `4` card removal. |
| 3 | int | Slot. |
| 4 | text | *opt* Model ID. |
| 5 | uint | Price. |
| 6 | bool | *opt* Upgraded. |
| 7 | array of uint | *opt* Deck indices (card removal). |

### 6.11 RestOption (kind 10)

| Key | Type | Content |
|---|---|---|
| 2 | text | Option ID: `HEAL`, `SMITH`, `DIG`, `LIFT`, `COOK`, `CLONE`, `KINDLE`, `HATCH`, `MEND`, or a later one. |
| 3 | array of uint | *opt* Deck indices. |
| 4 | bool | Success. |

A Smith records its card choice before the RestOption. **[tape]**

### 6.12 PlayResolved (kind 12)

Resolves a card that was auto-played (for example from a blocking choice) to its model.

| Key | Type | Content |
|---|---|---|
| 2 | int | Card index. |
| 3 | text | Model ID. |

## 7. Boundaries (kind 3)

Boundaries mark structural points of the run and carry most of the ground truth.

| Key | Type | Content |
|---|---|---|
| 2 | uint | Boundary type (7.1). |
| 3 | map | *opt* Run RNG counters (8.2). |
| 4 | map | *opt* Player RNG counters (8.2). |
| 5 | uint | Total floor. |
| 6 | uint | Act index. |
| 7 | text | Room class name, e.g. `CombatRoom`, `EventRoom`, `MerchantRoom`; empty at run start. |
| 8 | text | *opt* Data, e.g. the encounter ID at combat start. |
| 9 | map | *opt* State anchor of the local player (8.1): the player whose machine recorded the tape. See 7.2 for what Spirebird actually writes in co-op. |
| 10 | text | *opt* Event ID, on room entry into an event. |
| 11 | array of text | *opt* Rest-site option IDs, on room entry into a rest site. |

### 7.1 Boundary types

What Spirebird writes on each type **[tape]** (FNLLXR25XG54, 331 boundaries):

| Type | Name | RNG (3, 4) | State anchor (9) | Other |
|---|---|---|---|---|
| 0 | run start | yes | yes | also after each resume (echo) |
| 1 | room enter | yes | yes | 10 event ID or 11 rest options |
| 2 | room exit | no | yes | |
| 3 | act enter | yes | yes | |
| 4 | combat start | yes | yes | 8 encounter ID |
| 5 | combat end | yes | yes | |
| 6 | turn start | no | no | written for **both sides'** turns (223 turn starts against about 100 player turns on one tape) |
| 7 | run end | yes | yes, with relic IDs (8.1 key 7) | |

A reader MUST treat a boundary type it does not know as an unknown boundary: keep it or skip it, never fail.

### 7.2 Key 9 in co-op

Key 9 is defined as the **local** player's state anchor: the player whose machine recorded the tape, the same player
whose inputs, choices and reward claims the tape holds. A producer SHOULD write that.

Spirebird 0.8.0 (Stats 1.1.0 and 1.3.0) writes **`players[0]`**, which in co-op is always the host, whoever is
recording. **[decompile]**, **[co-op tapes]**: on a joiner's Spirebird tape from 2026-11-30 (seed GF3JAA623YPV), key 9
carries the host's gold, potions and deck checksum, while the same tape's reward claims are the joiner's. On a host's
tape, or in single-player, `players[0]` is the local player, so the two meanings agree.

The same tape is otherwise consistent with "local": aux key 3 (the owner) is the local player on `event_option`, and
the real owner on `rest_option` and `treasure_relic`. The one other place Spirebird writes `players[0]` is the owner
of aux `shop_purchase`, which names player 0 for every purchase, the joiner's included.

So a reader:

- MAY rely on key 9 being the local player's on a single-player tape, on a host's tape, and on any Cairn Recorder
  tape (`cairn-recorder` or `spgn-recorder` in header key 6).
- MUST NOT rely on key 9 being the local player's on a Spirebird co-op tape recorded by a joiner. Read it as the
  host's.
- When it needs every player's state, SHOULD use Cairn's per-player key 12 ([`extensions/cairn.md`](extensions/cairn.md)
  E3), which holds the host's and the joiner's anchors alike.

Asking Spirebird to write the local player here is open question 5.4.

## 8. State and RNG

### 8.1 State anchor

The state of one player at a boundary.

| Key | Type | Content |
|---|---|---|
| 1 | int | Current HP. |
| 2 | int | Max HP. |
| 3 | int | Gold. |
| 4 | uint (32-bit) | Deck checksum (below). |
| 5 | array of text | Potion model IDs. |
| 6 | uint | Relic count. |
| 7 | array of text | *opt* Relic model IDs, at run end only. |

**Deck checksum.** For each card in the player's deck, build the line `<card ID>:<upgrade level>:<enchantment ID>:<enchantment amount>`,
with `-` and `0` when the card has no enchantment, e.g. `CARD.BASH:1:-:0`. Sort the lines by ordinal (byte-wise)
string comparison, join them with `\n` (no trailing newline), encode as UTF-8 and take CRC-32C (2.1). **[tape]**:
recomputing it from the run-history deck reproduces the run-end value on Spirebird tapes.

### 8.2 RNG counters

- **Run RNG** (boundary key 3, session key 3): a map from the game's `RunRngType` value (uint) to that stream's
  counter (uint), as given by the game's `Rng.ToSerializable()`. Spirebird writes the keys in ascending order.
- **Player RNG** (boundary key 4, session key 4): a map from player net ID to a map from the game's `PlayerRngType`
  value to its counter.

The stream numbers are the game build's enum values **[decompile]**; whether they are stable across builds is
**[inferred]** (no renumbering seen so far). A player list can be read from the keys of the player RNG map; the
player order there matches the run params' character order on every co-op tape seen. **[inferred]**

## 9. Unknown data and extensibility

This section is normative for every reader. It is what lets different producers extend the format without breaking
each other's readers.

### 9.1 Unknown record kinds

There is no per-record length or type-length-value framing. Skipping works because every record is one
self-delimiting CBOR item:

- A reader MUST NOT fail on a record whose kind it does not know. It MUST skip it (parse past it as a generic CBOR
  item) or keep it as an opaque record, and MUST continue with the next record.
- A reader MUST NOT treat an unknown record as an input. A replayer SHOULD treat it as information only.
- A reader MUST still fail, or stop and report, if a record is not well-formed CBOR, because then the end of the
  record cannot be found. (The body length bounds the damage: the CRC comes right after it.)
- A record whose key 0 is missing or is not an unsigned integer is malformed. A reader SHOULD report it and skip it.

### 9.2 Unknown keys, values and aux types

- A reader MUST ignore header keys, record keys, map keys inside known structures (claims, integrity, run params,
  state anchors) and aux types it does not know.
- A reader MUST NOT fail on an enum value it does not know (result, boundary type, reward type, shop entry kind,
  choice type). It MUST treat the value as unknown, not as any value it does know.
- A known key holding an unexpected type SHOULD be treated as absent and reported.

### 9.3 Numbers are interpreted by producer

The format has no namespace for extensions. A kind, key or enum value that the core does not define means **what the
producer named in header key 6 defines it to mean, and nothing else**.

- A reader MUST read the producer from header key 6 **before** interpreting any record.
- A reader MUST NOT interpret a number outside the core with one producer's meaning on a tape from another producer.
  For example, kind 13 on a `spirebird-recorder` tape is an unknown kind, even though kind 13 means a network message
  on a `cairn-recorder` tape.
- If header key 6 is absent or names a producer the reader does not know, the reader MUST read the core format only.
- Producer names are matched exactly. A producer that renames itself SHOULD keep recognising its former names, and
  SHOULD document them (for example `spgn-recorder` is Cairn's former name).

This rule is a stopgap until producers agree on number allocation; see [`open-questions.md`](open-questions.md).

## 10. Versioning

- The format version is the two container bytes at offsets 4 and 5. Every known tape is **0.2**. **[tape]**
- A reader MUST reject a format major it does not support. It SHOULD accept any minor within a supported major, reading
  what it knows by the rules in section 9.
- What a minor or major bump means, and whether 0.1 tapes exist, is not known; see the open questions.
- The recorder version in header key 6 is the producer's own version, not the format's.
- Header keys 4 (enum version, always 0) and 102 (anchor model, always 0) look like versions for parts of the format,
  but nothing documents them. **[inferred]**

## 11. Files

File names and folders are not part of the format but help tools find tapes. **[decompile]**

- Spirebird writes live journals to `<profile>/spirebird/journals/<SEED>_<CHAR>_<GameMode>_<Asc>.sbjournal`
  (concatenated CBOR records, flushed per record) and finished tapes to
  `<profile>/spirebird/outbox/<SEED>_<yyyyMMddTHHmmssZ>_<victory|defeat|abandoned>.spgn`.
- A journal is the body records without the container. Finalizing builds the header from the preamble and the records,
  wraps them in the container and appends the CRC.

Other producers SHOULD write to their own folders, so two recorders installed together never overwrite or upload each
other's tapes.
