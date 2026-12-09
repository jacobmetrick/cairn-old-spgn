# Plan: stepping backwards and old game builds

Status on 2026-11-27: neither is built. Version 0.5.0 replays forwards only, on the installed build (v0.114.0).
This note records the design so the forward replayer does not close either door.
**Confirmed** means checked against the game code (v0.113.0 decompile) or real tapes; **inferred** means reasoned but not tested.

## 1. Stepping backwards

### What we need
"Back one step" means showing the game exactly as it was before the previous recorded decision.
The game has no undo, so going back means restoring an earlier state and replaying forwards to the target.

### Building blocks the game already has (confirmed)
- `RunManager.ToSave(...)` produces a full `SerializableRun` at any point. `CombatReplayWriter.RecordInitialState(ToSave(null))` already does this at every room entry (`RunManager.cs:982-985, 1240-1243`).
- `RunState.FromSerializable(save)` plus `RunManager.SetUpSavedSingleplayer(state, save)` and `NGame.LoadRun(state, preFinishedRoom)` load a run from that snapshot. This is the normal "continue run" path, and it restarts the room from its entry, the same as a resume after save and exit.
- `RunManager.CleanUp()` tears the current run down before loading another.

### Design
1. **Checkpoints at room entry.** In the replay controller's `RoomEntered` handler, call `RunManager.Instance.ToSave(null)` and keep it in memory with the record index and the replayer's cursor state: the boundary counters, the observed-action cursor and the snapshot lists. Never write it to the profile's `saves/` folder. About 50 rooms per run fit easily in memory.
2. **Back within a room.** Reload the room's checkpoint, then fast-forward to the target decision. Fast-forward means autoplay with the game speed raised (`Engine.TimeScale`, as FasterSL does, adaptive up to about 10x) and the overlay hidden until the target is reached.
3. **Back across rooms.** Same, starting from the previous room's checkpoint.
4. **Cursor bookkeeping.** `ReplayController` keeps all position state in plain fields (`Cursor`, `_consumedBoundaries`, `_observedActionCursor`, `_snapshots`, `_preExecuted`). A checkpoint copies them, and restoring sets them back. The script and the decoded payloads never change, so restoring is cheap.
5. **Combat-only shortcut (optional).** Inside a combat, the game's own `CombatReplay` path (`RunManager.SetUpReplay`, `NetReplayGameService`) can replay from a room snapshot without UI clicks. That is the same mechanism FasterSL uses to rewind a turn.
   The Rewind mod (Nexus 211, v0.26.21) rewinds turns this way too, but without `SetUpReplay`. It loads the room-entry save as a normal single-player run, then re-enqueues the recorded `GameAction`s. See section 4 and `C:\Users\jacob\Development\mod-research\rewind\FINDINGS.md`.

### Risks
- **Inferred:** loading a snapshot through `SetUpSavedSingleplayer` calls `SaveManager.IncrementNumReloads`. That touches the profile's save bookkeeping. The replay must use a path that skips it: call `InitializeShared` and `InitializeSavedRun` via reflection, or patch `IncrementNumReloads` while a replay is active.
- Spirebird, when loaded, will treat each reload as a resumed session of the replay run and write it to its own tape.
- RNG after reload matches the original only when the room is fully deterministic from its entry save. The tapes' own save-and-resume sessions suggest it is (FNLLXR25XG54 resumes mid-combat), but this is unverified.

## 2. Old game builds

### Why
Spirebird tapes on disk are v0.111.0 (commit `41cef1ea`), recent SpgnRecorder tapes and Spire Codex journals are v0.113.1 or v0.114.0, and the installed game is v0.114.0. Balance and content changes make a replay diverge. That is expected, and it is what the divergence report shows. A faithful replay needs the recording build.

### What a tape gives us (confirmed)
- Header `GameVersion` and `GitCommit` name the build exactly.
- Its own net-ID table, so payloads decode under the tape's vocabulary on any build (this repo's `TapeIdScope`; tested on three tapes).
- The recording build's `ModelIdHash`, for checking that the loaded content matches.

### Getting the build
- Done (2026-12-02): every build from v0.96.1 to v0.114.0 is archived on the user's server, and the `sts2-envs` test
  environments fetch one per version (`sts2env.ps1 fetch v0.111.0`). The notes below are how they were obtained.
- There is no official legacy branch. Old builds come from Steam depot manifests: `download_depot 2868840 2868841 <manifestId>` in the Steam console, or DepotDownloader with the user's own login.
- The manifest ID for v0.111.0 must be looked up, for example on SteamDB's depot history for 2868841. Downloading needs the user's Steam login and their decision; the replayer must never do it by itself.
- Install the old build in a separate folder, never over the live install. Steam must not update it: run it outside the Steam library or with offline mode.

### Making the mod run on it (v0.111 build done, 2026-12-02)
- `build.ps1 -GameTarget v0111 -GamePath <v0.111.0 copy>` builds a separate DLL (flag `STS2_0111_OR_LATER` only, no `STS2_0114_OR_LATER`; own bin/obj, package
  `content/CairnPlayback-v0111`). Every per-version call is in `src/CairnPlayback/GameBuild.cs`. At load the mod
  compares its target with `release_info.json`'s version (major.minor) and patches nothing on another build.
