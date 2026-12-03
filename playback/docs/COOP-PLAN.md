# Plan: replaying co-op runs

Status on 2026-11-30: co-op Cairn Recorder tapes replay in 0.7.12; six tapes from both sides replay in the game to their end (step 4); per-player unlocks are recorded from Cairn Recorder branch claude/player-unlocks on. Spirebird co-op tapes are refused. (2026-12-02: Spire Codex co-op journals with the action stream now replay; see the last section.) This note records
what recordings exist, what the game offers for replaying several players on one machine, and the steps to build it.
**Confirmed** means read in the v0.114.0 decompile or checked on the recordings; **inferred** means reasoned, not tested.

## Recordings

The `.spgn` tape drives the replay. A Spire Codex v10 journal is for cross-checking: it records a teammate's combat
inputs only as their effects (play, hit, draw rows tagged `mine:false`), and its `peer_msg` rows are in arrival order,
so it cannot drive teammates (confirmed with the Codex session, 2026-11-29).

All recorded on v0.114.0, host side, by SpgnRecorder co-op build 386346d (branch `claude/spgn-coop-capture-75c48f`,
local only). Copies: `C:\Users\jacob\Development\coop-test-captures-20261127\run1..run4`.

| Run | Players | Tape | Journal (v10) | Use |
| --- | --- | --- | --- | --- |
| XR89EH8MLT1J | 2 (Ironclad host, Silent) | abandoned f11, 1 save and quit, 17 kind-13 | yes, before 3c668e1 | first target: short, kind 13 matched field by field against the journal |
| 4G3Q4R4AM4TA | 2 (Ironclad, Silent) | abandoned f11, 2 save and quits, 20 kind-13 | yes, before e569f5a | save and quit in co-op |
| ULVJWWA3VLAL | 3 (Silent, Defect, Fool) | win f45, 216 kind-13 | yes, build e569f5a, before 6caf051 and 9eb3357 | full run, 3 players |
| A9AG619MXV6L | 2, joiner side (Silent, slot 1) | no finished tape: saved and quit, so only SpgnRecorder's in-progress `.journal` | yes, before 9555e48 only | the only joiner-side recording; also has both sides' `latest.mcr` |
| 38CBQLMJ31XH, MTL5GLDY9GEF | 2 | none | v9 (no teammate data) | not replayable |

A9AG619MXV6L will not be resumed to finish its tape (decided 2026-11-29): resuming it safely means swapping the
user's real co-op save in Steam's remote folder. New test runs replace it.

