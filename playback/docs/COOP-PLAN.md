# Plan: replaying co-op runs

Status on 2026-11-30: co-op Cairn Recorder tapes replay in 0.7.3; runs A (GF3JAA623YPV) and D (0HMKWXD21573), host side, replay in the game to their end with no divergence. Spirebird co-op tapes and Spire Codex co-op journals are refused. This note records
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
3. **Driver (built 2026-11-30, 0.7.0; 0.7.1 to 0.7.3 fix what the game runs turned up: a resumed action counted twice, 0 HP at an abandoned run end, the recording player's undo of an end turn, and each player's own treasure chest).** Replaces the old spike: the host approach above,
   combat and out of combat together. Boundary checks compare every player's key-12 state and per-player RNG
   counters, labelled by slot; executed actions are checked for their owner.
4. **In-game test (needs the user).** Run D's host Cairn tape replays to its end in the test environment with no divergence (0.7.1, 2026-11-30: 87 steps, both players' combat, choices, resumes, rewards, a shop, a mid-combat save and quit). Run A's host tape replays to its end with no divergence (0.7.3, 210 steps: shop, rest site, events, a shared event vote, the treasure contest, two save and quits, one inside an event's combat). Next:
   a joiner-side tape (same driver; untested), then 4G3Q4R4AM4TA and ULVJWWA3VLAL
   (3 players, deaths, the refused-pick quirk).
5. **UI.** The view is the recording player's; the overlay tags each record with its player. Choosing another
   player's view is not built.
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