- Confirmed from the decompiled v0.111.0 `sts2.dll` (and fixed through `GameBuild`): no `MerchantSynchronizer`
  (inventories are on `MerchantRoom.Inventories`, the shop buys through `MerchantEntry.OnTryPurchaseWrapper`, card
  removal through its own three-argument version, with no network message and no in-flight flag); no
  `MapSelectionSynchronizer.OnLocalPlayerVotedFor` (the map screen queues `VoteForMapCoordAction` itself); no
  `NetPickRelicAction.roundIndex`; no Blitz or Dread (`GameMode.Custom` is 3 instead of a custom flag); selectors on
  `CardSelectCmd` (`UseSelector(…, localOnly: true)`) instead of `RunManager.CardSelectorStack`; no
  `RunManager.HasRunEnded` or `Proceed`; `NGame.StartNewSingleplayerRun` builds the player itself from the profile's
  unlocks (the v0.111 build repeats its steps with the tape's unlocks); `CrystalSphereMinigame.Owner` is private.
- Checked by name against the v0.111.0 decompile: every string-named Harmony patch and reflected member. Missing there,
  and handled: `TreasureRoomRelicSynchronizer._currentRound`, `MerchantInventory._purchaseInFlight`. The other patched
  methods have the same signatures (`RunManager.OnEnded` returns `SerializableRun` instead of a progress result; the
  patch does not read it).
- Not supported on the v0.111 build: a teammate's shop purchase in a co-op replay (v0.111 has no purchase message), and
  Blitz. Spirebird co-op tapes are refused anyway.
- `RunSetup.MapGameMode` handles the v0.111 game-mode numbering of tapes.
- Still to do: compare the tape's `ModelIdHash` with the running build at load.
- Replay gaps found by the v0.111.0 Spirebird tapes, fixed in shared code (both builds): a shop card removal opened
  and cancelled (an empty deck choice with no removal purchase after it); Tiny Mailbox's potion claims, written before
  the HEAL rest option that offers them; map votes after a resume, whose recorded map generation count is lower than
  the replay's (the game dropped them, and each floor waited 8 s for the fallback); the Fake Merchant event's shop,
  which is in an event room; Cauldron's potion claims, written before the shop purchase that offers them (28_09 floor
  36).
- A fast-forward skips the Punch Off event's punching animation (`PunchOff.PunchEachOther`, effects only). In Instant
  fast mode it spawned effects every frame; one unattended check logged "Handle is not initialized" from it and then
  died with an access violation in GXJ8RA5EJAU1 (the link between the two is inferred). Another check died silently
  in 26_10_2026_1P with no Punch Off in its log; its cause is unknown, and the tape replayed clean on the next pass.