**Recordings wanted.** Every player runs mods (SpgnRecorder and Spire Codex), so each run gives one tape and one journal
per player, from the host's and the joiners' sides, of the same run. Cover, between them:
- a 2-player and a 3-player run, at least one each to a finished end (win, death, or the host's Give Up);
- a joiner-side tape (none exists yet), checked against the host's tape of the same run;
- a save and quit with a resume, in combat and out of it;
- a teammate's card removal and purchases at a shop, a contested treasure pick, a shared event vote, rest sites;
- a refused reward (full potion belt), a Fairy in a Bottle revival, and Lord's Parasol if it comes up;
- a Blitz run (v0.114 treasure rooms have two pick rounds there);
- turn uploads off in Spire Codex for test runs, and keep test saves away from the user's real co-op save.

Tape quirks to handle (confirmed by the recorder session on these tapes):
- A pick the game refuses (full potion belt) is still a claim; the player then discards and picks again. Seen 9
  times on ULVJWWA3VLAL, for the host too. Replaying in order reproduces the refusal.
- A teammate's event options and shared-event votes are only in kind-13 records.
- A teammate's reward claims can come after the host's room-exit boundary.
- Turn-start boundaries carry no per-player state.
- Records after the last room entry before a resume are a discarded attempt (as in single player).
- Not seen yet: a deferred kind-13 record (key 6), a teammate's card removal at a shop, a joiner-side tape.

Journal defects to expect when cross-checking (from the Codex session): ULVJWWA3VLAL has 10 card-reward skips with
`decision_id` 0, reads the win as three player deaths at 0 hp after The Architect, and has no `decision_id` on
teammates' event acquires; XR89EH8MLT1J and 4G3Q4R4AM4TA predate fixes to reward linking and to `final_players`
after save and quit.

## What the game offers (confirmed, v0.114.0 decompile)

The game has its own multiplayer combat replay, reachable from a debug scene (`NMultiplayerTest.RunReplay`):
- `RunManager.SetUpReplay(RunState, CombatReplay, playerIdToLoad)` sets up a run with every player under a
  `NetReplayGameService` (`NetGameType.Replay`) and shows the UI of `playerIdToLoad`. That service is always
  connected, sends nothing, and ignores message-handler registration.
- The replay loop builds each recorded action for its owner (`action.ToGameAction(runState.GetPlayer(id))`) and
  enqueues it with `ActionQueueSet.EnqueueWithoutSynchronizing`. Before a combat action it waits while the enemy side
  is acting; after an end turn it awaits `ActionExecutor.FinishedExecutingActions()`. Hook actions go through
  `ActionQueueSynchronizer.GetHookActionForId`, resumes through `ActionQueueSet.ResumeActionWithoutSynchronizing`.
- Player choices are handed over with `PlayerChoiceSynchronizer.ReceiveReplayChoice(player, choiceId, result)`. In
  replay mode the game does not ask the local player for card selections either (`CardSelectCmd.ShouldSelectLocalCard`),
  so every player's choices come from the recording, not from Cairn Playback's `CardSelectorStack` hook.
- `CombatStateSynchronizer.IsDisabled = true` turns off state sync; `StateDiverged` returns early in replay mode.
- `IsSingleplayerOrFakeMultiplayer` is false in replay mode, so ending a turn waits for every player's end turn.
- Tape action records already carry their `Owner` (key 3).
- Out of combat, teammates' inputs are network messages. The synchronizers register through
  `RunLocationTargetedMessageBuffer` (events, rest sites, rewards, reward sets, merchant, treasure chest, Crystal
  Sphere), which keeps its own handler list and buffers a message until the player reaches its room; its private
  `HandleMessage<T>(message, senderId)` is the entry point. `NetReplayGameService` drops these messages, so the
  replayer has to call that entry point with each kind-13 record, decoded by type name.
- `SetUpTest(RunState, INetGameService, ...)` starts a brand-new run (`InitializeNewRun`) with any net service. It is
  meant for the test project.

Not answered by reading (inferred, to check in the game):
- Whether a new run can be started from a seed under `NetReplayGameService` (through `SetUpTest`, or by building a
  `RunState` with the recorded players and calling the same setup steps as `SetUpReplay`), and whether the map,
  Neow and the first room load as in a hosted run.
- Whether map votes, treasure picks and act changes resolve with every player's recorded vote action.
- Whether calling `HandleMessage<T>` from outside the receive path keeps the ordering the live game had.

## Decision: replay as the host of an empty lobby (2026-11-30)

Cairn Playback does **not** use the game's Replay mode (`NetReplayGameService`, `NetGameType.Replay`). It starts the
run under its own net service, `ReplayHostService` (`src/CairnPlayback/CoopReplay.cs`), whose type is
`NetGameType.Host` and which sends nothing.

Why (confirmed, v0.114.0 decompile):
- In Replay mode `ActionQueueSynchronizer.RequestEnqueue`, `RequestEnqueueHookAction` and
  `RequestResumeActionAfterPlayerChoice` fall through their `switch` and do nothing, for every player. The combat
  manager also skips requesting the ready-to-begin-enemy-turn action. The local player's own actions (UI clicks, map
  votes), every hook action and every resume would have to be scripted, and no message handler is ever called
  (`RegisterMessageHandler` is a no-op). The game built that mode to replay one combat from `latest.mcr`.
