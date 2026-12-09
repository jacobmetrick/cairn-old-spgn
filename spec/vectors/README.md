# Test vectors

Small synthetic tapes with their decoded JSON. Every value is a placeholder (except the platform and main assembly hash in `cairn-linux-build`, the game's own): the seed is `TESTSEED0001`, player net
IDs are `1` and `2`, times are around Unix `1800000000`, and action, choice and kind-13 payloads are a few made-up
bytes, **not** real game serializations (payload layouts belong to the game build, not to this spec). No real tape or
account ID is included.

Regenerate with `dotnet run --project tools/spgn-dump -- vectors vectors`. The output is deterministic.

## JSON mapping

The `.json` files are `spgn-dump dump` output:

- `container`: the framing fields (core.md section 2), with the stored CRC as hex and `crc_valid`.
- `header` and each entry of `records`: the CBOR maps, with each integer key written as its decimal text, in the
  order the keys appear in the file. Byte strings are `{"$bytes": "<hex>"}`. Integers, text, booleans and arrays map
  directly.

## Vectors

| File | Producer (key 6) | What it tests | A conforming reader MUST |
|---|---|---|---|
| `core-minimal.spgn` | `spgn-spec-vectors` (unknown producer, so core only) | Every common core kind: preamble, net-ID table, run start, room enter, combat start, turn start (no RNG, no state), an action followed by a checksum **sharing its anchor**, combat end, a card reward (choice, then claim), a gold claim, room exit (state, no RNG), an event room with `event_option` aux (keys in the order 2,3,4,6,5), a **session record whose anchor restarts at 1**, the reload echoes, run end with relic IDs. Result 2 (abandoned), sessions 2. | read 19 records, CRC valid; treat the records between the floor-2 room entry (anchor 12) and the session record as undone by the reload, and the run start and room enter after it as echoes. |
| `cairn-coop-inprogress.spgn` | `cairn-recorder` 0.1.0 | Cairn extensions: two players (net IDs 1 and 2), boundary key 12 on every anchored boundary, Action key 6, aux `action_resumed`, RewardClaim key 9 for both players, a kind-13 `RewardSelectedMessage` from player 2 **before** player 2's claim, reward type 7 (card upgrade, set index 8, deck index 3), ShopBuy key 8 and `shop_purchase` owned by player 2, run params key 7. Header: result **3** (in progress), integrity key **8** = 13. | find the resume point at the room-enter boundary with anchor 13 (the floor-2 merchant); not replay the ShopBuy and aux after it. |
| `unknown-extensions.spgn` | `example-recorder` 9.9.9 (unknown) | A tape using numbers no one has defined for that producer: header key 250, boundary key 40 (a nested map with a byte string), kind 200, **kind 13 from a non-Cairn producer**, result 3 and integrity key 8. | read all 7 records; keep the core records; skip kinds 200 and 13 as unknown; ignore header key 250, boundary key 40 and integrity key 8; report the result as unknown (not victory, defeat, abandoned or in progress). |
| `cairn-custom-branch.spgn` | `cairn-recorder` 0.2.0 | Cairn 0.2.0 extensions, single player: a custom run (run params key 7 `true`) with modifiers `SEALED_DECK` and `CHARACTER_CARDS`, run params key **8** = `[null, {5: {"CharacterModel": "CHARACTER.REGENT"}}]` in preamble and header (E10); the player's own unlocks in preamble key 20 and header key 120 (E9); a branch (E11): preamble key 21 and header key 121 say records 0–8 were copied from a replayed tape, then the player's own records go on at anchor 9 with no boundary or session record in between. Result 2 (abandoned). | read 12 records, CRC valid; give `MODIFIER.CHARACTER_CARDS` the character `CHARACTER.REGENT` and `MODIFIER.SEALED_DECK` no settings; read the tape as one run (nothing discarded at the branch point). |
| `cairn-timing.spgn` | `cairn-recorder` 0.3.0 | Decision timing (E12), single player: keys 23 and 24 and the game speed (key 28, `Normal`) on the preamble; key 23 on every record; a card play with think time 4200 ms (key 22); a second play with think time 350 ms and input lag 720 ms (key 27); an end of turn whose 38.1 s gap holds 30 s paused (key 25) and 5 s unfocused (key 26), think time 2500 ms; then a save and quit and a session record that starts a second segment one hour later (key 24) with fast mode (key 28, `Fast`). Result 2 (abandoned), sessions 2. | read 15 records, CRC valid; give record 6 the time 7057 ms in segment 0 and record 8 the time 8127 ms with its input at 7407 ms; put records 11–14 in segment 1, starting at Unix ms 1800003600000, record 14 at 12035 ms; report fast mode `Normal` for segment 0 and `Fast` for segment 1. |
| `cairn-console.spgn` | `cairn-recorder` 0.4.0 | Dev console commands (E14), single player: preamble key 32 = {1: false, 2: false}; in a floor-1 event room four kind-15 records: `gold 99` (keys 6 and 7 true), `unlock all` (6 false, 7 true), `log Generic Debug` (both false), `gld 5` (neither key: no such command); the room exit has 99 more gold. Header key 132 = {1: false, 2: true, 3: 4, 4: 1}. Result 2 (abandoned). | read 9 records, CRC valid; find exactly one command to run (record 4, `gold 99`, player 1) and not run records 5–7; label the tape as having used the console. |
| `cairn-console-result.spgn` | `cairn-recorder` 0.5.9 | Console command results (E14 part B), single player: in a floor-1 event room `card SURVIVOR` (kind 17 {5: exception type}: it threw), `card THE_HUNT+` (kind 17 {2: false}: refused), `fight SLIMES_WEAK` with the room exit before its result {2: true, 4: 12345678901234567890}, then the floor-2 room entry and `energy 3` (kind 17 {2: true}). Header key 132 = {1: false, 2: true, 3: 4, 4: 4}. Result 2 (abandoned). | read 14 records, CRC valid; pair each kind-17 record with the kind-15 record before it; read the fight's seed as 12345678901234567890 (unsigned, above 2^63); take the first two commands as refused in the recording and the other two as run. |
| `cairn-mod-netmessage.spgn` | `cairn-recorder` 0.4.2 | A mod's own network messages (E1 keys 7 and 8), two players, recorded on player 1's machine; header and preamble key 4 list `ExampleMod` 1.0.0. All kind-13 records are from player 2: record 3 `ExampleConfigMessage` with key 7 `ExampleMod` and key 8 (handled before the run started), right after the run-start boundary; in a floor-1 event room record 5 `OptionIndexChosenMessage` (the game's, no key 7), record 6 `ExampleConfigMessage` (key 7 `ExampleMod`), record 7 `OrphanMessage` (key 7 `""`, no loaded mod owned it). Result 2 (abandoned). | read 9 records, CRC valid; read records 3, 6 and 7 as mod messages (owner `ExampleMod`, `ExampleMod`, unknown) and record 5 as the game's; read only record 3 as handled before the run. |
| `cairn-attention.spgn` | `cairn-recorder` 0.5.1 | Attention and offers (E17), two players recorded on player 1's machine. Record 6 (a card play) key 33: the discard pile open (screen 6, pile 3) for 2000 ms starting 3000 ms before it, a 500 ms hover of entry 0 (`BASH`), player 2's (slot 1) ThumbUp emote (7) at 120, -450. Record 7 (combat end) key 33: player 2's end-turn ping; key 34: a rewards screen (`[2, 17]` gold, `[1]` card reward) and a card reward of entry 2 (`STRIKE_IRONCLAD`), `[0, 1]` (`BASH` upgraded once) and `"MOD_CARD"` (text: not in the table). Record 8 (the pick) key 33: player 2's deck view (screen 5) for 5200 ms. Result 2 (abandoned). | read 10 records, CRC valid; read the same records with the keys ignored as without them (nothing is an input); a reader that knows E17 reads 3, 1 and 1 attention entries on records 6, 7 and 8, and the offered cards as `STRIKE_IRONCLAD`, `BASH`+1, `MOD_CARD`. |
| `cairn-linux-build.spgn` | `cairn-recorder` 0.5.8 | The game's build (E20), single player: preamble key **36** and header key **122** = {1: `"Linux"`, 2: −18123171}, the native Linux build of v0.114.0 (whose `main_assembly_hash` differs from the Windows build's, −1918903744; the hash and platform are the game's real values, everything else is a placeholder). Keys 2 (`v0.114.0`) and 101 are as on every other vector. Run start, a floor-1 event room entered and left. Result 2 (abandoned). | read 5 records, CRC valid; treat the tape as from game v0.114.0, the same version as a Windows tape of v0.114.0, and neither refuse it, warn about it nor fall back because of key 122. |
| `bad-crc.spgn` | as `core-minimal` | `core-minimal.spgn` with the last byte (inside the CRC) flipped. | report the CRC mismatch; not treat the tape as intact. |

Deck checksum: every state anchor in these vectors uses the deck
`CARD.STRIKE_IRONCLAD:0:-:0`, `CARD.STRIKE_IRONCLAD:0:-:0`, `CARD.DEFEND_IRONCLAD:0:-:0`, `CARD.BASH:1:-:0`.
Sorted and joined with `\n`, its CRC-32C is **166145081** (`0x09e72c39`), the value in state-anchor key 4.

CRC-32C check value: ASCII `123456789` → `0xE3069283`.

## Cross-checked

On 2026-11-29 the four vectors were read with Cairn Playback's reader (`spgn-replay` branch
`claude/v0114-codex-v9-826ae1`, `src/Spgn`, run from a copy outside that repo):

- `core-minimal`: producer Unknown, result Abandoned, 19 records, CRC valid; its replay script marks 1 record
  discarded and 2 resume echoes.
- `cairn-coop-inprogress`: producer Ours, result InProgress, resume anchor 13, owners 1 and 2 on the claims and the
  purchase, 2 player states on each anchored boundary, kind 13 read as a NetMessage from 2; script marks 2 records
  (after the resume point) discarded.
- `unknown-extensions`: producer Unknown, result null (value 3), kinds 200 and 13 kept as unknown records.
- `bad-crc`: CRC invalid, otherwise as `core-minimal`.

On 2026-12-02 `cairn-custom-branch` was read with Cairn Playback 0.9.14 (`cairn-playback` branch
`claude/modifier-props`, `ModifierPropsTests`, a copy of the vector in its tests): 12 records, CRC valid, modifier 0
without settings, modifier 1 with `CharacterModel` = `CHARACTER.REGENT`, the player's unlocks by net ID 1, and no record
discarded. Cairn Recorder's writer (`claude/recorder-0.2.0`) writes key 8 in the same layout (`ModifierPropsTests`).

On 2026-12-03 `cairn-timing` was read with Cairn Recorder's reader (`src/Spgn/TapeTiming.cs`, branch
`claude/distracted-fermi-fdccff`): producer Ours, CRC valid, the times above, records 4–10 discarded by the replay script
(undone by the resume) with their times kept, records 12 and 13 resume echoes.

`spgn-dump summary` on real tapes (copies, outside this repo) agrees with core.md on container layout, header keys,
key order, anchor behaviour and which boundaries carry RNG and state, for a Spirebird 0.8.0 tape and a Cairn co-op tape.

On 2026-12-08 every vector passed `tools/check-schemas.py` (`container.ksy` and `spgn.cddl`, with cddl-cat), which also
rejects 22 broken copies of them, and `tools/check-readers.py` (Playback's `spgn-info` and `spgn-dump` agree). Both run
in `tools/check-vectors.ps1`.
