# The first run (FTUE, the tutorial run)

Status: findings and proposed wording, 2026-12-05. Game: v0.114.0 (`a7b9a9c0`), decompiled with ilspycmd as in
`HANDOFF-e13.md`. Evidence tags: **[code]** read in the decompile or our sources, **[run]** seen in the game,
**[inferred]** reasoned, not seen.

## 1. How the game runs it

**There is no tutorial mode.** STS2 has no separate tutorial run, game mode, seed or scene. "FTUE" (first-time user
experience) is two unrelated things that happen together on a new profile:

1. **First-run rules**: run logic that branches on the player's unlock state having **number of runs 0**. **[code]**
2. **Tutorial popups**: one-time UI hints (`NFtue` subclasses), each shown until its id is in the profile's
   `FtueCompleted`, or never if the profile's `EnableFtues` is false. **[code]**

### 1.1 First-run rules

`UnlockState.NumberOfRuns` comes from the profile's `ProgressState.NumberOfRuns`, which is `Wins + Losses` **[code]**.
So the first-run rules stay in force until a run ends. Each player has their own `UnlockState`, and the run-wide one
takes the highest number of runs (core 4.5). The rules below hold only in a standard game (`GameMode.Standard`, not a
custom game, not test mode) unless the list says otherwise. **[code]**

| Where | Condition | Effect |
|---|---|---|
| `Overgrowth.ApplyActDiscoveryOrderModifications` | run-wide runs = 0, standard, not custom | Act 1 room order is fixed: normal fights Nibbits (weak), Slimes (weak), Shrinker Beetle (weak), Inklets, Mawler, Ruby Raiders, Nibbits; events Byrdonis Nest, then Sapphire Seed; elites Byrdonis, then Phrog Parasite. |
| `UnknownMapPointOdds.Roll` | run-wide runs = 0 (any mode) | The first two `?` rooms are events, the third a fight. |
| `RewardsSet.TryGenerateTutorialRewards` | player's runs = 0, **no epochs revealed**, **Ironclad** (any mode, solo or co-op) | Fixed card rewards for the first 7 normal fights, the first two elites and the first boss (for example fight 1: Setup Strike, Tremble, Blood Wall), fixed potions in fights 3 and 5, elite relics Vajra then Ornamental Fan, gold 10–20 after normal fights. |
| `TreasureRoomRelicSynchronizer.TryGetRelicForTutorial` | solo, player's runs = 0, first chest, Gorget still in the bag | The first chest holds Gorget. |
| `LastingCandy.IsAllowedInternal` | an Ironclad player with runs = 0 | Lasting Candy may appear only then. |
| `RunManager.TryGetRoomTypeForTutorial` | solo, the **machine profile's** runs = 0 | An unassigned map point becomes an event. Reads `SaveManager.Instance.Progress`, not the player's unlocks. |
| `ActModel.ApplyDiscoveryOrderModifications` | **every** standard, non-custom run | Each act's boss is the first boss in its discovery order the run's unlock state has not seen (Act 1: Vantom, Ceremonial Beast, The Kin). Not first-run only, but it is the same "discovery" machinery. |

Not changed: the seed (random as usual), the character choice (only Ironclad is unlocked on a new profile, so the
character-select screen offers nothing else **[inferred]**), Neow (absent until the Neow epoch is revealed, as on any
profile without it), and the screens themselves (no screen is skipped or added). **[code]**

**Re-entering it.** Settings' "Reset tutorials" (`ProgressState.ResetFtues`) clears only the popups: `EnableFtues`
true, `FtueCompleted` empty. Wins and losses stay, so the first-run rules do not come back. Only a profile with no
finished run gets them: a new profile slot, or a deleted `progress.save`. Abandoning the first run counts as a loss
**[inferred]**, which ends it as well.

**Saves and run history.** The first run is an ordinary run. Its save carries the players' unlock state
(`SerializablePlayer.UnlockState`, number of runs 0), so a Save & Quit and Continue keeps the rules. It ends in run
history like any other run and adds a win or loss. **[code]**

### 1.2 Tutorial popups

Fourteen ids: `accept_tutorials_ftue`, `combat_rules_ftue`, `can_play_cards_ftue`, `cannot_play_card_ftue`,
`power_card_ftue`, `shuffle_ftue`, `combat_reward_ftue`, `obtain_relic_ftue`, `obtain_potion_ftue`,
`map_select_ftue`, `merchant_ftue`, `rest_site_ftue`, `ascension_singleplayer_ftue`, `ascension_multiplayer_ftue`
(plus `multiplayer_warning` and one-time event flags such as `VAKUU_ANGRY_BG_SEEN`). **[code]**

- The first character-select screen asks whether to show tutorials (`NAcceptTutorialsFtue`); "no" sets
  `EnableFtues` false. This changes only the popups, never the first-run rules. **[code]**