- As a host, the recording player plays through exactly the paths a single-player replay uses (UI and
  `RequestEnqueue`), and the game issues its own hook actions, resumes, map moves and ready actions.
- Each teammate input reaches the game as the message the recording host received from that teammate, through the
  same handlers (`ReplayHostService.Deliver`): `RequestEnqueueActionMessage` (actions),
  `RequestResumeActionAfterPlayerChoiceMessage` (resumes, with the live ID of the teammate's action paused for a
  choice), `RequestEnqueueHookActionMessage` (hook actions, with the live ID of the pending hook),
  `PlayerChoiceMessage` (choices), and the kind-13 records as decoded. Location-targeted messages go through the
  game's own `RunLocationTargetedMessageBuffer`, which holds a message until the run reaches its location.
- The run starts with `RunManager.SetUpTest(state, service, disableCombatStateSync: true, shouldSave: false)` plus
  `GenerateRooms` and `NGame.StartRun` (the steps of `StartNewMultiplayerRun`, which needs a Steam lobby). Combat
  state sync is off: there is no peer to sync with.
- `RunLobby.AbandonRun` casts the net service to the Steam host service; a Harmony prefix abandons the way a client
  does when the host abandons.

Inferred, to check in the game: that the host-side paths behave the same with no peers connected (nothing seen in
the decompile waits for a peer except combat state sync, which is off); teammates' play-phase actions are gated as
the game's own replay loop does (not while a player turn is ending, not on the enemy side's turn).

Choice IDs: each player's choices are numbered from 0. A resumed save starts again at 0 on the tape, but the replay
never reloads, so a teammate's choice is handed over with the number of that teammate's choices so far (each choice
reserves exactly one ID per player on every machine). Before the first resume this equals the recorded ID (tested).

Save and quit inside an event's combat (confirmed on GF3JAA623YPV floor 10, Dense Vegetation): the combat room entry
is not a save point; the resume reloads the event room and the event options are recorded again. The save point is
now the entry of the room the resume echoes. This also applies to single-player tapes.

Not supported, with a message at replay start: Spirebird co-op tapes (no teammates' reward claims or messages,
purchases labelled player 0) and Spire Codex co-op journals.

## Steps

1. **Reader (done 2026-11-29).** Port the recorder branch's reader changes into `src/Spgn` by hand (the copies have diverged):
   kind 13 `NetMessageRecord`, `BoundaryRecord.PlayerStates` (key 12), owners on RewardClaim, ShopBuy and
   RestOption, `action_resumed` aux records. `spgn-info` shows owners and decodes kind 13. Tests on the three tapes:
   every kind-13 record decodes with the game's type, every action and choice decodes, every owner is a player of the
   run. Done: `SpgnTape.PlayerIds` and `LocalPlayerId`, `TapeDecoder.DecodeMessages`, `spgn-info` player list and
   `[pN]` owner tags, `CoopTapeTests` (all 253 messages decode on v0.114.0). See `docs/FORMAT.md`, "Co-op tapes".
2. **Script (done 2026-11-30, 0.7.0).** `ReplayScript.ClassifyCoop`: the recording player's records keep their
   single-player roles; a teammate's actions, choices, resumes, hook actions and kind-13 messages are inputs; their
   reward claims, purchases, rest options and aux records are information (effects of their messages); the map move
   is always the host's. Lord's Parasol and Blitz purchase rules apply to the recording player only. Tested on run A
   and run D, both sides (`CoopReplayTests`).
3. **Driver (built 2026-11-30, 0.7.0; fixes from the in-game tests in step 4).** Replaces the old spike: the host approach above,
   combat and out of combat together. Boundary checks compare every player's key-12 state and per-player RNG
   counters, labelled by slot; executed actions are checked for their owner.
