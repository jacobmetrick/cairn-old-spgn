# Spire Mentor: driver API and build mapping

This covers tfriedel/spire-mentor at commit `7d6d9e9` (2026-11-27), cloned to a scratch folder and not vendored here.

## How the engine is driven

The engine is `sts2-rs/` (Rust). Python reaches it through the PyO3 crate `sts2-rs/crates/sts2-py`, which builds into the module that `sts2-pycli` loads with `uv sync`. A whole run is one `sts2_rs.RunManager` (the Rust struct is `PyRunManager`, but Python sees `RunManager`):

```python
rm = sts2_rs.RunManager(string_seed="3VS3R64NTXJB", character="Fool", ascension_level=9,
                  neow_start=True, game_version="v0.113.1", game_mode="standard",
                  interactive_card_removal=True, interactive_card_upgrade=True,
                  interactive_card_transform=True, deck_select_screens=True, reward_screen=True)
rm.phase()                # current decision phase
rm.available_actions()    # list of {"action": verb, ...} dicts: the legal moves here
rm.take_action(d)         # apply one of them
```

- **Action verbs** (`sts2-wire/src/emit/run_action.rs`):
  - Map: `move{col}`.
  - Combat: `play_card{hand_idx,target}`, `end_turn`, `drink_potion`, `combat_resolve_choice{option}`.
  - Rewards: `pick_card_reward{idx}`, `pick_relic_reward`, `skip_relic`, `pick_boss_relic{idx}`, `sacrifice_card_reward`.
  - Shop: `shop_buy_card|relic|potion{idx}`, `shop_remove_card{deck_idx}`, `leave_shop`.
  - Deck screens: `remove|upgrade|transform|enchant|grant_deck_card{idx}`, `confirm_deck_selection`.
  - Rest sites: `rest_option{idx}`, `smith_card{idx}`.
  - Events, treasure and Blitz: `event_choice{idx}`, `collect_treasure`, `take_chest_relic{idx}`, `blitz_choice{idx}`.
  - Potions: `potion_swap`, `use_potion_ooc`.
- **Card plays are by hand index**, so the converter has to read the engine's hand (`rm.combat_state()`) and find the card by id, upgrade and target.
- **State to compare**: `current_hp`, `max_hp`, `gold` (properties), `master_deck_detailed()` (id, upgraded), `master_deck_enchantments()`, `relics()`, `potions()`, `act_floor()`, `total_floor()`, `map_coord()`, `current_room()`, `card_reward_option_ids()`, `shop_inventory()`, `event_options()`, `boss_relic_options()`, and `rng_counters()`.
- **`rng_counters()`** gives `{stream: read_count}` in the game's own snake_case stream names. Our Codex journal header carries the same `rng_state` block (`up_front`, `shuffle`, `player_rewards`, ...), so RNG drift can be checked directly, not just its symptoms.
- **`sts2-pycli` workbench** wraps the same verbs as a `GameBackend` (`RustGame`) for lockstep against the C# game. That needs the real game DLLs, and we don't use it here.
- **`replay/scraped.py`** reads the game's `.run` history files. Those only record per-floor after-state: HP, gold, cards gained or removed, relics. It is the closest existing harness to ours, but much coarser than a journal.
- **`docs/run-parity-harness.md`** (June 2026) says whole-run RNG was not C#-aligned at the time. The README's later numbers ("whole runs 1,232/1,250 clean", July 2026) say this was fixed, but those are C#-vs-Rust lockstep with an RNG agent on fresh seeds, not human runs.

## Build mapping (`sts2-core/src/game_version.rs`)

| Supported build | Notes |
|---|---|
| `v0.107.1` | default when no version is named |
| `v0.111.0` | stable; `v0.111.1` decompiles identically and parses to this |
| `v0.113.0` | beta with The Fool, Blitz and Dread |
| `v0.114.0` | its own build (Fool rework, GH #1924) |

- **Hotfix rule** (`FromStr`): a version with the same major and minor and a higher patch maps to the newest supported build at or below it. So `v0.113.1` runs on `V0_113_0`, and `v0.111.1` runs on `V0_111_0`.
- **No cross-line mapping**: a new minor version is rejected, and `PLAYS_AS` is empty. **`v0.111.0` is accepted directly**, since it is its own enum variant.
- **Game modes**: `standard`, `dread` and `blitz`.
- **Modifiers are not modelled.** No custom or daily modifier exists anywhere in `sts2-rs`: no `SEALED_DECK`, `DRAFT`, `VINTAGE`, `SPECIALIZED`, and so on.

## Our recordings (single player, deduped by seed)

The Codex journals were copied from `%APPDATA%\SpireCodex\replays` to scratch. All 56 seeds are unique.

| Build | Total | Usable: 1 player, standard or blitz, no modifiers |
|---|---|---|
| v0.113.1 | 32 | **9**, all The Fool: 3VS3R64NTXJB (A9), P67L7P3XQR3Q (A9, short), 5FR49WVKDAD7, 5GAPZ7RNBG98, AHG37SHCA1B1, PRBQU10NACGC (A6), YZG7Z1T6S8HN (A5); blitz EJQXA03K2YT8, HGWQA098V9NV (A4) |
| v0.114.0 | 24 | **0**: every single-player run has `SEALED_DECK` or daily modifiers, and GG5MCDR9KWVH stops after 9 rows |

- About 40 of the 56 journals are `SEALED_DECK` or dailies. Spire Mentor cannot replay those: the starting deck and rewards differ from turn 0.
- Tapes: 56 in `spgn-recorder\tapes`, plus about 70 Spirebird outbox tapes. The other copies are backups. Journals are plain JSONL that names every card, choice and target. A tape's container reads with the plain-net9 reader in `cairn-recorder/src/Spgn`, but its action and choice payloads are the game's `PacketWriter` bytes, which only `sts2.dll` can decode. `tape-convert` (in this folder) decodes them with the installed game's DLL: 124 seeds, 20 usable (one player, no modifiers), 7 of them v0.111.0 runs with Ironclad, Silent, Regent and Defect. Results are in `tape-results.md`.