- Several card rewards on one rewards screen (Q2KTXBGM3L8N floor 46: Prayer Wheel's second reward). Confirmed in the
  v0.111.0 decompile (`CardReward.OnSelect`, `CardRewardAlternative.Generate`): each answer on a card reward screen is
  an index choice (a card, or alternative `cardCount + i`: Skip first when allowed, then Reroll, then Pael's Wing's
  Sacrifice), Skip closes the screen without completing the reward, Reroll keeps it up, and the claim is written only
  when the reward completes. So choices 77 [4], 78 [3], 79 [2] before the CLOAK_OF_STARS claim can belong to two
  rewards. The replay opened the reward holding CLOAK each time and took BLACK_HOLE twice. Now `CardRewardPlan` picks
  the reward whose card counts and alternatives explain every choice and claim up to the next other input, and the
  look-ahead opens that one. Seen in the fixed replay: reward 1 offered HEGEMONY, DEVASTATE, CLOAK_OF_STARS,
  BLACK_HOLE and reward 2 COLLISION_COURSE, PATTER, BLACK_HOLE, so [4] was reward 1's Skip, [3] reward 2's Skip, [2]
  CLOAK and then reward 2's BLACK_HOLE; the tape replays clean on v0.111.0. Inferred: the fourth card is Lasting Candy's
  extra Power card.
- Pael's Wing's Sacrifice completes a card reward but writes no claim (0.9.101). Seen on tapes: LB8XDS1UKDKM sacrifices
  with [4] nine times and none is followed by a claim; Skip [3] is followed by a `Card skipped` claim. `CardRewardPlan`
  expected a claim after a Sacrifice, so on 04_10_2026_1P floor 19 (two card rewards: choice 34 [4], choice 35 [2],
  claim SIDESTEP) no assignment fit, and the look-ahead opened the reward holding SIDESTEP for [4]. That sacrificed it,
  and [2] took SNAKEBITE from the other reward. The deck differed from the floor-19 exit (#1206), and the replay got
  stuck at #1303, whose card reward lacked BULLET_TIME. Now the plan takes a Sacrifice as complete with no claim, and
  still accepts one after it. Skips and Sacrifices alone can fit several ways: floor 35 has three card rewards and
  choices [4] [3] [4] [3] [5] [4] with no claim. The plan sacrificed two, and Pael's Wing's `RewardsSacrificed`
  (saved, a relic every second Sacrifice) then differed at the next fight's start (#2434), one relic short from floor
  36. The game writes a skipped card claim after the map vote for each card reward still incomplete when the player
  leaves (LB8XDS1UKDKM floor 15: [3], the vote, then `Card skipped`). So the plan now counts those claims up to the
  room's exit and prefers an assignment that leaves that many incomplete. Floor 35 had none, so all three were
  sacrificed. With both changes 04_10_2026_1P replays clean from its start on v0.111.0, 1385/1385.
- Inputs wait for the act being entered to finish (0.9.102). Confirmed in the v0.114.0 decompile:
  `RunManager.EnterAct` opens the new act's map and raises `ActEntered`, then awaits the fade-in, and only then runs
  `Hook.AfterActEntered`; Dread (`DreadRunModel.AfterActEntered`) adds Ascender's Bane to every deck there from act 2
  on. The replay sent the first map vote of act 2 as soon as the map was open, before the hook, so the floor-17 room
  exit of that vote was checked without the Bane (TP82NXS6L4Y2 #512: deck checksum 65144411, the same as at the boss
  room's exit #507, against the recorded 98C28653). `ActEntry` tracks `EnterAct` until its task completes, and every
  input (not a mod screen's pick, and not when a screen waits for one: a hook can open it) waits for it, 20 s at most.
  TP82NXS6L4Y2 now replays clean to its resume point on v0.114.0, 162/162, with the Bane logged before the vote.
- WY8S4RELNUH2 replays clean on v0.111.0 with the change below (13 relics at the floor-34 exit).
- An Ancient event's option before a save and exit stands (WY8S4RELNUH2 floor 34, Tanx's WAR_HAMMER). Confirmed in
  the v0.111.0 decompile: `EventRoom.OnEventStateChanged` saves the run, as a pre-finished room, when an
  `AncientEventModel` finishes; a reload opens it on the DONE page with the relics from that save. Other events save
  only on the map move into them (`RunManager.EnterMapPointInternal`), and Save and Quit writes nothing. Tanx is an
  Ancient and `RelicOption` finishes it. `ReplayScript.KeptEventOptions` keeps the records between an event room's entry
  and the session when the resume echoes the same event room and no event option follows before the room exit (the
  tape does not say which events are Ancients); GF3JAA623YPV floor 10 (options recorded again) stays discarded.

### Modded tapes
Tapes recorded with Ultimate Custom Run (for example REWZXLEPV5VT, model hash 2938043763) need the same UCR version loaded, because the modifier IDs (`HEADSTART`, `CARD_SWARM`…) only exist there. The tape stores mod versions but no DLL hash, so the right UCR build has to be picked by version string from UCR's git history.

## 3. Smaller follow-ups found while building 0.1.0
- Compare checksum records (kind 7) against the game's `ChecksumTracker` and diff the recorded `NetFullCombatState` against the live combat state. That gives per-action divergence instead of per-boundary. It needs the tracker enabled in single-player and the same ID-table swap for decoding.
- Crystal Sphere clicks were added in 0.2.0 and relic choices (the `NChooseARelicSelection` screen) in 0.3.0. Neither v0.111.0 nor v0.113.0 calls `RelicSelectCmd` itself; the screen is used by mods such as Ultimate Custom Run's Headstart.
- Multiplayer tapes were rejected until 0.7.0; Cairn Recorder co-op tapes now replay (`docs/COOP-PLAN.md`).
- 0.4.0 imports Spire Codex v8 journals (best effort; see the README). A side-by-side diff (replay the .spgn tape and
  the journal of the same run and compare per step) is not built; the tests compare the two scripts offline instead.
  Shop purchases from a journal are not driven yet: no test journal contains one.
- 0.4.0 also fixed two .spgn replay gaps found on YZG7Z1T6S8HN: a save and quit on the rewards screen no longer
  discards the combat before it (the game also saves when a combat ends), and a Smith opened and cancelled at a rest
  site (an empty card choice with only a kind-10 rest record) is replayed as open, cancel, then the final option.

## 4. Fast seek (0.9.0, built 2026-11-30; not yet run in the game)

Asked for: replay a tape from the start exactly as played, as fast as the game can go, then play normally from a
chosen point; ideally headless, and in bulk to check many tapes unattended.

What the v0.114.0 game offers (confirmed by reading the decompile; not yet measured):
- `FastModeType.Instant` (`SaveManager.Instance.PrefsSave.FastMode`): `Cmd.Wait` and `Cmd.CustomScaledWait`, the waits
  of nearly every command, return at once; transitions, map travel, creature and effect timings read it too. Its other
  readers only change effect durations and one attack delay (Slice): no game logic, no random draw. `NGame` turns
  Instant into Fast at every launch, so the settings never offer it.
- `NonInteractiveMode` (the AutoSlayer's switch, also on under `TestMode`): skips waits and sounds, but also changes
  how `ActionExecutor` runs actions and makes `GameAction` throw on a cancelled action it otherwise only logs (seen in
  co-op replays). Not used.
- `TestMode`: picks rewards and card selections by itself (`RewardsSet.Offer`, `CardSelectCmd`). Not used.
- Godot: `Engine.TimeScale` speeds up tweens, timers and animations; `Engine.MaxFps = 0` and vsync off uncap the
  frame rate, which matters because the replay waits frame by frame. `--headless` runs without a display; the game
  already detects it (`SentryService`, `ViewportCapture`, `NBackgroundModeHandler`).

Built (0.9.0): the tape list's "Fast-forward to floor" (0 = from the start). The replay then runs without its own
pacing, with fast mode Instant, game time x4 and the frame rate uncapped (`FastSeek`), and pauses before the first
decision on that floor with the player's settings restored. Pausing ends a seek where it is; so do getting stuck, the
tape ending and leaving the replay. Every boundary is still checked, so a seek that changed the run would show
divergences. If the game saves its preferences during a seek, it saves the player's own fast mode (`PrefsGuard`).

Next, once a seek is shown to stay clean and the speed-up is measured: headless and bulk checks (start the game with
a tape list on the command line, replay each at seek speed to its end, write one summary line per tape, quit).

First fast-forward in the game (0.9.0, 0VSKKWZQY9D2 to floor 48): every boundary matched except each won combat's
end, where player RNG Rewards was one combat's worth of rolls ahead (73 for a recorded 60, and 73 again at the next
combat end). The combat screen rolls the rewards on `CombatManager.CombatWon` after its victory animation; with fast
mode Instant there is no wait, so the rolls come before `CombatEnded`, where the recorders write the combat end and
the replay took its snapshot. The run itself was identical. 0.9.1 captures a won combat's end at `CombatWon` (the
replay subscribes before the combat screen does), a lost one at `CombatEnded`.

Second try (0.9.1): no divergence through step 351 (floor 33, 60 s), then it stopped silently at step 352. Step 350
played Acrobatics, step 351 answered its card choice, and step 352 played Bounce before the game had resumed
Acrobatics; the game drops a card played while another of that player's actions waits on a choice. Since 0.7.11 the
local choice pauses the action as a screen does, and at normal speed the pause between steps hid the race. 0.9.2 waits
before a card play until none of that player's actions is paused for a choice or waiting to run again, and reports a
card play the game never runs instead of stopping silently.

Third try (0.9.2): 0VSKKWZQY9D2 fast-forwarded to floor 48 (step 621 of 701) in 74.5 s with no divergence; a normal
replay takes about 12.5 minutes to get there, so about 10x.

Unattended checks (0.9.3, `BulkCheck`): start the game with `--cairn-check PATH` (a tape, a Spire Codex journal, a
folder of them, or several separated by `;`), optionally with Godot's `--headless`. From the main menu each recording is
copied into the mod's folder and replayed to its end as a fast-forward with game time x4 (x10 ran the game out of memory, see below), the replay's own real-time
waits cut to a frame, and every check on; a stuck recording is recorded as stuck instead of waiting. One line per
recording (result, steps, seconds, file, first divergence or reason) goes to `cairn-playback/checks/check-TIME.txt`,
then the game quits. The test environment runs it with `.\sts2env.ps1 check PATH [-Headless]` (single-player data).
Not yet run.

First check (0.9.3, windowed, game time x10): the game ran out of memory at 0VSKKWZQY9D2 step 583. `NCardTrail`
(the trail behind a flying card) adds points along the distance its card moved since the last frame; a huge or
infinite jump never ends that loop. It then logged the allocation failure millions of times (the log grew by about
6 MB/s) and was closed. 0.9.4 skips card trails during any fast-forward (they are only drawn) and checks at game time
x4, the speed already shown clean.

Second check (0.9.4, windowed, x4): all three clean. 0VSKKWZQY9D2 701 steps in 158.6 s, run D (host) 87 in 12.2 s, run A
(host) 210 in 22.3 s, 198 s in all (a normal replay of the three takes about 21 minutes). The window was in the
background, where the game caps itself at 30 frames a second (`NBackgroundModeHandler`); 0.9.5 keeps the frame rate
uncapped during a fast-forward. A headless game skips that handler.

Third check (0.9.5, headless, x4): all three clean in 93.8 s: 0VSKKWZQY9D2 701 steps in 71.2 s (about 12x a normal
replay's 14 minutes), run D (host) 87 in 6.3 s, run A (host) 210 in 12.3 s. The game quit by itself afterwards.
Still to try: a folder of many tapes, tapes that diverge or get stuck (to see those result lines), and a co-op tape
watched as another player in check mode (not offered yet: a check replays from the recording player's view).

0.9.6, after the UndoAndRedo mod's replay notes (luojiesi/SLS2Mods, v0.107.1), each checked against v0.114.0:
- Hand cards snap to their place during a fast-forward. `NHandCardHolder.AnimPosition`, `AnimAngle` and `AnimScale`
  step by `Lerp(target, delta * k)` (k = 7, 10, 8) with no limit on the weight; past a weight of 2 each frame
  overshoots further, and the card flies off towards infinity. That is very likely what fed the card trail its
  endless jump at x10. Checks go back to game time x10 to test it (trails stay off).
- The room fade-in takes the game's Fast path during a fast-forward: with Instant, `NTransition.RoomFadeIn` still
  plays the full 0.8 s fade plus 0.2 s, and room entry waits for it.
- Not taken: skipping `PreloadManager.LoadRoomCombatAssets`. It is safe in a full run (an asset not preloaded is
  loaded on the spot, with an "Asset not cached" warning), but the preload is also what unloads the previous rooms'
  assets and collects garbage, so a 48-floor run would keep every room's assets. Measure first.
- Every replay now compares the game's state checksum after each action (`ChecksumTracker.ChecksumGenerated`) with
  the tape's kind-7 records, by order with the descriptions keeping them in step (`ChecksumCheck`). The first differing
  checksum is a divergence at that exact action; the log ends with how many were compared and how many differ.

Fourth check (0.9.6, headless, x10): no memory error with hand cards snapped (and trails off). 0VSKKWZQY9D2 clean in
77.5 s with all 862 state checksums equal; at x4 it took 71.2 s, so game speed no longer limits a headless check (the
replay's own per-step work and the game's frames do), and checks go back to x4. Run D (host) 5.7 s and run A (host)
9.8 s passed every boundary check, but checksums differed from the first turn of the fight after a resume: run D 12 of
69 from record #205 (its only resume, mid-combat), run A 1 of 156 at #483 (its second resume, into a fight; after its
first resume, into an event room, all matched). A resumed game reloads its save and rebuilds the room; the replay never
reloads. Inferred: the full combat state includes bookkeeping that a reload restarts. 0.9.7 compares checksums up to
a tape's first resume and logs how many after it were not compared.

Fifth check (0.9.7, headless, x4): all three clean in 104.8 s. Checksums: 0VSKKWZQY9D2 862 of 862 equal, run D 57 of
57 (13 after its resume not compared), run A 155 of 155 (1 after its second resume not compared). 0.9.8 only stops the
checksum summary from being logged twice.

**0.9.55: checksums after resumes are compared too** (`ResumeReload`). Confirmed: a resume sets the run up again with
new synchronizers (`RunManager.InitializeShared`), so the next action, hook, choice and reward set IDs restart at 0, and
a loaded run has no player combat state; all are in `NetFullCombatState`. The bookkeeping inferred above was these
counters. Found by searching, at each differing checksum, the counter values that give the recorded checksum (the
checksum is XxHash32 of the serialized state). The replay now resets the live game's counters as a reload leaves them:

- at the first record it runs after the resume (past the echoed boundaries and checksums), and outside a fight it
  drops each player's combat state;
- for a resume into a fight, earlier: when the live game sets that fight up (`CombatSetUp`, matched by the save point's
  floor), because the replay entered the room before the resume and the fight's first checksum comes before it;
- for the reward synchronizer, the finished set IDs are cleared and the sets still open are numbered from 0. A combat-end
  save's reload offers its rewards again as set 0. Resetting only the next ID made the synchronizer refuse to finish a
  set whose ID it had finished before, and the rewards screen never closed (bisected on F93W0Y8BBTWQ);
- a choice the game settles itself is not counted at the reset: the live game reserves that ID when it settles it;
- the replay's own count of teammates' choice IDs restarts too (0HMKWXD21573).

Check (headless, sts2-envs `resume-cksum` and `resume-cksum-111`, 2026-12-06), every tape with a resume:
v0.114.0, 12 tapes, 15 replays (co-op from both seats): 7,834 checksums compared, 1 differs. The one is 9LJM56441HVB
#2073, the rest-site exit after the Battleworn Dummy event fight: the recording left the player's turn number at 4, the
replay at 3 (found by the same search). It is not resume-related: combat state is rebuilt at each fight. All 15 replay to
the end. MTL5GLDY9GEF (co-op without per-player states) and 4B4ZBNTFM1FB (Downfall) are refused as before.
v0.111.0 Spirebird, 20 tapes (3 more refused for their modifiers): 20,227 compared, 57 differ, all on LND1ENVLW35P, from
#2043 (a play of CARD.OVERCLOCK), before its only resume (#2177), so already compared up to 0.9.54; not investigated.
All 20 replay to the end.
v0.113.1 (0.9.57, the new `-GameTarget v0113` build; sts2-envs `v0113-check`), all 33 SpgnRecorder tapes, 11 with
resumes (17 resume resets): 21,086 checksums compared, 1 differs; 29 replay to the end clean. Not clean:
YZG7Z1T6S8HN #409, the Sunken Statue exit (GRAB_SWORD) 11 records after a resume into combat-end rewards (#398), one
checksum, the next ones agree; 1A8YABBLN28H #444 (Blitz, before its resumes), "the previous purchase never finished"
after a Blitz enchanted card reward entry and its card choice; EJQXA03K2YT8 #1182 (Blitz, after its resumes), a
Blitz potion reward not on screen after a card upgrade entry and its deck choice; 1AXWQUHUDX2Z #70, a debug session
(a relic from nowhere), a tape limitation. Fixed since (0.9.64-0.9.65):
- YZG7: a combat-end save reloads into the finished combat room, which gives each player a fresh combat state
  (`CombatRoom.StartPreFinishedCombat` calls `Player.ResetCombatState`, turn 1); Playback had cleared it to none
  (turn 0). Found with the repro env `v0113-yzg7-repro`: rebuilding the replay's recorded state bytes and changing
  one field at a time, only turn number 1 gives the recorded checksum. `ResumeReload` now resets it in a finished
  combat room. Rechecked: the 11 v0.113.1 resume tapes (8,059 checksums) and 5 v0.114 resume tapes (6 replays,
  3,681 checksums), all 0 differ, all to the end.
- 1A8Y: a skipped card reward leaves the purchase's rewards screen open, so the purchase never ends; the player left
  it with its button. Before the next purchase the replay now leaves that screen. EJQX: a potion discarded between a
  Potions entry's claims stopped the purchase moving in front of them; discards count as purchase effects. All six
  v0.113.1 Blitz tapes (2,907 checksums) and two v0.114 Blitz tapes replay clean.
- Seek by simulation on v0.113.1: engine 1600be78 (fork `cairn/modifiers`) checks a tape's build with its version
  parser, so v0.113.1 plays as its v0.113.0 model. Four v0.113.1 tapes sought to floor 12 and replayed clean from
  the engine's save (2,139 checksums).
- `ModStateTests.LiveTapeAndSaveAgreeWithPlaybacksDigest` failed on the v0111 build since it was added (0.9.21, same
  digests): it walks a v0.114 save with the build's game types. Skipped on v0.111 now.
A creature's combat ID in a checksum's description (`#C279`) is now ignored when matching records, like object hashes.

**0.9.61: the two checksum differences left after 0.9.55.** Each was found from the replay's own state dump (a Spirebird
repro tape of the replay, decoded with tape-convert `TAPE_CONVERT_RAW=1`) and by searching the field value that gives the
recorded XxHash32.

- **9LJM56441HVB #2073 (turn number 4 recorded, 3 replayed): fixed in Playback** (`CombatEndOrder.cs`). Confirmed in the
  decompiled v0.114.0 code: the Battleworn Dummy escapes at the enemy turn's end (`AfterSideTurnEnd`), `CheckWinCondition`
  runs `EndCombatInternal`, which sets `IsInProgress` false, so `EndEnemyTurn` then runs `SwitchSides` and the turn
  number becomes 4. That needs `EndCombatInternal` to get past `CombatWon`. A fight without rewards proceeds from
  `NCombatUi.OnCombatWon` through `ProceedWithoutRewards`: `Cmd.Wait(1f)`, then the event resumes and
  `CombatManager.Reset` drops the combat. Under Instant fast mode or `NonInteractiveMode` (a fast-forward, a headless
  check) that wait is skipped, the room proceeds inside `CombatWon`, and neither `CombatEnded` nor `SwitchSides` runs.
  This was also why the replay never saw `CombatEnded` for these fights (the fallback `EndWonCombatWithoutEndedEvent`).
  Now, in a replay whose game skips that wait, the room proceeds a frame later, unless the tape says the recording's game
  was at Instant too (E12 key 28.1). Generic: any fight without rewards, no event named. 9LJM56441HVB: 917 of 917
  checksums equal (was 916), and the fallback no longer fires.
- **LND1ENVLW35P #2043-#2155 (57 differences): the tape, not Playback; not fixed.** Confirmed: the recorded checksum at
  #2043 is the replay's state with `lastExecutedActionId` 816 instead of 814 (every other field equal), and every
  difference is an action checksum of that one fight (floor 46). The rest-site exit (#2171) and the boss fight after the
  resume match again (no action ID in them, or reset by the resume). The previous fight ended on a quick chain of
  OVERCLOCK plays (#2029). `ActionQueueSet.EnqueueWithoutSynchronizing` gives an action its ID before checking whether
  to cancel it, and actions still queued when a combat ends are cancelled. Inferred: two card plays were queued after
  the killing one and cancelled; the Spirebird tape has executed actions only, so the replay cannot know those two IDs
  were taken. A recorder that wrote cancelled actions (or the ID at each action) would close this.

Check (headless, sts2-envs `reg0957-114` and `reg0957-111`, 2026-12-06), the same sets as 0.9.55: v0.114.0, 15 replays
of 13 tapes: 7,834 checksums compared, **0 differ** (was 1), all clean to the end, MTL5GLDY9GEF refused as before.
v0.111.0 Spirebird, 20 tapes: 21,263 compared, 57 differ, all LND1ENVLW35P as above; all 20 replay to the end, 3 refused
for their modifiers as before. Unit tests: 282 passed.

**0.9.73: cancelled actions' IDs (spgn-spec E18, Cairn Recorder 0.5.4).** Follow-up to LND1ENVLW35P above.
Confirmed in the decompiled v0.111.0, v0.113.1 and v0.114.0 `ActionQueueSet`: an action gets its ID before the queue
decides to cancel it (a card play during a choice that cancels card plays, a player's action after their turn ended, a
combat action after the combat ended), and queued actions are cancelled later too (`CombatEnded`, end of turn). Cairn
Recorder up to 0.5.3 wrote the game's ID on every action that ran (E4, E5) but nothing for a cancelled one, so Cairn tapes
had the same gap as Spirebird's, only visible as a missing ID. A scan of 23 Cairn tapes (v0.114.0, recorder 0.1.0 to
0.5.3) found no such gap: every missing ID is a resume's (`action_resumed` count), so no existing tape shows a
cancellation. Recorder 0.5.4 writes aux `action_cancelled` (key 8 the ID, key 10 the action type, key 4 the class name)
for an action cancelled before it ran (`GameAction.BeforeCancelled`, unsubscribed when the action starts). Playback skips
those IDs while it replays (`CancelledActionIds`: a prefix on `EnqueueWithoutSynchronizing` and
`ResumeActionWithoutSynchronizing`, the two callers of `GetAndIncrementActionId`, which is small enough to be inlined),
per tape session; a resume reset switches to the next session's IDs. `RunCounters` already counts the ID through aux key
8. Not yet checked on a played tape: that needs a run that ends a fight with card plays still queued, recorded on 0.5.4.

Where a check's time goes (0.9.9, headless, x4). Each replay log now ends with per-step timings: by kind of step, the
slowest steps, and per 100 steps the frames, garbage collection, managed heap and scene nodes (`StepTimings`).
Confirmed, from two headless runs:
- Steps take few frames: a card play 2.6 on average, a turn start 4.6, a combat start 18.6. Few of those frames are
  spent waiting on game time.
- The frames themselves are slow with no window: 0VSKKWZQY9D2 averaged 17-22 ms a frame (3,400 frames in 59-75 s),
  the shorter co-op tapes 10-13 ms. Single frames reach 0.5-0.9 s (combat starts, room entries, some card plays).
- Garbage collection paused the game 6.4 s of 59 s on 0VSKKWZQY9D2 (56 gen-2 collections, about one a second), 1.6 s
  of 10 s on GF3JAA623YPV.
- Nothing piles up: scene nodes stay at 3,300-5,600 and the managed heap at 95-130 MB through the run; act 1 had the
  slowest frames (27-35 ms), act 3 the fastest (9-16 ms).
- Run-to-run spread is large: the same tape took 82.4 s and 66.4 s.

Inferred: a check is bound by the work done in each frame (game logic, the replay's checks, garbage collection), not
by game time, which is why x10 was no faster than x4. UndoAndRedo's x25 replays one fight from a saved room with
`NonInteractiveMode`, so it does far less work per replayed action. Not yet known: what fills a 17 ms frame with no
rendering; a CPU profile of a check (for example `dotnet-trace`) would show it.

The Rewind mod and its co-op companion QuickLink (Nexus 211 and 280, decompiled 2026-12-02) are described in
`C:\Users\jacob\Development\mod-research\rewind\FINDINGS.md`, which ends with ideas for this replayer. In short:
- Rewind rebuilds the room from its entry save and replays this combat's actions up to the target turn. It never
  replays the run from its start.
- It uses no `NonInteractiveMode` and no Instant fast mode, and keeps game time at 5 to 10x.
- About eight Harmony patches skip animations during its replay. Instant mode here already covers its
  `Cmd.CustomScaledWait` stub, and card trails are already off. Not taken yet: `skipCardPileVisuals` forced on
  `CardCmd.AutoPlay` and `CardModel.OnPlayWrapper`, `AddDuringManualCardPlay` snapped, and `AnimMultiCardPlay` and
  the power-card fly effect stubbed.
- It checks no checksum.

0.9.33: the rest of UndoAndRedo's replay switches, measured one by one in unattended checks (game time x25,
non-interactive mode, no combat preload, no combat replay files, no hit stop; `NetGameType.Replay` and `TestMode`
rejected): [FAST-HEADLESS.md](FAST-HEADLESS.md).

## 5. Checking every v0.114 tape (0.9.12 to 0.9.15, 2026-12-02)

Every v0.114 tape the user had (23, copied into `tapes/v114/`) went through unattended headless checks. Of the 20
single-player tapes, 16 play to their end with no divergence (GG5MCDR9KWVH counts, but it has no steps: it was
abandoned at the start). Three more play to their end with only an RNG-counter note (below): 9LJM56441HVB,
ER0ZY92QYFGU and U8212Q653QEF. One is refused with a reason: the custom run 25_11_2026_1P (below). Of the three co-op
tapes, 38CBQLMJ31XH and MTL5GLDY9GEF are refused because they do not say who recorded them. The three-player tape
ULVJWWA3VLAL (spgn-recorder 0.1.0) diverges right after Neow from every seat; not investigated.

Fixed (confirmed by re-running the tapes):
- **Shop relics that pick cards on pickup** (Gnarled Hammer: three cards; Punch Dagger: one). The deck choice is
  written before the ShopBuy record, and only a card removal was bought ahead of its choice. Relic buys are now
  started early too (29NTCMDF6R1Q, 2Q8ER2S6B9XM, 9LJM56441HVB, D6GZXMY4FSE9, F93W0Y8BBTWQ, U8212Q653QEF).
- **The Future of Potions** offers one option per potion held, all with the key `POTION`. The replay took the first
  and traded the wrong potion (29DK4U7SKR7L). When several usable options share the key, the recorded index decides.
- **A card reward skipped on its own screen, then a potion discarded for the next reward** (0QMW9DE588F4 floor 42):
  the look-ahead for what a choice belongs to stopped at the potion claim and never opened the card reward on screen.
- **The Battleworn Dummy fight** (an event starts it without leaving the event). In the replay the game raises
  CombatWon ("has won against encounter" in its log) and returns to the event, but not CombatEnded, where the replay
  waited for the recorded combat end. Every state checksum of the fight matched (9LJM56441HVB floor 45). A won combat
  that is over a second later now counts as ended. Both tapes with the event then play to their end.
- **A custom run's "character cards" modifier** needs the character whose cards it adds. Only the game's run-history
  file has it (`modifiers[].props.model_ids`, `CharacterModel`); the tape does not. It is read from there; without the
  file the replay refuses with that reason. The test copy has no such file, so 25_11_2026_1P is refused there.
  From 0.9.15 the recording comes first: Cairn Recorder 0.2.0 tapes carry every modifier's settings (run params key 8,
  spgn-spec E10) and Spire Codex journals a `modifier_props` list; the run history is the fallback for older recordings.
  All settings (not only model IDs) are applied with the game's own `SavedProperties.Fill`. Spire Codex journals also
  give the player their recorded `unlock_state` (the local player's own) instead of the current profile's. Not yet
  confirmed in the game: no tape or journal with recorded settings exists yet (tests use the spgn-spec vector).
  From 0.9.50 a recording without the character, and with no run-history file for its seed, gets it inferred
  (`CharacterCardsInference`). A daily's is rolled again with the game's own code: `NDailyRunScreen.SetupLobbyParams`
  seeds an Rng with the canonical `dd_MM_yyyy`, takes three child Rngs, and passes the fourth to
  `ModifierModel.Pick2Good1Bad` with the players' characters; the character is used only when the rolled modifier IDs
  equal the tape's, in order. Otherwise the tape is read ahead: claimed card rewards and merchant character cards from
  another character's pool (`CardModel.Pool`); exactly one such character is the answer, none or several leave the
  refusal in place with the reason. The inferred settings also go into the header row seek by simulation sends to the
  engine (`modifier_props`), and a start save whose modifier has no settings gets the plan's.
  Confirmed: 25_11_2026_1P (v0.114.0) rolls the Regent, as its run-history file says, and replays clean headless from
  the start and with seek by simulation to floor 5 (whose engine save had no `CharacterModel` and threw in the top bar
  before the fill-in); 02_10_2026_1P (v0.111.0, Spirebird) replays clean; the roll gives the modifier IDs of all eight
  Character Cards dailies among the user's tapes, and on 10_10_2026_1P the read-ahead and the roll agree (Defect).
  Inferred, not seen: the read-ahead on a custom run (no such tape without settings exists).
- **A start that failed after the run was created** left it set, and every later tape in the check run was refused
  with "State is already set". The check now goes back to the main menu first.

The game crashed twice in long check runs: after 12 replays in one launch and after about 8. Windows logged an access
violation in coreclr from the finalizer thread (`GodotObject.Finalize` → `Dispose`), both times mid-replay. Not
confirmed as the cause, but changed: the replay's scene-tree searches used `Node.GetChildren()`, which allocates a
Godot array per node that nobody disposed, several whole-tree searches a frame while the replay polls. They now use
`GetChildCount`/`GetChild`. Afterwards, the co-op folder (20 replays) and all 20 single-player tapes ran in one launch
each with no crash.

Two slow replays (20 and 42 minutes for tapes that take 2 to 6) were the PC in Modern Standby: the System log's
Kernel-Power 506/507 events match the stalled steps exactly. Not a replay problem.

The three notes and the map wait, fixed in 0.9.14 (confirmed by re-running the tapes):
- **An act boss's combat end** (9LJM56441HVB floors 17 and 33, U8212Q653QEF floor 17: Rewards RNG counter 11 to 16
  below the recording). Confirmed in the game's code: the combat screen rolls the rewards after a wait
  (`NCombatUi.ShowRewards`). For a boss under the Fast setting that wait is half the death animation, and with none it
  is 0 and skipped, so the rewards are rolled inside CombatWon, before the recorders' combat end. Inference: these
  tapes were recorded under Fast speed. A boss's combat end now also takes the state at CombatEnded (after the
  replay's own roll) and passes if either matches.
- **ER0ZY92QYFGU floor 38** (run Shuffle counter 3 ahead at the Battleworn Dummy fight's room entry, matching again at
  its combat end). Confirmed in the code: a combat room raises RoomEntered after starting the turn loop, which at
  normal speed waits 0.5 s before the first turn; a fast-forward skips the wait, so the first turn's draws and
  shuffles can run before RoomEntered. A combat room's entry now also takes the state at CombatBegan, just before that
  wait, and passes if either matches.
- **The map screen that never opened.** Most cases were Blitz (BHZSEBQ0SHYG): a Blitz run has no map screen, and
  proceeding casts the vote for the next node itself (`RunManager.TryAdvanceToNextBlitzNode`). In Blitz the replay no
  longer waits for a map. It waits until the room is done, without clicking proceed: no shop purchase in flight, no
  action running, and a usable proceed button. Voting earlier lost the last shop purchase's deck choice, a rest-site
  upgrade and a chest relic's max HP (BHZSEBQ0SHYG, J342LPTVTCR2, UKZK8EKNGQ67). The other case was a merchant room
  whose proceed button stayed disabled after the purchases (9LJM56441HVB); why is not known. Once the purchases are
  done, the replay there does what the proceed button does and opens the map (`RunManager.Proceed`). That fallback is
  limited to merchant rooms: in a co-op treasure room it opened the map before the chest relic was picked
  (743C77T9VBXN floor 9).

Also in 0.9.14: `--cairn-check-handoff` makes a check hand off at an in-progress tape's resume point, as an
interactive replay does, to test a recorder's hand-off headless. Take over now pauses the replay and keeps the
controls up; the player's first own move ends the replay and hands the run over before that move runs, and Resume
replay goes back to the replay (moves are refused again). A run handed over this way now gets its run history, so the
game-over screen no longer shows the debug death quote.

Versions: two branches each called themselves 0.9.14 (this one, and `claude/modifier-props` with the recorded modifier
settings and Codex unlocks). Neither was published. They are merged as 0.9.15; 0.9.14 above means this branch's part.

0.9.16: a card reward's own screen had no move guard, so the player could pick a card during a replay (and after Take
over the pick did not hand off; the recorder's branched tape missed it). Picking a card or a card reward option there
is now refused during a replay and hands off after Take over. After Take over, only a step still in progress counts
as the replay's own move (not the 1.5 s grace after it). Found by the recorder session in the game.

0.9.17: a Spire Codex v10 co-op journal recorded with the action stream replays as co-op from any seat. It is
translated into a Cairn tape in memory (`CodexCoopTape`) and replayed by the existing co-op driver; see COOP-PLAN.md,
"Spire Codex co-op journals". Co-op journals without the stream are still refused.

## 6. Starting from a save (branch claude/sim-seek-start, 2026-12-03)

Asked for: seek by simulating the run in Spire Mentor's Rust engine up to the target, handing the state to the game
as a save, and replaying from there. Tapes stay small (no stored room saves). This section covers the Playback side;
the simulator side was first mentor-accuracy's `seek.py` (Python).

**Since 0.9.34 (2026-12-05)** the simulator side ships inside the mod: `cairn-sim`, a Rust crate in the
jacobmetrick/spire-mentor fork (`cairn/modifiers`), replaces `tape_replay.py`, `save_export.py` and `seek.py` (all
deleted from mentor-accuracy). Playback writes the engine's input rows itself (`TapeRows.cs`, the one row writer:
mentor-accuracy's tape-convert compiles this file since 0.9.42, so fix rows here) and calls the native
library (`cairn_sim.dll`, `.so`, `.dylib`) in-process; the same crate's `cairn-sim seek` CLI serves mentor-accuracy and
sts2-envs (`check -SimSeek FLOOR`). See README "Fast-forward to floor" and mentor-accuracy `RUST-DRIVER.md`. The text
below describes the start-file design, which still holds.

### What a start is (built)

- `Spgn.StartPoint`: a `SerializableRun` (the game's own save JSON) and the tape record the replay starts at. As a file,
  `NAME.cairnstart.json` = `{"format": "cairn-start/1", "tape": "TAPE.spgn", "record": N, "source": "...",
  "save": {...}}`, the tape path relative to the file.
- The game saves a run only inside the map move into a room (`RunManager.EnterMapPointInternal`): after the old room's
  exit, before the new room is built. So `record` is the new room's first record, the one after the old room's
  RoomExit. Loading the save builds that room and raises its entry boundaries, which are those records.
- `ReplayScript.StartingAt(record)` marks every step before it Discarded (the same role as records a save-and-quit
  undid) and keeps the rest. Decision numbers and the decision count stay the whole tape's. A record that does not
  begin a room (an input before the room's entry boundary) is refused.
- `RunSetup.StartFromSave` loads the run the way the main menu's Continue does (`RunState.FromSerializable`, set-up,
  `InitializeNetworking`, `NGame.LoadRun`). `SetUpSavedSingleplayer` is not called, because it rewrites the profile's
  run save to count the reload (`SaveManager.IncrementNumReloads`) and turns saving on. Instead its private steps run
  with saving off (`SavedRun.SetUp`), so a start never touches `current_run.save`. Each player's unlocks are replaced
  with the replay's (`RunUnlocks`), whoever made the save.
- `ReplayController.StartAsync(..., start:)`, and the headless check replays every `*.cairnstart.json` it finds next to
  the tapes.

### Confirmed in the game (v0.114.0, headless, 2026-12-03)

5GA605Z88E8V (Silent, A1, defeat on floor 2): Spire Mentor's save at the map move into floor 2 (record #10), loaded by
Playback, replayed clean to the end of the tape:
- every boundary;
- all 34 state checksums (`NetFullCombatState`), compared as usual.

The full tape from the start in the same check was also clean: 12.9 s against 4.9 s from the save, with the setup
included. No `current_run*.save` was written in the environment.

One timing difference was handled: the loaded combat room rolls its first enemy intents before it raises RoomEntered,
so the room entry's MonsterAi counter is one ahead. The game's own Continue of the same save showed the same thing. The
first room entry of a loaded start also passes with the state at combat set-up. Inferred cause: with nothing queued from
the room entry, `CombatManager.StartCombatInternal` doesn't yield before `AfterCreatureAdded`.

Not confirmed yet: a long run. The installed build is v0.114.0, and the only modifier-free v0.114.0 tapes are this one
and one 1-floor tape. Long runs need Spire Mentor's `SEALED_DECK` modifier (most v0.114.0 tapes) or a Playback build for
v0.113.1. What could still differ there is listed in mentor-accuracy's README (save export gaps): relic and card props
(per-instance counters such as Happy Flower's), and saved `max_energy`.

### Co-op (designed, not built)

- The start file and the script change don't depend on the player count: a co-op script started at a record keeps
  every player's records after it, as now.
- `RunSetup.StartFromSave` already loads a save with several players: the replay is host (`ReplayHostService`), combat
  state sync is off as in `StartCoop`, and each player's unlocks go to the save's player with that net ID. A co-op save
  must carry the tape's net IDs (`save.players[i].net_id`); one that doesn't is refused. Like the tape itself, such a
  file holds Steam IDs, so it must never be printed or committed.
- The save point is the same for everyone: the host saves inside the map move, and the move is the host's. The
  teammates' messages after the start record are delivered as now.
- What it needs: a co-op save to start from. Either the game's own `current_run_mp.save` written in a co-op test
  session, which is the quickest test of the Playback side, or a simulator with co-op (Spire Mentor has none).
- Open question for the co-op replay owners: a teammate message recorded before the start record, delivered after it
  in the original session. Reward picks can arrive before their reward set (COOP-PLAN risk list). A room's first record
  is after the room exit, so it is probably clean, but this is unchecked.