4. **In-game tests (2026-11-30, test environment, 0.7.0 to 0.7.7).** Each fix below came from one of these replays.

   | Tape | Side | Steps | Result |
   | --- | --- | --- | --- |
   | 0HMKWXD21573 (run D) | host | 87 | no divergence (0.7.1) |
   | GF3JAA623YPV (run A) | host | 210 | no divergence (0.7.3) |
   | 0HMKWXD21573 (run D) | joiner | 87 | every state check matched; only the ready-signal order differed (accepted from 0.7.4) |
   | GF3JAA623YPV (run A) | joiner | 210 | no divergence (0.7.6) |
   | XR89EH8MLT1J | host | 237 | no divergence (0.7.6) |
   | 4G3Q4R4AM4TA | host | 328 | no divergence (0.7.6) |
   | ULVJWWA3VLAL (3 players) | host | 456 | matches through floor 10 with the Fool's unlocks adjusted (below); differs from the floor-10 relic on |

   Fixes found this way: a resumed action counted twice (0.7.1), 0 HP at an abandoned run end (0.7.1), the recording
   player's undo of an end turn (0.7.2), each player's own treasure chest (0.7.3), the ready signals' order on a
   joiner's tape (0.7.4), the choose-a-bundle screen of Neow's Scroll Boxes (0.7.5, single player too), the host's
   shared-event outcome on a joiner's tape (0.7.6), and players shown as "Player N" instead of their net IDs, which
   are Steam IDs on Steam runs (0.7.7). Found on single-player 0VSKKWZQY9D2 while checking 0.7.8: the act-change vote
   counted twice and HP checked after a win's end (0.7.10), card selections answered without reserving, pausing or
   reporting the choice, so a recorded replay lost them (0.7.11), and a choice whose screen comes up late (0.7.12).

   **Unlocks (confirmed, ULVJWWA3VLAL).** Card offers use each player's own unlocks (`Player.UnlockState`, from their
   own profile in the lobby; the run-wide `RunState.UnlockState` is their union). The Fool's Scroll Boxes bundle came
   out as Wah Touch, Ki Whip, Quiver in the replay and Wah Touch, Ki Hop, Quiver in the run: the Fool's pool depends
   on which of the Fool 2, 5 and 7 epochs that player had revealed. Neither the tape, the run history nor the Spire
   Codex journal (one `unlock_state`, the local player's) recorded each player's unlocks, so the replay gave every player the
   current profile's. The fix is in the recorder: the host's lobby has every player's `unlockState` at run start.
   Since 0.7.8 the replay gives each player the unlocks the tape records for them (Cairn extension E9, Cairn Recorder
   branch claude/player-unlocks, not yet in a recorded tape), and otherwise the merged unlocks of header keys 104-106
   (exact in single player; the union in co-op). ULVJWWA3VLAL predates E9 and its union has every Fool epoch, so it
   still diverges at Neow without help.

   **First tape with per-player unlocks (confirmed, 2026-12-01, 743C77T9VBXN).** A 2-player test run (host Ironclad
   with all 66 epochs, joiner Silent with 21: no character bundles 2-7, Colorless 2-5, Relic 2-5 or Potion 2), saved
   and quit at floor 11. Both sides' tapes record E9 for both players (66 and 21). With 0.9.10 both replay to the
   resume point with every boundary and all 138 state checksums matching, so each player's card offers came from that
   player's own unlocks. Two replayer bugs showed up first and are fixed in 0.9.10:
   - A teammate's choice used the count of recorded choices as its ID, but the game also reserves an ID for a choice
     it settles by itself (`CardSelectCmd.FromHand` when no more cards are in hand than must be picked: Survivor with
     one card left), which no tape records; every later choice of that player was answered with the wrong ID and the
     action never finished. The replay now answers the ID the game reserved.
   - A teammate's action could run before the local player's action resumed after a choice (host's Strike before the
     joiner's Survivor finished); the replay now waits for every resume the tape records before the step.

   **Control: the same tapes with full unlocks for both players (confirmed, 2026-12-01).** Giving player 2 the 45
   epochs it did not have (an `unlocks/743C77T9VBXN.json` adjustment, removed afterwards), so both players had the
   host's full set, desynced at once from both sides: the first state checksum after Neow differs (record #11), player
   2's deck differs from floor 1 on (the Neow card offer), a potion reward differs on floor 5 (Ghost in a Jar instead of
   Attack Potion), and neither replay reaches floor 11 (host side gave up at floor 7, joiner side at floor 5). So the
   recorded per-player unlocks are what make this run replay. Side note: the joiner's profile, trimmed to 21 epochs
   before the run, had 60 again afterwards (inferred: the game re-reveals epochs whose conditions are already met).

   **Re-creating ULVJWWA3VLAL (2026-11-30, 0.7.9 to 0.7.12).** The idea: replay the old tape with each player's unlocks
   worked out, with Cairn Recorder (E9 build) recording the replay (`record_unsaved_runs`), and keep that tape as the
   run's recording. A recorded replay is a faithful copy: the re-recording of the single-player 0VSKKWZQY9D2 matches
   the original record for record (701 actions, 47 choices, 862 state checksums), plus the action-resumed records
   the older recorder did not write. For ULVJWWA3VLAL the unlocks come from the run history's offers (`card_choices`,
   `potion_choices`, `relic_choices` per player prove an unlock when an item behind it was offered) and from the
   replay itself (a wrong set shows at the first offer it changes). The Fool (player 3) had Fool 7 locked (Neow bundle)
   and Fool 4 locked (its own potions; floor-2 potion); with those, all three players match through floor 10. The
   floor-10 relic (Mango in the run, Shovel in the replay) needs one or more of Relic 3, Relic 4, Fool 3 and Fool 6
   locked for the Fool (16 combinations, none offered in the run), and the Defect (player 2) may have gaps of its own.
   Stopped there at the user's choice; the original tape stays. The adjustments file used:
   `{ "players": { "3": { "lock": ["FOOL7_EPOCH", "FOOL4_EPOCH"] } } }`.
   Not tried yet in co-op: a 3-player run past floor 10, deaths and revivals, a run that ends in a win.
