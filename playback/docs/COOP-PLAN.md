# Plan: replaying co-op runs

Status on 2026-11-29: step 1 (the co-op tape reader) is done; replay is not built. Cairn Playback still refuses multiplayer
tapes and journals at replay start. This note records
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

## Steps

1. **Reader (done 2026-11-29).** Port the recorder branch's reader changes into `src/Spgn` by hand (the copies have diverged):
   kind 13 `NetMessageRecord`, `BoundaryRecord.PlayerStates` (key 12), owners on RewardClaim, ShopBuy and
   RestOption, `action_resumed` aux records. `spgn-info` shows owners and decodes kind 13. Tests on the three tapes:
   every kind-13 record decodes with the game's type, every action and choice decodes, every owner is a player of the
   run. Done: `SpgnTape.PlayerIds` and `LocalPlayerId`, `TapeDecoder.DecodeMessages`, `spgn-info` player list and
   `[pN]` owner tags, `CoopTapeTests` (all 253 messages decode on v0.114.0). See `docs/FORMAT.md`, "Co-op tapes".
2. **Script.** Steps carry their player. Single-player behaviour stays as it is; in co-op, teammates' records become
   inputs of their owner instead of being skipped. Boundary checks compare each player's key-12 state. The Lord's
   Parasol, Blitz and save-and-quit rules apply per player.
3. **In-game spike (needs the user).** Start a 2-player replay-mode run from XR89EH8MLT1J's seed and characters.
   Check that the map and Neow load. Enqueue one recorded action for each player. Hand one recorded
   `RewardSelectedMessage` to the message buffer and watch the teammate's reward resolve. This decides whether the
   approach works; stop and rethink if it does not.
4. **Combat for every player.** Actions with `EnqueueWithoutSynchronizing` by owner, choices with
   `ReceiveReplayChoice`, hook and resume records as the game's loop does. Check combat starts, turns and combat ends
   against the tape.
5. **Out of combat.** The local player keeps today's paths where replay mode allows them. Map votes and treasure
   picks are each player's actions. Rewards, shops, rest sites, events, shared-event votes and Crystal Sphere for
   teammates come from kind-13 records through the message buffer. Includes the refused-pick and late-claim quirks.
6. **Save and quit, deaths, revivals** on 4G3Q4R4AM4TA and ULVJWWA3VLAL, then the full 3-player win.
7. **UI.** Pick which player's view to show (the recording's local player by default); report divergences per player.
8. **Journals.** After Spire Codex PR #45 merges: accept `replay_version` 10 for single player, and use co-op journals
   to cross-check tapes (decks, shops, final players). On 2026-11-29 the Codex session started adding an action stream
   to v10 before the PR merges: `action`, `hook_action`, action-resume and `choice` rows for every player, for the
   whole run, with the game's IDs, mirroring the game's own `CombatReplayEvent`s. Once a journal with them exists, a
   journal can drive a co-op replay through the same driver as a tape (steps 4 and 5).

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
