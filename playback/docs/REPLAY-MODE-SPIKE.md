# Prototype: combat under NetGameType.Replay (branch claude/replay-mode-spike)

**Question.** Is it more natural to replay under the game's own `NetGameType.Replay`, as the game's combat replay
viewer and UndoAndRedo do, than to replay as the local player and refuse the player's own moves
(`ReplayInputGuard`)? And is it faster?

**Answer, for combat in an unattended single-player check:**
- **Does it work?** Yes. The test tape replays clean, with all 852 checksums matching.
- **Is it faster?** Not measurably. The frame count per replay is the same, and wall time is within the noise.
- **Is the code simpler?** Not in this form. The prototype adds about 130 lines. Replay mode would make about 5 of
  the guard's 16 patches unnecessary, and those apply to combat only.

**Confirmed** means checked in the v0.114.0 decompile or seen in a run. **Inferred** means reasoned but not tested.

## Setup

- **Tape:** 29DK4U7SKR7L.
  - A single-player Fool victory, 51 rooms, 717 steps and 852 checksums.
  - One session (no resume), recorded with spgn-recorder 0.1.0.
  - Copied from the fast-headless env into its own env, `sts2-envs/envs/replay-spike`, with its own mods copy.
- **Settings:** the 0.9.33 check defaults, plus the new `"replayMode": true` in `cairn-playback/fast-check.json`.
  - The switch defaults to off, so no other env or session is affected.
- **Headless only.** Nothing was installed into the real mods folder.

## What the prototype does (`CombatReplayMode.cs`)

**When it is on:** `CombatReplayMode.Active` is true when the check asks for it, the tape is single player, and a
combat is in progress. While it is true, a postfix on `NetSingleplayerGameService.Type` reports `Replay`. Outside
combat nothing changes.

**What the game does differently under Replay** (confirmed in the code):
- `ActionQueueSynchronizer.RequestEnqueue`, `RequestEnqueueHookAction` and `RequestResumeActionAfterPlayerChoice`
  have no Replay case. Anything the local player requests is dropped.
- `CardSelectCmd` and `RelicSelectCmd` treat the local player as remote. They reserve a choice ID and wait in
  `PlayerChoiceSynchronizer.WaitForRemoteChoice` instead of asking the local selector or opening a screen.
- `CombatManager` does not queue `ReadyToBeginEnemyTurnAction` after the end of the player's turn.

**What Playback does in its place:**

| What | How |
|---|---|
| The tape's player actions | `Issue` calls the private `ActionQueueSynchronizer.EnqueueAction`, the method the singleplayer branch of `RequestEnqueue` calls. |
| The ready-to-begin-enemy-turn signal | Its expected step issues the recorded action once `EndingPlayerTurnPhaseOne` is over, instead of waiting 8 s for the game. |
| The tape's choices in combat | `ChoiceAsync` reads the choice ID the game is waiting on from the private `_receivedChoices` list. It answers with `ReceiveReplayChoice`. |
| Resumes after a choice, and hook actions | Prefixes on the two request methods call the private singleplayer methods (`ResumeActionAfterPlayerChoice`, `EnqueueHookAction`). |

The game's own resumes and hook actions are passed through instead of being fed from the tape:
- They are game logic, not player decisions. The game asks for them exactly when its state calls for it.
- This tape cannot supply them. spgn-recorder 0.1.0 wrote no `action_resumed` or `hook_action` records (the tape
  has 26 aux records, none of them these).
- The first version expected them from the tape. It hung on the first card that pauses for a choice (Wah Ki,
  step 105). The tape has no choice record there either. Inferred: the choice settled itself, but the action still
  paused (`SignalPlayerChoiceBegun`) and waited for a resume.

UndoAndRedo can feed everything from its log because it replays the game's own combat replay file, which records
resumes and hook actions. A Cairn tape may lack them.

## Problems found and solved

1. **The resume hang described above.** Fixed by passing the game's own requests through.
2. **Checksum descriptions.**
   - Under Replay the game is not single player in combat: `RunManager.IsSingleplayerOrFakeMultiplayer` is false.
     `Creature.LogName` then names the player "PlayerId 1" instead of "The Fool".
   - The post-action checksum of a targeted potion therefore had a different description. 10 checksums were left
     unmatched, though the values were not compared as different.
   - Fixed: `ChecksumCheck` now ignores creature names when matching descriptions. Checksum values are compared as
     before.
   - After the fix, all 852 checksums were compared and none differed.

## Speed