5. **Viewing another player (0.8.0, 2026-11-30).** In the game, the host tapes of run D (88 steps) and run A (210 steps: shop, chest, shared votes) watched as player 2, and run A's joiner tape watched as player 1 (211 steps), match with no divergence; the messages built for player 1 in run D equal those on the joiner's tape. During a replay the player's own moves are refused (0.8.3, `ReplayInputGuard`) except while it is stuck; single player has Take over, and Quit (0.8.4) returns to the main menu. The tape list shows "Watch as:"
   for a co-op tape that says who recorded it, the recording player selected. Watching as player V, the replay plays
   host as V (`ReplayScript.Build(tape, viewPlayerId)`; `LocalPlayerId` is V, `RecordingPlayerId` the recorder R):
   - Combat is the same for every player: actions, choices, resumes and hook actions as messages for everyone but
     V, through the game's own paths for V.
   - V out of combat, through the screens: V's reward claims, purchases and rest options from the claim, purchase
     and `rest_option` records Cairn writes for every player (E2); V's event options, shared-event votes and chest
     openings from V's own messages (kind 13), which are on the tape only as messages. V's reward-pick, skip and
     purchase messages are then information (`ReplayScript.DrivenByClaimRecords`).
   - R out of combat, as R's messages (`CoopView`): event options as `OptionIndexChosenMessage` (a shared event's as
     `VotedForSharedEventOptionMessage` with the live page), rest options with their index among R's options, reward
     claims as `RewardSelectedMessage` for the first unselected matching reward of R's current set (a skipped
     reward: `RewardSetSkippedMessage` once per set; a card reward right after R's choice: selected), purchases as
     `MerchantEntryPurchasedMessage` with the entry's ID in R's shop, and `TreasureChestOpenedMessage` before R's
     first relic pick in a treasure room. An ancient's dialogue lines are R's own screen; nothing is sent.
   - Crystal Sphere (0.8.1): every game builds each player's sphere from the event's RNG, so the host has R's too;
     a constructor patch keeps it, R's recorded divinations are applied to it, and after the last one the items it
     uncovered are sent as R's `CrystalSphereRewardsMessage`. V's clicks never left V's machine, so for V the items
     in V's rewards message become the local sphere's result (the board on screen does not show the clicks). Blitz
     merchant purchases of R are `MerchantEntryPurchasedMessage` for R's entry of the recorded type. Crystal Sphere is
     still untested in co-op; Blitz is confirmed (below).
   - Checked offline on runs A and D, both sides (`CoopReplayTests`): the aux `event_option` index of a player is the
     index in that player's `OptionIndexChosenMessage` or `VotedForSharedEventOptionMessage` on the other side's
     tape, in the same order; and every card claim of the recording player follows that player's choice record.
