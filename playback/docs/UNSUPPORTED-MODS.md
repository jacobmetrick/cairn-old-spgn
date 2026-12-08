# Mods Cairn does not support

Runs played with these mods do not replay faithfully. Cairn Playback still loads such a tape and reports where the replay
diverges. Since 0.9.24 a replay that reaches a mod's selection screen with no recorded choice stops there, naming the
screen (ARAM: Mayhem: "HextechRuneSelectionScreen is waiting for a choice the tape does not have"). This list is kept by hand. A mod that is not on it may still fail: it only means nobody has found a problem
yet. The Workshop's 25 most-subscribed mods are surveyed in spgn-spec `design/workshop-top-25.md`.

| Mod | Workshop ID | Checked | Affected runs | Why |
|---|---|---|---|---|
| ARAM: Mayhem | 3747501308 | source `s1f102500012/HextechRunes` `dd79723`; recorded runs (2026-12-03, 2026-12-06) | single-player runs recorded before Cairn Recorder 0.5.2 | Before Recorder 0.5.2 its rune picks never reached the tape. Runs recorded with 0.5.2 replay with Playback 0.9.51 and later (ModChoice, below). |
| Auto-Anthonyology | 3786611028 | source `mewcodex/AutoAnthony` `6518a31` | single-player runs that use Card Tinkering (the Training Room, or card editing from the deck view) | Its card edits never reach the tape (below). |
| Act Toggler 2 | 3787796638 | played tapes D666EULNXUTP (2026-12-06, with Acts from the Past) and F575183ZBYHX (2026-12-07, Recorder 0.5.8); headless env `acts-from-tape` (2026-12-06) | unfinished runs recorded before Cairn Recorder 0.5.5, when the replaying game's `mod_configs\ActToggler2.cfg` differs from the recording's | Its act selection lives in its own config file, not in the manifest's declared config or the run save, so before Recorder 0.5.5 nothing on the tape says which acts the run had. Since Recorder 0.5.5 and Playback 0.9.85 the run's acts are on the tape (below). |

Probably affected, not checked: **ARAM: Mayhem: Extra Expansion Pack** (3749708876), which adds runes and forges that are
picked on ARAM: Mayhem's screens.

## Why

**The common cause.** Cairn Recorder records the player's inputs where the game sends them through its sync classes
(`PlayerChoiceSynchronizer`, `ActionQueueSynchronizer`, `EventSynchronizer`, the reward, map, rest-site, merchant and
treasure synchronizers). The game uses these in single player too. A mod that shows its own screen and, in single player,
applies the result directly, leaves no record, and Playback has nothing to answer that screen with.

**ARAM: Mayhem** (confirmed from source and a tape). **Since Cairn Recorder 0.5.2 and Cairn Playback 0.9.48** the pick is recorded as a ModChoice record (spgn-spec E13 part E, kind 16) and replayed by completing the screen's task, with the RNG counters the screen's rerolls moved; nothing in either mod names ARAM: Mayhem. A tape recorded before 0.5.2 (one pick, with rerolls) now replays past the pick to its end, but its mod state and combat checksums differ afterwards: the mod keeps the screen's history (rerolls, options shown, enemy hexes) in saved properties and saves the run right after the pick [source], and that tape has no ModState change records. Runs recorded with 0.5.2 have them, and replay with Playback 0.9.51 and later: two played tapes (2026-12-06, with the Extra Expansion Pack) replayed clean headless, every checksum and mod-state digest matching, through three rune picks: one after three rerolls, one opened by a shop relic (its record comes before the purchase that opens the screen, so Playback holds it until that input), and one made just before a save and exit (the mod saves the run after the pick, so the resume keeps it). Before 0.5.2: In single player, `HextechRuneSelectionCoordinator.SelectRune` opens
the mod's own `HextechRuneSelectionScreen` and applies the pick when the screen completes. Only the co-op path
(`SelectRuneMultiplayer`) sends the pick through `PlayerChoiceSynchronizer`. Rerolls are not recorded either. In the
recorded run, the tape has nothing between the Neow option and the first map move, and the replay stops at floor 1 with
2 relics where the run had 4. The mod's saved selection journal is empty in single player, so the mod state on the tape
(E13 part B) does not hold the pick.