- They depend on the profile, not the run: they appear on any run of a profile that has not seen them, first or not.
- Most are added to `NModalContainer` and awaited only by UI code. **One waits inside game logic:**
  `CardPileCmd.ShuffleIfNecessary` awaits `NShuffleFtue.WaitForPlayerToConfirm()` before the first reshuffle, so
  combat stops until the popup is confirmed. `combat_reward_ftue` and `map_select_ftue` are awaited on the rewards
  and map screens. **[code]**
- They draw no random numbers and change no run state. The one exception is Vakuu's background flag, cosmetic.
  **[code]**

## 2. Cairn Recorder

Records the first run like any other, with what a replay needs: header key **106** (first-run profile, written when
the run-wide number of runs is 0) and E9 (each player's unlocks, number of runs included, header key 120 and Session
key 20). **[code]** It records no popup: popups are not decisions and change no state. Nothing to fix.

**Not tested.** sts2-envs environments copy a seed profile with many finished runs and every popup seen, and its
headless mode only replays tapes. A first-run tape needs a played run on a fresh profile (new environment, empty
`progress.save`), with the user.

## 3. Cairn Playback

- **Run logic: replays it [inferred].** Playback builds each player from the tape's E9 unlocks (`RunUnlocks.For`),
  number of runs included; without E9 it uses key 106 (0 runs) or at least 1. That drives every first-run rule
  above, since they read the players' and run's unlock state. The one rule that reads the machine's own profile
  (`TryGetRoomTypeForTutorial`) applies only to unassigned map points, which a normal map does not have.
- **Popups: handled since 0.9.69 [run].** A replaying profile that has not seen a popup showed it, on any tape, not
  only a first-run tape, and the shuffle popup stopped combat until confirmed (seen 2026-12-06: CBT4L75XT6UB on a
  profile with `ftue_completed` emptied stopped at floor 3 on 0.9.66). Since 0.9.69, during a replay `SeenFtue`
  returns true for every popup, without writing the profile: CBT4 clean 310/310, and the first-run tape 43WDGAJ4A22B
  (v0.113.1, Fool, 3 floors) clean 27/27.
- **Seek by simulation: allowed again.** Refused from 0.9.41 while the engine did not model the first run; see 4.

## 4. Simulator (cairn-sim)

The engine models the first-run rules (`sts2_core::first_run`, 2026-12-07). **[code]** cairn-sim reads the header
row's `first_run` (key 106, or an E9 entry with number of runs 0) and the number of revealed epochs (the build's
epochs less key 104's locked ones), and the engine applies, as the game does:

- the Overgrowth discovery order (fixed first normal fights, events and elites) in a standard, non-custom run;
- the first `?` rooms: Event, Event, Monster, before the usual odds;
- the Ironclad tutorial rewards (fixed gold, potion, relic and cards) with no revealed epochs;
- Gorget in the first single-player chest, after the rarity roll; no Lasting Candy on an Ironclad first run.

With `NEOW_EPOCH` locked the run starts without Neow (the locked-epoch content work), and `TotalFloor`, which seeds
each fight's roster, then counts no Neow room. Both first-run tapes run to their end in cairn-sim: 43WDGAJ4A22B
(v0.113.1, Fool, 3 floors) and VA5WX19WNGX0 (v0.114.0, Ironclad, every epoch locked, 8 floors), so Playback no
longer refuses seek by simulation for a first-run tape. Not modelled: `TryGetRoomTypeForTutorial` (an unassigned map
point is an Event once on a first run), which a normal map does not reach.

The boss discovery order (every standard run on a profile that has not seen all bosses) is modelled too: cairn-sim
reads the run's unseen encounters (key 105) and applies `ApplyDiscoveryOrderModifications`.

## 5. Spec wording

Applied in core 4.5 ("The first run", keys 106 and 14) and E9 (2026-12-05). No new header flag or game-mode value: the
first run is a standard run, and key 106 plus E9 already carry what makes
it different. Proposed text:

**core.md 4.5, after the key list:**

> A run whose unlock state has number of runs 0 is the profile's **first run** (the game's tutorial run). The game
> runs it as a standard run with first-run rules keyed on the number of runs: a fixed Act 1 room order, the first `?`
> rooms, fixed rewards for an Ironclad with no epochs, and a forced first chest relic. A replayer MUST give each
> player the recorded number of runs (key 106, or E9 where present) so these rules apply; a simulator that does not
> model them MUST NOT simulate such a tape. **[decompile]**

**extensions/cairn.md, E9, after "Why":**

> E9's number of runs is what turns on the game's first-run rules (core 4.5) for each player; its seen encounters
> choose each act's boss in a standard run (the first boss in the act's discovery order not yet seen).

**Out of scope:** tutorial popups. They are profile UI, not run state or decisions, and a tape does not record them.
A replayer SHOULD keep them from waiting for input during a replay.