6. **Journals.** After Spire Codex PR #45 merges: accept `replay_version` 10 for single player, and use co-op journals
   to cross-check tapes (decks, shops, final players). On 2026-11-29 the Codex session started adding an action stream
   to v10 before the PR merges: `action`, `hook_action`, action-resume and `choice` rows for every player, for the
   whole run, with the game's IDs, mirroring the game's own `CombatReplayEvent`s. Once a journal with them exists, a
   journal can drive a co-op replay through the same driver as a tape.


The game's `latest.mcr` (a `CombatReplay`, written by `RunManager`) holds only the latest combat: `RecordInitialState`
clears its events at every room entry and events are recorded only during combat (confirmed). It is a reference, and a
check that the driver reproduces one combat, not a run recording.

## Later formats (asked for on 2026-11-29)
- **Spire Codex v10 journals** with the action stream (`action`, `hook_action`, action-resume and `choice` rows),
  once a journal with them exists: an importer that feeds the same co-op driver as a tape.
- **In-progress `.spgn` tapes:** built in spgn-recorder c617d78 (local, not pushed; installed, not yet tried in the
  game). Format, as the recorder session settled it:
  - file `tapes\<journal name>_inprogress.spgn` (seed, character of slot 0, mode, ascension, version), one name for
    the whole run, rewritten after every room entry and on save and quit, removed when the final tape is written;
  - header result 7.1 = 3 `InProgress`; floor and act are the resume point's;
  - integrity key 9.8 = the anchor of the last room-entry boundary (absent before the first room entry). Anchors are
    not unique, so the resume point is the last RoomEnter boundary with that anchor (after a resume, the echoed one);
  - nothing is cut: records after the resume point stay as context.

  Replayer work, done 2026-11-29 (tested on finished tapes rewritten as in-progress ones, not in the game): `TapeResult.InProgress`, `TapeHeader.ResumeAnchor`, `ReplayScript.MarkInProgressTail`
  (records after the resume point become Discarded), list `_inprogress.spgn` files in the tape browser marked in
  progress, and end the replay at the resume point with a message that the run continues from there. Works for
  single-player tapes as well as co-op ones.

## Open dependencies
- The recorder's co-op branch (`claude/spgn-coop-capture-75c48f`, commits 386346d and 51aa6ed) is local only. Its
  format is not frozen; step 1 should follow its `docs/FORMAT.md` "Co-op" section.
- Spire Codex v10 is PR #45, open at 9555e48. `docs/replay-journal-v10.md` there is the format until it merges.
- A joiner-side tape would test that the replay works from a recording made by the joining player.

## Co-op Blitz (confirmed, 2026-12-01, UKZK8EKNGQ67)

