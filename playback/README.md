# Cairn Playback

A Slay the Spire 2 mod that replays a run inside the game from a `.spgn` tape, written by Cairn Recorder or by
[Spirebird](https://spirebird.com), or (best effort) from a Spire Codex journal. It was called SPGN Replay before 0.6.0.
You can step through it one recorded decision at a time or autoplay it at an adjustable speed. It reports the first
point where the game diverges from the recording.

Status: 0.6.0, built against the installed game (v0.114.0, commit `a7b9a9c0`); it needs v0.114.0 or later. Recordings from
earlier builds (v0.111.0 Spirebird tapes, v0.113.1 tapes and journals) still load, and are expected to diverge; the
replayer shows where. Stepping backwards and loading old builds are planned in [docs/PLAN.md](docs/PLAN.md).

Each DLL is built against one `sts2.dll`, so it runs on one game build. There are two builds: v0.114 (the default) and
v0.111, for replaying v0.111.0 Spirebird tapes on the build they were recorded on (`build.ps1 -GameTarget v0111`, below).
The game calls that differ between the two are in `src/CairnPlayback/GameBuild.cs`. At load the mod logs which build it
was made for; on any other game build it patches nothing and logs why. v0.113.x is not kept: the mod could not be
checked against v0.113 any more. Per-build differences in *recordings* stay in the reader (for example the v0.113 relic
pick layout below and the v0.111 game-mode numbering).

**Mod authors:** Cairn Recorder's `docs/MOD-AUTHORS.md` says what a mod needs to do (usually nothing) to record and
replay faithfully, and how to check it with this mod's unattended check.

## Using it
1. Install (below) and start the game.
2. On the main menu, choose **Replay tape…**. The list shows every tape in each profile's `spirebird/outbox`,
   Cairn Recorder's `cairn-recorder/tapes` (and `spgn-recorder/tapes`, from before its rename) and Spire Codex
   journals, newest first, plus copies in the mod's own folder (and in `spgn-replay/tapes`, from before the rename).
   A file found in two folders is listed once; for an in-progress tape in both recorder folders, the `cairn-recorder` one.
   A Cairn Recorder in-progress tape (`..._inprogress.spgn`, a run that has not ended) is listed as "in progress"; its
   replay stops at the room the run would resume from (see "In-progress tapes" below).
3. Pick a tape and press **Replay**. The tape is copied to `%APPDATA%\SlayTheSpire2\cairn-playback\tapes` and read
   from there; originals are never written.
4. A run starts with the tape's seed, character, ascension, game mode, modifiers and act order. The panel at the
   top right shows:
   - `step k / N`: recorded decisions (actions, choices, event and rest options, reward claims, shop buys).
   - The current record and what the replayer is waiting for.
   - The first divergence: RNG counters, HP, max HP, gold, deck checksum, potions or relic count that differ from a
     recorded boundary, or a decision the game did not offer.
   - **Back** goes to the previous decision and pauses there. Inside a fight, on a won fight's reward screen, and in a rest site, a shop or an event, it writes back a copy of the run kept in memory (well under a second; 0.9.82 for the reward screen, 0.9.86 for the other rooms, 0.9.97 for event options and the rewards screens they offer); otherwise the replay loads that decision's room in place, from the game's or the engine's save, and fast-forwards to it (usually 1–3 s, the screen kept still meanwhile). See docs/UNDO-VIA-SIMULATOR.md §8.11–§8.21 and §8.28–§8.33; docs/BACK-ROOM-LOADS.md lists every case that still loads the room. **Step** performs the next decision. **Play/Pause** toggles autoplay. The slider sets 0.25–16 decisions per second.
   - **Attention: on/off** (0.9.44; keys 33 and 34 from 0.9.47; off by default; `--cairn-show-attention` turns it on at start) shows what the players looked at and signalled and what the game offered, on tapes from Cairn Recorder 0.5.1 or later (spgn-spec E17): your pile and deck views open for their recorded time (scaled by the speed, at most 3 s), and emotes, pings, teammates' screens, hovers and offers appear as lines in the panel. See [docs/ATTENTION.md](docs/ATTENTION.md).
   - **Skip** moves past a step the replayer is stuck on. While a replay runs or is paused, your own moves (playing a card, using a potion, ending the turn, taking a reward, choosing an option, buying, opening the chest) are refused, with a note in the panel; while it is stuck on a step you may do that step by hand and then press Skip. In single player, **Take over** pauses the replay and lets you act: your next move ends the replay and the run is yours (it is not saved). Until then the button reads **Resume replay** and takes you back to the replay. The run timer shows the original player's time up to the current record (0.9.46, tapes from Cairn Recorder 0.3.0 or later; it holds still between records and while paused) and keeps counting from there after Take over; see [docs/RUN-TIME.md](docs/RUN-TIME.md). Co-op replays have no Take over (the replay plays every player). **Quit** ends any replay and goes straight back to the main menu (nothing is saved).
   - **Fast-forward to floor** (in the tape list): the replay runs at the game's top speed (fast mode Instant, game time x4, frame rate uncapped, every check still on) and pauses before the first decision on that floor, with your settings restored. Pause ends a fast-forward where it is. New in 0.9.0 (about 10x faster than a normal replay in the game). Since 0.9.34 a single-player tape first tries **seek by simulation**: Spire Mentor's engine (the native library that ships in the mod folder: `cairn_sim.dll`, and since 0.9.35 also `libcairn_sim.so` for Linux and a universal `libcairn_sim.dylib` for macOS, see [docs/NATIVE-PLATFORMS.md](docs/NATIVE-PLATFORMS.md)) runs the tape up to the map move into that floor in well under a second, writes the game save there, and the replay starts from it. When the engine can't (a co-op tape, a tape from another game build than yours, a modifier or game mode it doesn't model, a modded run (since 0.9.56: a mod whose manifest doesn't declare `affects_gameplay: false`, or mod-screen records on the tape, or mod state on a tape whose build inventory can't say what its mods did (mod state from mods that all declare `false` no longer counts, 2026-12-08); spgn-spec E13, "Replaying a modded run without the mods"), a save your game build can't load, or any difference between the engine and the tape before that floor), the replay log says why and it fast-forwards as before. Since 0.9.36 a tape recorded from a continued save (it starts at a later floor) is seeked too: the engine plays the floors before the tape from the game's own run history for that run (`saves/history` in your profile, only read, matched by seed and start time; since 0.9.37 a tape from Cairn Recorder 0.4.6 or later names its run exactly by the run's start time); without it the log says "the run history for this run isn't on this computer". Since 0.9.38 this works for v0.111 tapes too: the engine writes the save in v0.111's format. Since 0.9.39 `cairn_sim.dll` links the C runtime statically, so it loads on a Windows PC without the Visual C++ redistributable (before, seek fell back to fast-forwarding there). Since 0.9.40 a replay started this way matches the recording's state checksums from its first step: the game's ID counters are set as the recording had them (counted from its last resume, with the action IDs of choices made in combat and the reward set of every rest-site heal), and the last fight's leftover player state (turn number, energy, stars) and pet relic skins come with the engine's save; before, every checksum after the start could differ while every decision still matched. Headless checks can test it with `--cairn-check-simseek=FLOOR`.
   - **Unattended checks** (0.9.3–0.9.5): start the game with `--cairn-check PATH` (a tape, a folder, or several separated by `;`; add `--headless` for no window) to replay each recording to its end at fast-forward speed and write one result line each to `cairn-playback/checks`, then quit. Headless, three tapes (a 48-floor win and two co-op runs) took 94 s instead of about 21 minutes, all clean. Since 0.9.12 a Cairn co-op tape is checked from every player's seat: once as the recording player and once watched as each other player. Since 0.9.33 a check also runs game time x25, the game's non-interactive mode, no combat preload, no combat replay files and no hit stop: 12% less time and 21% less CPU on five tapes with the same results (each switch can be turned off in `cairn-playback/fast-check.json`; see [docs/FAST-HEADLESS.md](docs/FAST-HEADLESS.md)). Since 0.9.94 `--cairn-check-attention` replays each tape twice in a row, with the replay option "Show attention" (spgn-spec E17) off and then on, and the second result line compares every state checksum of the two replays: `attention-differs` when they are not equal, `attention-unchecked` when there was nothing to compare (no checksums, or no attention entry shown).
5. Each replay writes a log to `%APPDATA%\SlayTheSpire2\cairn-playback\logs`. It records the setup, every decision and every divergence.
6. **Damaged recordings** (0.9.20): a recording can say it is incomplete. On a `.spgn` tape that is the integrity fault count or incomplete flag (header key 9, keys 5 and 6) or a Fault record; in a Spire Codex journal, a `hook_error` or `hook_lost` row. The tape list warns when such a recording is selected, the replay panel keeps the warning and the first messages up, and the replay still runs. Each divergence then names the flag and the nearest fault's position, and a `--cairn-check` result line carries it in its last column, `recording damage` (`-` for none). A flagged recording can still replay with no divergence. A `.spgn` file cut short (copied while it was still being written, or cut off) has no flag to trust and is refused wherever it ends, with "The tape is cut short: the file ends after N bytes, ..."; the tape list shows that message as soon as it is selected (0.9.100).

The replay run is started with saving off: no current-run save, run history, progress or achievements.
Achievement unlocks and "card seen" marks are also blocked while a replay runs. If Spirebird Stats is loaded, it
records the replay as a new tape; the tape list warns about this.

## How it replays
- **Tutorial popups** (0.9.69) don't show during a replay: the game's `SaveManager.SeenFtue` answers "seen" for every
  popup while a replay drives the run, so the game takes its own no-popup path and the profile is not changed.
  Before, a profile that had not seen them (a new one) stopped a replayed fight at its first reshuffle, where the
  game waits for the shuffle popup to be confirmed. Popups change no run state; a first run's own rules (fixed
  rewards and rooms, from the tape's number of runs, key 106 and E9) are unaffected. Seek by simulation refused a
  first-run tape from 0.9.41 until the engine modelled the first-run rules; it now simulates one (in cairn-sim both
  first-run tapes, 43WDGAJ4A22B and VA5WX19WNGX0, run to their end). Tested headless on an unseen profile
  (2026-12-06, CBT4L75XT6UB): clean, 310 of 310 checksums; 0.9.66 stopped at floor 3. The first-run tape
  43WDGAJ4A22B (v0.113.1, Fool, 3 floors, no resume) is clean too, 27 of 27.
- **Combat and map actions** are decoded with the game's own `PacketReader` and net action types, through the
  tape's own content-ID table, and enqueued with `ActionQueueSynchronizer.RequestEnqueue`, the path the UI uses.
- **Card choices** are answered through an automated selector on the game's `CardSelectorStack`, the hook the
  game's AutoSlay bot uses. **Card rewards** answer the reward screen with the recorded index. A card choice asked in
  a combat that ends before it is answered (a fight ended by console `kill` while a boss's curse choice was up) is
  dropped unanswered and noted in the log (0.9.99): the game abandons it with the combat and the tape has no choice
  for it, so the next choice record goes to the next request.
- **Card screens a mod shows itself** (0.9.23), without asking that selector, are answered when the mod recorded the
  pick through `PlayerChoiceSynchronizer`: Playback sets the result of the screen's one pending
  `TaskCompletionSource<IEnumerable<CardModel>>`, the pattern of the game's own card screens, and closes the screen if
  it does not close itself. Recorded cards are found in the deck or combat piles; a recorded index needs the offered
  cards in order, which Playback reads only from the game's own screens (a mod showing the game's choose-a-card or
  card-grid screen directly, as Downfall's Snecko does). Seen in a running game on Downfall's Guardian gem screen.
  Completing a screen (`ScreenAnswer.CompleteAsync`) is kept apart from where the answer comes from, so the proposed
  E15 ModChoice record (spgn-spec `design/mod-screen-choices.md`) can reuse it.
- **A mod screen with no recorded choice** (0.9.24) stops the replay before the next input, with a divergence naming the
  screen. Moving on would close the overlay, and the mod would cancel its own task and carry on without the pick.
  ARAM: Mayhem's single-player rune screen is the case seen (its tapes stop at step 2).
- **Events, rest sites, rewards and treasure** are clicked with the game's own buttons (`ForceClick`). **Shop
  purchases** go through `MerchantSynchronizer`.
- **Boundaries** (room, act, combat and turn) are snapshotted inside the same game events Spirebird records from and
  compared with the recorded RNG counters and state anchor.

**Crystal Sphere:** the recorded board is compared with the generated one, and each divination switches to the recorded tool (Big or Small) and clicks the recorded cell.

**Treasure rooms (v0.114):** `NetPickRelicAction` gained a round index, because a Blitz chest now has two pick rounds.
A tape from an earlier build stores only the relic index; it is read with the old layout, and every pick, from a tape or
a journal, is sent for the treasure room's live round.

**Lord's Parasol:** it buys every stocked entry by itself, for 0 gold, when a merchant room is entered
(`LordsParasol.AfterRoomEntered`). A tape records those as ordinary ShopBuy records at price 0. The price-0 purchases
right after a merchant room entry, up to the first player input or paid purchase, are left to the game: the replayer
waits for each entry to sell out instead of buying it, and pauses for a hand purchase if one stays stocked. On every
paired run these are exactly the purchases the Spire Codex journal marks `ignore_cost` (9LJM56441HVB: 22).

**Relic choices:** the game's relic choice screen (used by `RelicSelectCmd` and by mods such as Ultimate Custom Run's Headstart picker) is answered with the recorded relic indexes, or skipped when the tape skipped it.
**Co-op tapes (0.7.0, fixes up to 0.7.12; watching as any player 0.8.0; runs A and D watched as player 2 match in the game):** a Cairn Recorder co-op tape replays in one game copy with every player's inputs, shown from the recording player's view, and every boundary is checked against each player's recorded state (key 12). The replay runs as the host of a lobby with no one in it; teammates' actions, choices and messages are handed to the game as the messages the recording host received (see `docs/COOP-PLAN.md`). Spirebird co-op tapes are refused: they do not record what teammates did out of combat. A Spire Codex v10 co-op journal with the action stream (Spire Codex v1.5.0 builds) replays like a co-op tape, from any player's seat: it is translated into a tape in memory (8 journals, each from both seats, replay with no divergence; see `docs/COOP-PLAN.md`, "Spire Codex co-op journals"). Older co-op journals, without the action stream, are refused. Eight co-op tapes, recorded from the host's or the joiner's side, replay in the game with no divergence, including 743C77T9VBXN, where the two players had different unlocks. Each player starts with the unlocks the tape records for them (Cairn Recorder's per-player unlocks); older co-op tapes record only the union of all players' unlocks, which every player then gets, so a teammate who had fewer unlocks can be offered different cards (seen on a 3-player run). For such a tape, `cairn-playback/unlocks/SEED.json` in the game's user folder can take epochs away from or give them to a player by number, for example `{ "players": { "3": { "lock": ["FOOL2_EPOCH"] } } }`; the replay log lists every change. Players are shown as "Player 1", "Player 2"…. For a co-op tape the tape list offers "Watch as:" any player; the recording player is the default (new in 0.8.0; runs A and D from the host's tape watched as player 2 match the recording).

**In-progress tapes:** Cairn Recorder (commit c617d78) keeps a tape of each ongoing run, rewritten at every room entry
and on save and quit: result 3, and integrity key 8 = the anchor of the room entry the game would resume from. The
replay runs up to that room entry and stops there with "Reached the resume point"; what was recorded after it
(a room the player left by saving and quitting) is skipped, since a resume undoes it. Tested on finished tapes rewritten
as in-progress ones; no in-progress tape from the game has been replayed yet.

**Who wrote the tape:** the reader takes the recorder's name from header key 6 first. Numbers Cairn Recorder added to
Spirebird's format (kind 13, result 3, owner keys and the rest; see `docs/FORMAT.md`, "Producers") are read only on
tapes from `spgn-recorder` or `cairn-recorder` (its name from recorder commit 915dbc8 on). On a Spirebird tape, or one from an unknown recorder,
they are left unread, so a number Spirebird later uses for something else is never taken for ours.

**Several card rewards, Ancient saves (0.9.19):** when a rewards screen holds two or more card rewards, the replay
opens the one whose card count and alternatives explain the tape's choices and claims (Skip and Reroll are index
choices after the cards, and a claim is written only when a reward completes). An Ancient event saves the run when it
finishes, so an event option taken before a save and exit is kept when the resume shows no option in the same room.
Both found on v0.111.0 Spirebird tapes (Q2KTXBGM3L8N, WY8S4RELNUH2); see `docs/PLAN.md` §2.

**Dev console commands (0.9.18, Cairn E14):** Cairn Recorder 0.4.0 writes each console command as a kind-15 record
before its effects. A command that changes the run (the game's `IsNetworked` commands: gold, card, relic, act, …) is
run at its place through the game's own console, `DevConsole.ProcessNetCommand(player, line)`, for the recorded
player. A command the game refuses or that throws is noted and the replay goes on (0.9.98): the tape keeps no
outcome, players mistype card IDs while recording too, and the next state checksum catches a command that worked
when recorded; a divergence before the next boundary passes names the refused command. Other commands (unlock, achievement, cloud, leaderboard, log, …)
act on the machine, not the run, and are never run: the log shows them as "not replayed". In co-op the
`ConsoleCmdGameAction` record replays the command and the console record is only shown. When the tape's header says
the run used the console, the log opens with a note. A command waits until the game has finished the queued actions
of earlier records, because the console runs it at once. Checked with the spgn-spec vector `cairn-console`, and in the
game (2026-12-03, headless): a played v0.114.0 run with 11 commands (SAVFMT3ADC5Z) replays with no divergence, 70/70.

**Console command results (0.9.103, Cairn E14 part B):** Cairn Recorder 0.5.9 also writes the game's answer to each command
(kind 17): whether it ran, its message, the seed it gave an encounter, the exception it threw. A seedless `fight`
rolls its encounter's seed from the operating system's random source; the replay gives the encounter the recorded
seed instead (`DebugRandomizeRng` sets it through `DebugSetRng` while the command runs; game v0.113.0 on). With a
recorded answer a refusal is no longer inferred: refused both times goes on, and a command refused in one and run in
the other is a divergence at the command. Checked with the spgn-spec vector `cairn-console-result`; **not yet seen in
a played run.**

**Mod state (0.9.21, Cairn E13 part B):** Cairn Recorder 0.4.0 writes the mod-owned parts of the run save as kind-14
ModState records (at the first save with mod state, and after each resume) and a digest of them on room-entry
boundaries (key 30). The replay:
- **Refuses** a tape whose ModState names a mod this game has not loaded.
- **Puts back** each record's saved properties at the record's place, on the live model the entry's JSON Pointer names
  (`/modifiers/i`, `/players/p/relics/i`, `/players/p/deck/i`, `…/enchantment`), with the game's `SavedProperties.Fill`.
  A model already as recorded is left alone, since setters can do more than set a value. Other members (BaseLib
  `save_dict_*`, RitsuLib's `_ritsulib`) are logged as not applied: only a reload through the resume path reaches them.
  So are entries outside the live models, such as cards copied into the map point history, which the replay writes
  itself. Since 0.9.23 these are listed in one line per record, by member, with no wait and no divergence; the digest
  still compares them. On a Downfall tape with a resume, BaseLib's card data came out as recorded without being put
  back.
- **Change records (0.9.32):** Cairn Recorder 0.4.5 also writes, by default, after each save whose mod state changed,
  only the changes (occasion 3): new or changed entries, members and saved properties in key 3, and what disappeared
  in key 7. The replay keeps the tape's built-up state (the last run-start or resume record, a modifier that record
  left out for E10 taken from E10's values, and every later change applied in order). From a change record it sets
  only the saved properties that differ from the live model; one the replay already has is logged as information
  ("already as recorded (the replay rebuilt them)"), which is normal for state a replay rebuilds itself (ARAM: Mayhem's
  act state). A saved property that disappeared (`[pointer, "props", name]`, or a whole `props` member) is cleared on
  a live model to the value at which the game leaves it out of the save (its `[SavedProperty]` condition: the type's
  default, a new instance's default, or an empty collection); an always-saved one is a divergence. A whole entry or
  another member that disappeared is logged as not applied. Tested (`ModStateChangeTests`) on a tape built with an
  occasion 1 record and three change records; not yet seen in the game.
- **Checks the digest** at each room entry. The replay runs with saving off, so at each point where the game would save
  (`RunSaveManager.SaveRun`), the run's own `ToSave()` stands in for the file; the room entry's digest is computed from
  it with copies of the recorder's walker and rules (`ModSaveWalker.cs`, `ModStateCore.cs`: keep them in sync with
  Cairn Recorder). A difference is a divergence, with the first differing entry and saved-property names when a
  ModState record came before it. Not compared: a recorder `mod_state_exclude` list (the tape does not say which mods
  it named) and data mods inject at write time. Since 0.9.22 the replay log ends with how many digests were compared;
  a room entry the replay did not save on the way into is counted as not compared.

**Mod builds (0.9.26, Cairn E13 part A):** Cairn Recorder 0.4.0 writes each loaded mod's build in preamble key 30:
the first 16 bytes of SHA-256 of `<id>.dll` and `<id>.pck`, other DLLs loaded from the mod's folder, `affects_gameplay`
when false, and a summary of its Harmony patches (methods, how many outside UI code, digest); key 31 lists patches no
loaded mod owns, and session key 30 the inventory of a resumed game that differs. Playback computes the same for the
loaded mods (`LiveModBuilds.cs`, a copy of the recorder's `ModBuilds`; file hashes are taken once per launch in the
background) and compares them before the run starts (`ModBuildCheck.cs`, spgn-spec `design/mod-declared-data.md` 7.1):

| Recorded mod | Replay |
|---|---|
| loaded, same hashes | replays; the log says the builds match |
| loaded, other hash or version | warns: "recorded with build 1.99.0, dll ab12cd34, running build 1.99.0, dll 98ef7654" |
| not loaded, and it keeps run state on the tape (ModState) or patched game methods outside UI code | **refuses**; pressing **Replay anyway** replays without it |
| not loaded, and nothing on the tape needs it | warns |
| loaded now but not when recorded, and it affects gameplay | warns |

A mod whose manifest says `affects_gameplay: false` never refuses, and neither do BaseLib and its compatibility helper
(the mods that need them would be missing too). Recorders and replayers (Cairn, Spirebird Stats, Spire Codex) are not
compared. Once the replay's run has started, each mod's patch summary is compared with the recorded one, and key 31 by
Harmony owner: a difference warns that the mod's config or the other loaded mods may differ. A replay that starts from
a save after a resume compares against that session's inventory, and each later resume whose recording game had other
builds is listed. A session inventory with another number of mods cannot be matched to IDs (the session record has no
mods list), which the log says. Tapes without key 30 compare IDs and versions only. Builds are read only from the
preamble and session records: header keys 130 and 131, which Recorder 0.4.1 and earlier also wrote, were dropped from E13
and are ignored (0.9.27). Tested in `ModBuildCheckTests`, and
in the game (2026-12-04, headless, test environment `mod-builds`): the ARAM: Mayhem tape BC4CTTQ7JP0D logs "the 3
recorded mod(s) ... are loaded with the same builds" and no patch-summary warning, so the copied patch digests equal
the recorder's; a copy with ARAM's DLL hash altered logs "HextechRunes.dll 5528bf5c → aa28bf5c" and replays the same
way. The refusal and the Replay anyway button have not been pressed in a game.

**Unsupported mods:** some mods take the player's choices on screens of their own and leave nothing on the tape, so
their runs do not replay. [docs/UNSUPPORTED-MODS.md](docs/UNSUPPORTED-MODS.md) lists them with the reason (ARAM:
Mayhem, Auto-Anthonyology's Card Tinkering).

Tested (`ModStateTests`) on an ARAM: Mayhem 0.10.3 tape with a save and quit (BC4CTTQ7JP0D, in `tapes/e13-live/`):
Playback's digest of the save the game resumed from equals the recorded key 30, and the resume record equals that save.
In the game (2026-12-03, headless, test environment): the run-start record found ARAM's modifier with its 15 saved
properties already as recorded. The replay then stops at floor 1: ARAM's act-1 rune choice is made in the mod's own
screen, which leaves no record, so the replay has 2 relics where the recording has 4. So the room-entry digest has not
yet been compared in the game.

**Save and quit:** the game saves at room entry and when a combat ends. Records after the latest save point and
before the resume were undone in the real run, so the replay skips them and carries on without reloading.

## Spire Codex journals (best effort)
The tape list also shows Spire Codex replay journals (`%APPDATA%\SpireCodex\replays\SEED-START.jsonl`). The importer
reads `replay_version` 8 (Spire Codex mod v1.4.0) and 9 (v1.4.1) and rejects other versions with a message saying so.
Single-player only: a journal with `player_count` above 1 is rejected with a clear message (co-op and version 10 come
later). Journals are imported into the same replay script and run with the same Step, Play and Skip controls. The
importer reads the file format only; no Spire Codex code is used.

A journal drives the same decisions as a tape: map votes, card plays, end turn, potions, event and rest options,
reward claims, card rewards and skips, deck selections, treasure picks and the act change. It differs in two ways:
- **Fewer checkpoints.** Room entries, combat starts (encounter, 16 RNG counters, deck checksum), turn starts and
  combat ends are checked. There are no checksums, no HP, gold or potion anchors, and no per-boundary RNG outside
  combat starts.
- **References are resolved live.** Spire Codex names cards and creatures by its own instance IDs. A played card is
  found in hand by the deck card it was copied from (by deck position), or by card ID and upgrade. A target is the
  enemy with the recorded model at the same position among same-named enemies. Deck selections use the recorded
  index, checked against the recorded card ID. A combat card choice (for example from a Skill Potion) is matched by
  card ID because the journal does not list its options.

**Shop purchases, version 9.** A `buy` row names the entry: `entry_id` (the game's `MerchantEntry.Id`), `entry_class`,
kind, slot and card, relic or potion ID; a `buy_start` row is written when the purchase begins, before the card reward,
relic claim or deck selection it opens. The replayer buys the entry with that ID, checking class and model, then falls
back to kind and slot, then to model; a fallback is reported. Blitz offers (all priced 0) are told apart this way, so
the replay no longer pauses at a Blitz merchant. The purchase step sits at its `buy_start`, so it comes first.
Lord's Parasol buys a whole shop by itself (`ignore_cost` on `buy_start`, the only caller with that flag in v0.114);
those rows are notes, not inputs. Checked on N5WQALPVD6BR (models, kinds, prices and relic slots match the .spgn
tape), 9LJM56441HVB (22 Parasol buys, 5 player buys, in the tape's order) and G07J6XLRCB8N (9 Blitz buys, entry types
match the tape).

**Shop purchases, version 8** are written as `"kind": "other"` with only the price paid, at normal and Blitz merchants
alike. The replayer buys the one stocked entry at that price (the five buys on 3MJEV8H4U1DM match the .spgn tape's
prices). When several stocked entries share the price, as every Blitz entry does at 0, the replay pauses: buy the same
entry by hand and press **Skip**, and the card pick or relic claim it opens is then replayed. In-combat hand selections
and remove or transform selections follow the same path as the tested ones but have not been seen in a journal.

**Rows that are not player inputs** (found by checking every paired v9 journal against its .spgn tape, 33 runs):
- A card played again by an effect writes a second `play` row with `play_index` 1; it is a note.
- An event option that takes a potion (Stone of All Time, Ranwid) writes `potion_dropped` within milliseconds of the
  outcome; it is a note. A discard to make room for an event's potion comes seconds later and is replayed. The
  100 ms bound is inferred.
- Fairy in a Bottle writes `potion_start` just before an `end` row with reason `death`, then a header and a
  `resume`, and the combat goes on. The potion is a note, and nothing is undone: only a `left_run` end followed by a
  resume is a save and quit.
- A reload writes the saved room's `room` row again, and an event that starts a combat (Battleworn Dummy) writes a
  second `room` row for the same map point. Neither is a map vote.

**Gaps in v1.4.1 journals on v0.114 that the importer fills (inferred):**
- No `outcome` row for a treasure pick. The `relic` row names the treasure decision, so the pick comes from it.
- The player's `end_turn` row comes after end-of-turn effects, so a combat they win has none. With a Lightning orb
  passive after the turn's last play, the importer adds the end turn (N5WQALPVD6BR floor 24, matching the tape).
  Other effects leave no marker (an Ironclad block gain that Juggernaut turns into the kill, 0QMW9DE588F4). At a combat
  won in the player's turn with no end turn, the replayer waits 3 seconds; if the game is still on an idle player
  turn, it ends the turn and reports it.

**End of a won run:** after the last boss the game moves on with an act-change vote into the Architect's room; the
journal writes no act line there, so the importer adds it. Leaving after the Architect is the run's final exit, not a
save and quit, and a journal that reaches the Architect is reported as a victory (inferred; it has no victory marker).

**Blitz** (checked on 5N4GN1NF8L8Y; co-op on UKZK8EKNGQ67 from both sides, 0.9.11): the next act starts in its ancient's room with no map vote, and a potion
discarded to make room for a reward is replayed. A .spgn tape drives Blitz merchants too: it has no ShopBuy record
there, but its shop_purchase record names the entry type (for example `BlitzMerchantColorlessCardRewardEntry`).
Both recorders write a purchase after the reward it led to, so the scripts move each purchase in front of it.

Known false divergence: the journal captures combat-start RNG at a slightly different moment from the game's
combat set-up event. On YZG7Z1T6S8HN the floor-27 `monster_ai` counter reads one higher than the game's, even though
the .spgn tape of the same run (captured at set-up) matches the game.

## Building
```powershell
.\tools\build-cairn-sim.ps1   # Spire Mentor's engine as native\win-x64\cairn_sim.dll, static C runtime (needs Rust and MSVC; commit pinned in native\cairn-sim.lock)
.\tools\fetch-cairn-sim.ps1   # the CI's build of that DLL (replaces the line above), the Linux .so and the macOS .dylib (needs gh)
.\build.ps1 -RequireSim       # a release package must carry all three; without -RequireSim a missing one only warns
.\build.ps1 -Install          # Release build, package in content/CairnPlayback, ZIP in artifacts, install into the game
dotnet test tests/CairnPlayback.Tests
# v0.111 build: package in content/CairnPlayback-v0111 (generated), ZIP CairnPlayback-VERSION-v0111.zip
.\build.ps1 -GamePath 'C:\Games\Slay the Spire 2 v0.111.0' -GameTarget v0111
dotnet test tests/CairnPlayback.Tests "-p:Sts2Path=C:/Games/Slay the Spire 2 v0.111.0" -p:GameTarget=v0111
# before merging to main: build and test every target in GameVersions.props against sts2-envs\builds, one line each
powershell -ExecutionPolicy Bypass -File tools\check-all-targets.ps1   # about 25 s after a build, exit 1 on any failure
dotnet run --project tools/spgn-info -- <tape.spgn> --summary --records
dotnet run --project tools/spgn-info -- <journal.jsonl> --records   # a Spire Codex journal as a replay script
```
On Linux the projects build against the native Linux game (`data_sts2_linuxbsd_x86_64`), by default in Steam's
folder `~/.local/share/Steam/steamapps/common/Slay the Spire 2`; pass `-p:Sts2Path=...` for another copy, and
`-p:Sts2DataFolder=data_sts2_windows_x86_64` to build against a Windows copy of the game instead.

Tests read tapes from `tapes/` at the repository root (git-ignored). Copy tapes there; never point tests at
Spirebird's outbox. Tests whose tape is missing are skipped. `RunEndDeckCrcMatchesRunHistory` also needs the
matching run-history file copied as `tapes/<SEED>.run`. The Spire Codex tests need both recordings of a run: the
journal `tapes/SEED-START.jsonl` and its `.spgn` tape (v8: YZG7Z1T6S8HN, 5N4GN1NF8L8Y, 3MJEV8H4U1DM; v9: N5WQALPVD6BR,
9LJM56441HVB, G07J6XLRCB8N). `EveryPairedV9JournalMatchesItsTape` checks input counts for every single-player v9
journal in `tapes/` that has its tape beside it. The v0.114 decoding test needs the 9LJM56441HVB and N5WQALPVD6BR tapes.

### Game versions
`GameVersions.props` lists the game builds the mod compiles for, oldest first, as major.minor
(`<Sts2GameVersions>0.111;0.113;0.114</Sts2GameVersions>`). A build is listed only when the game changed something the mod has
to handle. Both projects and `build.ps1` read this list; nothing else names the versions.
- `GameTarget` is the version without its dot (`v0111`, `v0113`, `v0114`). It defaults to the newest entry; any other value fails
  the build.
- Building for a target defines one flag per listed build up to and including it: `v0114` defines `STS2_0111_OR_LATER`,
  `STS2_0113_OR_LATER` and `STS2_0114_OR_LATER`; `v0111` defines only `STS2_0111_OR_LATER`.
- Code for something a build introduced goes under that build's flag, `#if STS2_0113_OR_LATER`, and the older fallback
  under `#else` or `#if !STS2_0113_OR_LATER`. The flag stays on for every later build, so later versions need no edits.
- `GameBuild.Target` (the major.minor the DLL accepts at load) comes from the target, as assembly metadata.
- The newest target builds into `bin/Release` and packages `content/CairnPlayback`, whose manifest `min_game_version`
  must be that version (`build.ps1` checks). Older targets build into `bin/Release-vMMMM` and get a generated
  `content/CairnPlayback-vMMMM` with `min_game_version` set to that version.
- v0.113 (any 0.113 patch, checked on 0.113.1) is v0.114 without the treasure pick round index: everything else that
  v0.114 has over v0.111 compiled unchanged against v0.113.1, so it sits under `STS2_0113_OR_LATER`.

To add a game build, for example 0.115: append it (`0.111;0.113;0.114;0.115`), set `min_game_version` in
`content/CairnPlayback/CairnPlayback.json` to `0.115.0`, and put what 0.115 changed under `#if STS2_0115_OR_LATER`.
The previous newest build becomes `-GameTarget v0114`, built against a copy of that game.

## Layout
- `src/Spgn`: standalone tape reader (no game dependency): container, CBOR, typed records, net-ID table, deck CRC, replay script.
  `src/Spgn/Codex`: Spire Codex journal reader and script builder.
- `src/CairnPlayback`: the mod. Payload decoding (`TapeDecoding.cs`), run setup, controller, UI driver, Spire Codex
  driver (`CodexDriver.cs`), overlay, tape browser.
- `tests/CairnPlayback.Tests`: reader tests, Spire Codex importer tests against the .spgn tape of the same run, co-op tape
  tests (`CoopTapeTests`: XR89EH8MLT1J, 4G3Q4R4AM4TA, ULVJWWA3VLAL; `CoopReplayTests`: run A and run D, both sides, in `tapes/coop/`), producer tests (`ProducerTests`), and decoding tests against the installed `sts2.dll`.
- `tools/spgn-info`: command-line tape and journal inspector.
- `docs/`: format notes, the step-back and old-build plan, and the co-op replay plan (`COOP-PLAN.md`).

## Credits
Seek by simulation uses Spire Mentor's engine (MIT, Thomas Friedel; built from the jacobmetrick/spire-mentor fork, see `native/` and `tools/build-cairn-sim.ps1`). Its license text ships as `LICENSE-spire-mentor.txt` next to the engine libraries.

The format description comes from studying Spirebird Stats tapes (no Spirebird code is included; Spirebird has no license).
The approach to driving rooms and screens follows the game's own AutoSlay bot. RunReplays (MIT, boardengineer)
and FasterSL were read as prior art; no code was copied from either.

**For other mods (0.9.10):** `CairnPlayback.PlaybackStatus` tells a recorder whether a replay drives the current run (`IsReplaying`) and raises `HandedOff(tapePath, lastRecordIndex, reason)` when a single-player replay ends with the run still going (the player took over, or an in-progress tape reached its resume point). It uses plain types so it can be read by reflection.