**Auto-Anthonyology** (confirmed from source; a played run without Card Tinkering, 2026-12-06). A run that does not use Card Tinkering replays clean with Playback 0.9.52 (every checksum and mod-state digest matching). Its run modifier exists only in the save it writes (a `RunManager.ToSave` postfix) [source], not in the live run, so Playback compares it with the replay's own save instead of putting it back. Card Tinkering needs the separate Card Tinkering add-on and is not tested. Card Tinkering's Training Room commits through
`EventSynchronizer`, so the event option is recorded, but the edits themselves are sent through
`PlayerChoiceSynchronizer` only in multiplayer (`TrainingEvent.SynchronizeCommittedChanges`). Card editing from the deck
view is single-player only and has no sync at all. The ModChoice record (kind 16) does not help: none of these edits completes a screen's task [source]. Since Cairn Recorder 0.4.5 the edited saved properties are recorded after each save (ModState occasion 3) and put back by Playback 0.9.32, which may cover them if the mod saves; not tested. The edited state is a saved property, so the room-entry digest
(boundary key 30) would show the divergence at the next room. Inference, not tested: its balance-adjustment confirmation
(`BalanceAdjustmentOverlay`) has nothing to choose, but a replay may wait on it until its button is pressed.

**Act Toggler 2** (confirmed in headless replays, 2026-12-06). The game draws the run's acts once at embark, and this mod
changes the draw with settings from its own config file. On a tape without the run's acts, Playback takes them from the
game's run-history file, which exists only for a finished run on the recording computer, or draws them again with the
replaying game's settings. Played tape D666EULNXUTP (Recorder 0.5.4, acts set to Slay the Spire 1's three acts from Acts
from the Past) replays clean 235/235 when the settings match; with all three acts set to the game's own instead, the replay draws
Overgrowth, Hive and Glory and diverges at the run start (record #2, run RNG counter). **Since Cairn Recorder 0.5.5**
the tape records the run's act IDs (run params key 10, spgn-spec E19), and **Playback 0.9.85** starts the run with them:
a copy of the same tape with the key added replays clean 235/235 with the other settings, the log saying "Act order
from the tape". Confirmed in a played run (2026-12-07): tape F575183ZBYHX (Recorder 0.5.8; Act Toggler 2 set to
Exordium, The City and The Beyond; one save and quit) lists those acts in run params key 10 and in its Session record,
and Playback 0.9.96 replays it clean 75/75 in a fresh environment with no `ActToggler2.cfg`, the log saying "Act order
from the tape". Nothing in either mod names Act Toggler 2. A recorded
act the replaying game does not have (its mod missing) is named in the replay log, and the replay falls back to drawing
the acts.

## What would fix it

- **The mod's author** sends single-player choices through `PlayerChoiceSynchronizer`, as its co-op path already does.
  Downfall does this for its own screens (the Guardian's gems, Snecko's pool pick). That makes the choices appear on
  tapes with no Cairn code, and since Cairn Playback 0.9.23 a screen built like the game's card screens is answered
  from them (README, "How it replays"). Seen on Downfall's gem screen; Snecko's pool pick is not tested.
- **A Cairn adapter per mod**: the recorder hooks the mod's screen, and Playback drives it. For ARAM: Mayhem this is
  sketched (hooks on the screen's reroll and choose methods, a new Aux record) but not planned.

## How to check a mod

For each place where the mod waits for the player (a screen of its own, an overlay, a `TaskCompletionSource` it
completes from a button), check that the result goes through one of the game's synchronizers in single player as well as
co-op. A `SyncLocalChoice` inside `if (... IsMultiplayer())` is the pattern to look for. The game's own selection
commands (`CardSelectCmd`, `RelicSelectCmd`) are safe to call.