A 2-player Blitz test run (host Ironclad with 66 epochs, joiner Silent with 21), saved at floor 10 after entering act
2. It has Blitz merchant buys by both players (transform, card rewards, random upgrades, upgraded rare, upgrade), a
treasure room with two pick rounds per player, and per-player unlocks. Opened with `sts2env.ps1 coop -Mode blitz`
(the game's `--fastmp host_blitz`). With 0.9.11 both sides replay to the resume point with all 317 state checksums
matching. Two replayer bugs showed up on the host's side, both in the recording player's own merchant buys:
- A buy started while the previous one was still running (the transform's deck pick had just been answered). The
  game refuses a purchase while another is in flight (`MerchantInventory.TryBeginPurchase`) and dropped it. Every
  shop buy now waits for the previous purchase to finish.
- The card-rewards entry offers two card rewards. The replay opened the first one on screen; the player had taken
  them in the other order, so the cards entered the deck in the other order and the next fight's first draw differed
  (the boundary deck checks did not see it; the state checksum at the turn start did). A card reward is now opened
  by the card the tape says was taken from it.
The joiner's side, where those buys are the teammate's messages, replayed clean before either fix.

## Every tape from every seat (0.9.12, 2026-12-01)

Unattended checks now replay each Cairn co-op tape once per player: as the recording player, then watched as each
other player. On the four co-op runs (GF3JAA623YPV, 0HMKWXD21573, 743C77T9VBXN, UKZK8EKNGQ67; host and joiner tapes)
that is 16 replays. On 0.9.11, 13 were clean. The failures all involved the recording player's decisions when they
are sent as a teammate's messages, or the viewed player's driven from another player's tape.

Confirmed (from the tapes and the replay logs):
- **A card reward skipped on its own screen has no claim record after its choice.** The skipped claim is written
  only after the map vote. When the recording player is watched as a teammate, nothing opened that card reward, so
  the skip's choice ID went to their next choice (743C77T9VBXN's joiner tape, watched as the host: a rest-site Smith
  got the index result, and the game threw). An index choice of theirs with no card claim right after it now opens
  their card reward first.
- **A Blitz card-rewards purchase is written after the rewards it offered, on both sides.** On the joiner's tape, the
  host's reward picks and the purchase itself also appear as the host's messages before the aux record. The script
  moved a purchase in front of its effects only for the viewed player. It now does so for every purchase the replay
  drives (also the recording player's, watched from another seat), over that buyer's records only. It also moves past
  the buyer's `RewardSelectedMessage`, `RewardSetSkippedMessage` and `MerchantEntryPurchasedMessage` records.
- **The recording player's card reward is opened by the card taken from it**, as for the local player (0.9.11). With
  two card rewards from one Blitz purchase, the first on the list is not always the one the player took.
- **A reward claim sent as a teammate's message completes asynchronously.** The joiner's map vote 30 ms later left
  floor 8 before Tools of the Trade was in their deck, and the deck checksum differed (UKZK8EKNGQ67's joiner tape,
  watched as the host). The replay now waits, up to 5 s, until the game marks the reward taken.

Spirebird co-op tapes do not say who recorded them, so they are not expanded into other seats; they are refused once
with the usual reason.

## Spire Codex co-op journals (2026-12-02)

A Spire Codex v10 co-op journal with the action stream (Spire Codex v1.5.0 builds) replays as co-op from any player's
seat. There is no second driver: `CodexCoopTape` translates the journal into a Cairn tape in memory and the co-op
driver replays that tape. `Recording.Load` does it for the replay, the bulk check (every seat) and the tape browser's
"Watch as" list. The journal's JSON payloads become the game's net actions, choice results and messages by reflection
over the game's own types (`JournalDecoder`), where a tape's payloads are read with the game's `PacketReader`.
Single-player journals still replay through `CodexScript`/`CodexDriver`.

Checked (confirmed):
- Offline (`CodexCoopTapeTests`), on the four runs with the action stream (GF3JAA623YPV, 0HMKWXD21573, 743C77T9VBXN,
  UKZK8EKNGQ67), from the host's and the joiner's journals, against the Cairn tape of the same side:
  - the translated records match the tape's (actions, choices, resumes, messages, aux options, reward claims,
    purchases, rest options, every boundary type, sessions) in order;
  - the checksums match as a sequence;
  - the scripts give every record the same role from each seat;
  - every action, choice and message builds into the object the tape's payload decodes to.
  The exceptions: the tape's aux `shop_purchase` records for non-Blitz buys (information) have no counterpart, and
  shared-event votes are compared as a set (below).
- In the game (headless check, 2026-12-02, test build on 0.9.16): all 16 replays clean, the 8 journals each from
  both seats. Every recorded checksum up to a run's first resume was compared, and none differed.

How the translation lines up with the tape (confirmed by those comparisons):
- Players get net IDs 1 (slot 0) and 1000 + n, as a `--fastmp` lobby gives. The journal writes slots, never net IDs.
- One TurnStart boundary per side's turn: the journal writes a player-side `turn` row per player. The replayer waits
  for these before a combat input. Without them the local player's first card play went in before the turn's draw and
  the game dropped it (14 of 16 replays stuck in the first check).
- ActEnter follows the first room entry of each act. A combat start goes before its room entry.
- Reward claims come from `resolve` rows; a card reward's card comes from its `acquire` row. A card-reward skip
  comes from its `outcome` row and goes before the room exit when the journal writes it after.
- Purchases come from `buy` rows (Blitz entries as aux `shop_purchase`), with the entry's ID in ShopBuy key 9.
  Purchases are matched by entry ID first, because the journal does not tell a colorless card from a character card.
- Rest options come from `rest` rows; `mimicked` rows (an event's rest) are skipped. The recording player's event
  options come from their `outcome` rows.
- A save and quit is a left-run `end` followed by `resume`; it becomes a session record and a run-start echo. A run
  that was abandoned (`death` rows with `cause: "run_abandoned"`) or won ends with a run end; otherwise the run is in
  progress from its last room entry.

Inferred:
- A shared event's `outcome` row is written when the event resolves: after the other players' votes and, on a joiner's
  journal, after the host's `SharedEventOptionChosenMessage`. The translation puts the local player's vote before the
  same page's shared-event messages. The game decides once every vote is in, so the order between votes should not
  matter.
- Checksums hash the players' net IDs. On a Steam run the IDs are Steam IDs, which the journal does not record, so a
  translated Steam journal's checksums cannot match. If a checksum context names a player ID other than 1 or 1000 + n,
  the translation drops the checksums. Otherwise the first difference is reported with a note about the IDs.

What the journals would need (for the Spire Codex session; nothing changed in the Codex mod):
- **The players' net IDs**, so checksums can be compared on Steam runs. Steam IDs must not be printed, so this would
  need a privacy decision first: a hash would not do, because the game hashes the real IDs.
- **A `hook_action` row was never seen** in these runs. The translation maps it to the tape's aux record without a test.
- **Mutable cards in a choice** (`mutable_cards`) are written as `{model_id, c}`, which is not enough to rebuild a
  `SerializableCard`. Such a choice fails to decode, with an error naming it. None appear in these runs.
- **A skipped gold or potion reward has no row.** When the recording player is watched as a teammate, no
  `RewardSetSkippedMessage` can be sent for it. Inferred harmless (the game skips unclaimed rewards on leaving), not
  tested.
- **Single-player journals have no action stream.** With it, they could use the same translation and `CodexDriver`
  could go.
- The four older co-op journals (XR89EH8MLT1J, 4G3Q4R4AM4TA, A9AG619MXV6L, ULVJWWA3VLAL) predate the action stream and
  are refused with that reason. Their `play` and `pick` rows lack the game's card indexes, choice IDs and enqueue
  order. They could only be replayed by rebuilding each teammate input at replay time, which would be a second driver.