Three interleaved rounds were run on the same tape, one game launch each. Other programs kept the machine busy: CPU
load was 59–100% before each run.

| Round | Replay mode | Load before | Seconds | Frames in steps | ms a frame | GC pause |
|---|---|---:|---:|---:|---:|---:|
| 1 | on | 59% | 80.0 | 1692 | 42.8 | 6.8 s |
| 1 | off | 61% | 79.5 | 1651 | 43.6 | 6.6 s |
| 2 | on | 59% | 67.4 | 1665 | 35.9 | 5.9 s |
| 2 | off | 81% | 90.6 | 1719 | 47.9 | 7.5 s |
| 3 | on | 73% | 104.1 | 1719 | 54.9 | 8.5 s |
| 3 | off | 100% | 94.9 | 1695 | 51.0 | 7.6 s |

- **Means:** 83.8 s with replay mode on and 88.3 s with it off. The spread within each mode (37 s on, 15 s off) is far
  larger than that gap.
- **Frames:** the same either way (1692 against 1688 on average), so frames are no fewer under Replay.
- **Results:** every run was clean.
- **Baseline:** on a quiet machine (FAST-HEADLESS.md, 0.9.33 defaults), this tape took about 51 s.

Inferred: Replay does not skip any of the per-step work that is left. Actions execute the same way. The only work it
removes is opening a selection screen for the 57 choices of the run, and the combat replay file, which the check
already turns off. FAST-HEADLESS.md showed the remaining time is the game's own synchronous work in each step.

**To do:** rerun on a quiet machine. This load can hide a difference of up to about 15%. A clean rerun needs the
`replay-spike` env, `spike-ab.ps1` (3 rounds) and a machine with nothing else running.

## Code complexity

**What it adds:**
- **Size:** `CombatReplayMode.cs` (about 100 lines), plus about 30 lines in `ReplayController` and 5 in
  `ChecksumCheck`.
- **Private game internals:** it calls three private methods (`EnqueueAction`, `EnqueueHookAction`,
  `ResumeActionAfterPlayerChoice`) and reads a private list of a private struct (`_receivedChoices`) through
  reflection. The current path uses public methods (`RequestEnqueue`, the local selector). Private members are more
  likely to change in a game update.
- **A second choice path:** combat choices under Replay go through `ReceiveReplayChoice`. Everything else still uses
  the selector broker and the screens in `UiDriver`.

**What it could remove:**
- **Combat refusals:** only the combat part of `ReplayInputGuard`: the last-guard prefix on `RequestEnqueue`, card
  play, potion use and discard, and the End Turn button. That is 5 of 16 patches, about 35 of its 168 lines.
- **Moves outside combat:** the other 11 patches (map, rewards, card reward screen, events, rest site, shop and
  chest) stay. Replay mode was not tried outside combat, and inferred from the code, it would not help there:
  - map voting, rewards, rest site and shop go through their own synchronizers, which are not the action queue;
  - Playback performs those moves through the same screens a player uses.

**What it would still need:**
- **Feedback and handing over:** while the replay is paused, a player's move is refused with feedback
  (`RefusedMove`). The first move after Take over ends the replay and goes through. Under Replay such a move would be
  dropped silently. Taking over or doing a stuck step by hand would need `Active` to turn off first. The flag is
  computed on each read, so turning it off is cheap, but the prototype does not do it.
- **Other single-player-only code turned off** (confirmed in the code, not hit by this tape):
  - `RewardSynchronizer` throws if a reward event is synced during combat while the game is not single player.
  - `CombatManager` decides end-of-turn readiness differently.
  - Not hit in this run, but a mid-combat reward could hit the first.
- **What a viewer would see:** the selection screens do not open in combat. The card play queue's visuals under
  Replay are untested. Only headless runs were made.
- **Co-op:** not covered. Co-op replays run as a host service (`ReplayHostService`), not the singleplayer service.

## Verdict

- **Correctness:** combat under `NetGameType.Replay` gives identical results on this tape, once the game's own
  resumes and hook actions are passed through.
- **Speed:** no measurable gain under this machine load, and frames per replay are unchanged.
- **Simplicity:** in its current form it adds more code than it removes, and it relies on private game internals.
- **Conceptually:** dropping local requests is the game's own rule under Replay, which is what the guard does by hand.
  But Playback still has to perform those moves itself, through private methods, and outside combat the guard stays.

Follow-ups, if wanted:
1. Rerun the speed comparison on a quiet machine.
2. Try more tapes, especially ones with choices during the enemy turn, mid-combat rewards and Cairn tapes that
   record resumes.
