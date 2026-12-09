# What the recorder writes

Tapes use the `.spgn` container, format 0.2, as described in section 1 of
`ultimate-custom-run/artifacts/research/spirebird-and-run-stats.md` and in `spgn-replay/docs/FORMAT.md`.
This recorder was written from those descriptions and from the tapes themselves. It contains none of Spirebird's code.

## Confirmed by tests (`tests/CairnRecorder.Tests`, 134 passing, built against v0.114.0; the v0.111.0 build compiles for 0.3.0)
- Decision timing (record keys 22–28, "Decision timing" below): deltas, segment starts, think time leaving out paused
  and unfocused time, the input lag of a queued input, the game speed at segment starts and changes, and times read
  back through the reader (`src/Spgn/TapeTiming.cs`) across resumes, untimed records, in-progress and branched
  tapes; the reader ignores the keys on other producers' tapes and `spgn-diff` treats them as expected
  (`TimingTests`, with a simulated clock).
- Modifier settings (run params key 8, below) round-trip through preamble, header and the reader, are left out when no
  modifier has any, and map the game's `SavedProperties` groups (`ModifierPropsTests`). The reader library in
  `src/Spgn` was re-synced from Cairn Playback 0.9.15, which reads key 8.
- In-progress tapes (result 3, resume anchor 9.8) parse with a valid CRC, keep every record, put the resume point at
  the last room entry (the echoed one after a resume), and `ReplayScript` discards everything after it
  (`InProgressTests`). The joiner's unfinished A9AG619MXV6L co-op journal and the records of every real tape in
  `tapes/` make valid snapshots (`InProgressTests.RealJournalsAndTapesMakeValidSnapshots`). Writing and removing the
  file in the game has not been exercised yet.
- A two-player run recorded in the game on v0.114.0 (host with the recorder, teammate without mods; save and quit,
  resume, abandon; tape copied into `tapes/`) carries both players' state at every boundary with a local anchor, an
  owner from the run on every reward claim, purchase and rest option, and game action IDs on all 217 actions
  (`RealCoopTapeTests.CoopTapesCarryBothPlayers`). Its 17 kind-13 records decode with the game's message types and
  match, in order and field by field (set, reward, entry and option indices), the teammate messages that Spire
  Codex's journal logged for the same run. The teammate's card rewards, skipped set, two purchases (slots, prices,
  gold before and after) and rest option are on the tape as the teammate's records, and the host's stay the host's
  (`RealCoopTapeTests.FirstCoopRunMatchesSpireCodexJournal`).
- The co-op extensions (kind 13, owner keys, per-player state anchors, action IDs, `action_resumed`) read back
  through the reader, and a `RewardSelectedMessage` serialized by the game's `PacketWriter` (v0.114.0) and stored in a
  kind-13 record deserializes back into the game's message (`CoopTests`). Records written without the extensions
  keep Spirebird's key layout (`CoopTests.RecordsWithoutTheNewArgumentsKeepTheirOldKeys`).
- Branched tapes ("Replays and branched tapes"): the copied records are the source's bytes, the source is not changed,
  anchors go on after the highest one since the last session record, an in-progress tape's undone tail is left out,
  preamble key 21 becomes header key 121, and the player's records after the prefix make a valid tape that a replayer
  reads as one run (`BranchTests`, including branching every real tape in `tapes/` at four points). The decision to
  record or not, and the reflection link to Cairn Playback's `PlaybackStatus` (read against a stand-in type of the same
  shape), are tested in `ReplayAwarenessTests`.
- Every record kind the recorder writes reads back through the reader library (`src/Spgn`, copied from `spgn-replay`)
  as its typed record, with a valid CRC (`TapeRoundTripTests`).
- The CBOR encoder reproduces all four Spirebird tapes in `tapes/` **byte for byte**: 4,878 records plus the
  header and container, including the trailing CRC (`RealTapeTests.EncoderReproducesRecordedTapesByteForByte`).
- An `Index` choice serialized by the installed game's own `PacketWriter` (v0.113.0) decodes with the reader
  (`RealTapeTests.GameSerializedIndexChoiceDecodes`).
- The journal is flushed per record (readable while still open), and a half-written last record is dropped on read.
- The replayer's `ReplayScript` reads a session record as a save and resume (records since the last room entry are discarded).
- The session count computed from the records equals the value Spirebird wrote on all four tapes
  (`RealTapeTests.SessionCountsMatchRecordedHeaders`).

Confirmed outside the game, not by the test suite: every Harmony patch class applies (Harmony's own class processor,
run in a scratch program) against the `sts2.dll` of v0.114.0 and of v0.111.0, including the private targets
`RunLocationTargetedMessageBuffer.CallHandlersOfType` and `RewardsSetSynchronizer.SelectRewardForPlayer(RewardsSetState, Reward)`.

## Not verified yet
- The co-op extensions have been recorded in one run only, from the host's machine. A tape recorded on the
  joining player's machine, a teammate's card removal at a shop, and a teammate's deferred (held) message have not
  been seen yet. Seen in that run, not yet known to hold in general: a teammate's reward claims can follow the host's room-exit boundary (the
  floor 8 skip did), and the teammate's event options are only in kind-13 records (no `event_option` aux).
- This recorder has recorded real runs on v0.113, two of them co-op before the co-op extensions
  (`%APPDATA%\SlayTheSpire2\spgn-recorder\tapes`, the folder before the rename), and one co-op run on v0.114.0.
- No recorded tape has been loaded in the `spgn-replay` mod.
- Replays and hand-offs have run only headless, in Cairn Playback's check mode (0.9.14, `--cairn-check-handoff`), on
  v0.114.0 (2026-12-02, a second isolated test environment). Confirmed there: the recorder finds Cairn Playback,
  `RunStarted` sees `IsReplaying` true, and a replay with `record_unsaved_runs` on leaves a journal and in-progress
  tape under the replayed run's key byte-identical and writes nothing. An in-progress tape's hand-off at its resume
  point (Playback reported record #74, the tape's last) made a branched tape copying records 0–11 (the resume room
  entry; 63 discarded records left out), byte-identical to the source after the preamble, with header key 121 and the
  source's CRC, followed by the run's own records (a checksum and a turn start) with continuing anchors. Returning to
  the menu finalized it as abandoned, not incomplete, and the source tape was unchanged. Take over in a windowed replay
  (same day, same environment): pressed at record #22 (a turn start in the floor 2 fight), it made a branched tape
  copying records 0–22 byte for byte, then the player's own play (42 actions, 3 choices, 2 reward claims, 27
  boundaries, 2 `action_resumed`) through a won fight to a death on floor 3: result defeat, not incomplete, 171
  records, header key 121 with the source's CRC, nothing discarded by the replay script; the source was unchanged.
  With Playback's deferred Take over (pressed, resumed, pressed again, then a card played), the hand-off came from
  the card play after record #31, and the branched tape's first new record (#32) is that play's action, followed by
  its checksum; records 0–31 byte-identical, defeat, 77 records, source unchanged.
  Take over in a shop or on a rewards screen: see "Replays and branched tapes" below.

## Body records

| Kind | Name | Written? | Source |
|---|---|---|---|
| 0 | Preamble | Yes. Keys 1–11 (seed, version, commit, mods, run params, recorder, model-ID hash, start time, resumed, multiplayer, unaudited version), 12–14 when non-empty (locked epochs, unseen encounters, first-run profile), from the run's merged `RunState.UnlockState`. **Extension: key 20** = each player's own unlocks (below). | Run start |
| 11 | NetIdTable | Yes, right after the preamble. Same text layout as the reader expects. | `ModelIdSerializationCache` |
| 1 | Action | Yes: `action.ToNetAction()` serialized with the game's `PacketWriter`, type ID and type name. Only the first start of an action (state `WaitingForExecution`), not its resume after a choice. Also a `NetPlayCardAction` for cards auto-played from a blocking choice (see kind 12). **Extension: key 6** = the game's `GameAction.Id` (absent on auto-play records, which have no game action of their own). | `ActionExecutor.BeforeActionExecuted`, `CardCmd.AutoPlay` |
| 2 | Choice | Yes: `NetPlayerChoiceResult` serialized with `PacketWriter`, choice ID, type, and event page key inside events. | `PlayerChoiceSynchronizer.PlayerChoiceReceived` |
| 3 | Boundary | Yes, all eight: run start, room enter (with event ID and rest options), room exit, act enter, combat start (with encounter ID), combat end, turn start (both sides), run end (with relic IDs). RNG counters on all except room exit and turn start (a won combat's end: taken just before `CombatWon`, so before the combat screen rolls the rewards, at every speed setting; 0.5.10, see "Combat end RNG" below); state anchor (HP, max HP, gold, deck CRC-32C, potions, relic count) on all except turn start. **Extension: key 12** = a state anchor per player, keyed by net ID, same layout as key 9 (relic IDs at run end), on the same boundaries as key 9, in multiplayer runs only. Key 9 stays the local player's anchor. | `RunManager.RunStarted/RoomEntered/RoomExited/ActEntered`, `CombatManager.CombatSetUp/CombatEnded/TurnStarted`, `RunManager.OnEnded` |
| 4 | Session | Yes, on resume after save and exit, with run and player RNG counters. Anchors restart at 1. **Extension: key 20** = each player's own unlocks as the resumed save holds them (below). | `RunStarted` on a resumed run with a journal |
| 5 | Aux | `event_option`, `rest_option`, `treasure_relic`, `shop_purchase`, `reward_obtained`, `reward_skipped`, `card_select`, `hook_action`, `crystal_sphere_board` (data: `Type[detail]@x,y+WxH` per item joined by `;`, detail = card or potion rarity or `big`/`small` gold; data2 `incomplete` if not every item was placed; index = divinations), `crystal_sphere_click` (data `x,y`, data2 the tool, index = divinations left after the click). **Extensions:** `hook_action` carries key 8 = `GameAction.Id`, key 9 = `GenericHookGameAction.HookId` (absent for other unrecordable actions) and key 10 = the `GameActionType` name; new type `action_resumed` (key 8 = the resumed action's ID, owner = that action's owner) for each `ActionQueueSet.ActionResumed`, which the game's own `CombatReplayEvent` stream also records. New type `action_cancelled` (0.5.4, spgn-spec E18: key 8 = the ID, key 10 = the `GameActionType` name, data = the action class name, owner = the action's owner) for an action the game enqueued, and so gave an ID, then cancelled before it ran (`GameAction.BeforeCancelled`). Key 3 of `shop_purchase` is now the buyer (it was always the local player). | Harmony hooks (below), `RestSiteSynchronizer`, `TreasureRoomRelicSynchronizer`, `CrystalSphereMinigame` constructor and `CellClicked`, `ActionQueueSet.ActionResumed` |
| 13 | NetMessage | **Extension.** A message from another player, written when the game hands it to its handlers. Key 2 = sender net ID, 3 = message class name, 4 = the message's own `PacketWriter` serialization (no message-bus header), 5 = the build's message type ID (`MessageTypes.ToId`; prefer the name), 6 = `true` when the game had held the message until the local player reached its location (absent otherwise), 7 = the owning mod's manifest ID on a message type a mod declares (`""` when no loaded mod owns it; absent on game types), 8 = `true` when the game handed it to its handlers before the run started (released inside `RunManager.Launch`; written right after the session's start records). See "Co-op" below. | `RunLocationTargetedMessageBuffer.CallHandlersOfType` (private), `OnLocationChanged`; mods' types: `NetMessageBus.SendMessageToAllHandlers`, `RunManager.Launch` | Harmony hooks (below), `RestSiteSynchronizer`, `TreasureRoomRelicSynchronizer`, `CrystalSphereMinigame` constructor and `CellClicked` |
| 14 | ModState | **Extension (spgn-spec E13).** The mod-owned parts of the run save, at the first save of a run with mod state, after a resume, and after each later save that changed it (only the changes); with it, **boundary key 30** on room entries = their digest. See "Mod state" below. | `SaveManager.Saved` |
| 6 | Fault | Yes. A handler exception writes one fault and stops recording for that session; the tape is marked incomplete. Also written when a run resumes without a journal and when a truncated journal tail is cut on resume. | |
| 7 | Checksum | Checksum values: yes, when the game's `ChecksumTracker` is enabled (`record_checksums`, on by default). Full `NetFullCombatState` dumps: **off by default** (`dump_combat_states`), because they make tapes many times larger. | `ChecksumTracker.ChecksumGenerated` |
| 8 | RewardClaim | Yes: gold, relic, potion, special card on claim; card rewards once the index choice arrives; card removal once the deck choice arrives; skips. Key 2 is the game's own `Reward.RewardsSetIndex`, a fixed sort order per reward type (gold 1, potion 2, relic 3, special card 4, card 5, card removal 7; v0.113 adds card upgrade 8). Key 3 is the format's reward type (1 card, 2 gold, 3 potion, 4 relic, 5 card removal, 6 special card), mapped from the reward's class. **Extension: type 7 = card upgrade** (v0.113's `CardUpgradeReward`, v0.113 build only), written once the deck pick arrives, with its deck indices, like card removal; skips are written too. **Extension: key 9** = the reward owner's net ID. In co-op, teammates' claims are written too (see "Co-op"). | `RewardsSetSynchronizer.SelectLocalReward`, `RewardsSetSynchronizer.SelectRewardForPlayer` (teammates), `Reward.OnSkipped` |
| 9 | ShopBuy | Yes: kind, slot, model, price, upgraded; deck indices for card removal. **Extension: key 8** = the buyer's net ID. | `MerchantEntry.OnTryPurchaseUnsynchronized`, `MerchantEntry.InvokePurchaseCompleted` |
| 10 | RestOption | Yes, with deck indices and success. **Extension: key 5** = the player's net ID. | `RestSiteSynchronizer.AfterPlayerOptionChosen`, `CardPileCmd.RemoveFromDeck` |
| 12 | PlayResolved | Yes, after an auto-played card resolves. | `CardCmd.AutoPlay` |

**Every record** (all kinds above, from 0.3.0) also carries the decision-timing keys 22–28 ("Decision timing" below).

Other Harmony hooks: `EventSynchronizer.ChooseLocalOption` (event option), `CardSelectCmd.FromChooseACardScreen`
(card select), `RewardSynchronizer.SyncLocalObtained/SkippedRelic/Potion` (reward aux), `RunManager.CleanUp` (close for resume).
The hooks on private methods (`CallHandlersOfType`, `SelectRewardForPlayer`) are skipped with a log line, not a
failure, on a build that lacks them.

## Co-op (extensions to the Spirebird format)

Goal: a tape recorded on one player's machine holds enough to drive every player in a replay. The teammate needs no mod.

**How a teammate's decisions reach the local game** (from the v0.114.0 decompile, same in v0.111.0):
- In combat and for map votes, the teammate's actions run through the local `ActionExecutor` and their choice results
  through `PlayerChoiceSynchronizer`, so Action and Choice records already carry both players, with owner net IDs.
- Out of combat, every teammate decision arrives as a network message that targets a run location (`IRunLocationTargetedMessage`).
  `RunLocationTargetedMessageBuffer` passes it to the synchronizers' handlers through the private `CallHandlersOfType`,
  either at once or, if the local player has not reached that location yet, later from `OnLocationChanged`. Kind 13
  records it there, before the handlers run, so the message comes before whatever its handlers record.
- **The local player's own messages never reach `CallHandlersOfType`.** The local client sends its message and
  applies the decision directly. The host sends to peers only (`NetHostGameService.SendMessage`), and when it
  rebroadcasts a client's message it skips the sender (`BroadcastMessage(…, excludePeerId)`). So every kind-13 record
  is a teammate's; the recorder does not filter by sender.

**Messages recorded** (everything that passes through the buffer except the skip list): `RewardSelectedMessage`,
`RewardSetSkippedMessage`, `MerchantEntryPurchasedMessage`, `OptionIndexChosenMessage` (events and rest sites),
`VotedForSharedEventOptionMessage`, `SharedEventOptionChosenMessage`, `RestSiteSkippedMessage`, `RewardObtainedMessage`,
`GoldLostMessage`, `CardRemovedMessage`, `TreasureChestOpenedMessage`, `CrystalSphereRewardsMessage`, and any message
type a later build adds. **Not recorded:** messages in the game's `Messages.Game.Flavor` namespace
(`RestSiteOptionHoveredMessage`: hover highlights), and the six action-queue messages (`RequestEnqueueActionMessage`,
`ActionEnqueuedMessage`, `RequestEnqueueHookActionMessage`, `HookActionEnqueuedMessage`,
`RequestResumeActionAfterPlayerChoiceMessage`, `ResumeActionAfterPlayerChoiceMessage`), whose effect is already
recorded as Action, `hook_action`, `action_resumed` and Choice records. Map votes and pings do not use this buffer.

**Other records that now name the teammate:**
- RewardClaim for the teammate's claims (from `SelectRewardForPlayer`, which applies their `RewardSelectedMessage`)
  and skips (`Reward.OnSkipped` also runs for their skipped sets), with key 9 = owner. Card rewards and card removal
  complete with that same player's Choice record. Before this change, teammates' skips were already on co-op tapes, without an owner.
- ShopBuy and aux `shop_purchase` for the teammate's purchases: the game runs the purchase on the teammate's own
  merchant entries, so these were on co-op tapes before, labeled with the local player. Key 8 (ShopBuy) and key 3
  (aux) are now the buyer.
- RestOption key 5: the game reports both players' rest-site options; the deck indices are now kept per player.
- Boundary key 12: every player's HP, max HP, gold, deck CRC-32C, potions and relic count (relic IDs at run end).

**Combat end RNG (0.5.10).** The combat end boundary is written at `CombatEnded`, the last thing
`CombatManager.EndCombatInternal` does. Just before it the game raises `CombatWon`, and the combat screen's handler
(`NCombatUi.ShowRewards`) rolls the rewards after a wait. The wait is skipped under the Instant speed setting (every fast
replay) and for a boss under Fast with no death animation, and then the rewards were rolled before `CombatEnded`: the
boundary's Rewards RNG counter was 3-14 higher than at Normal speed (seen at every combat end of the 2026-12-06
re-record round trip). Since 0.5.10 the counters of a won combat are taken from a prefix on
`SaveManager.UpdateProgressAfterCombatWon`, which `EndCombatInternal` calls right before `CombatWon` and nothing else
calls: before the rewards at every speed. A lost combat raises no `CombatWon` and is taken at `CombatEnded` as before.
Tapes from older versions recorded under Fast or Instant have the post-reward counters at those combat ends (Cairn
Playback accepts either at a boss: `ReplayController.OnCombatEnded`).

Pending decision context (deck indices, card rewards waiting for a pick, shop purchases in progress) is kept per
player, so a teammate's choice no longer completes the local player's pending claim.

**A teammate's pick that arrives first (0.5.10).** A teammate's card, removal or upgrade reward is claimed by their
selection (`RewardSelectedMessage`) and then their pick (a player choice). The location buffer holds the selection
until this player reaches the teammate's location, while the choice is handled at once, so the choice can come first
(and a replay can feed them in that order). The game keeps such a choice under its choice ID, and each pass of the
reward's screen reserves the player's next choice ID and takes the choice held under it. Since 0.5.10 the Recorder
matches a teammate's choices to their reward the same way, by ID and not by order: on selection the reward waits for
that player's next choice ID (a choice already held under it completes the claim at once); an alternative such as skip
(an index past the cards) moves it to the following ID; a choice with a later ID means the screen was left, so the
reward stops waiting and the choice is held for the next selection. Before 0.5.10 the claim was not written when the
choice came first, and a pick after a skipped screen could be matched to the wrong reward (seen on co-op tapes
0HMKWXD21573 and UKZK8EKNGQ67 replayed, 2026-12-06 and 2026-12-08).

**Inferred, not yet seen in a played run:** a `RewardSelectedMessage` can arrive before the teammate's reward set
exists; `RewardsSetSynchronizer` then buffers it itself and applies it when the set begins, so its kind-13 record can
come well before the matching RewardClaim. Messages released from the location buffer (key 6) come right after the
location change, near the room-enter boundary.

**Mods' messages (0.4.2).** A message type a mod declares gets a type ID after the game's and passes
`NetMessageBus.SendMessageToAllHandlers`, but reaches the run-location buffer only if the mod registered it there
(Downfall's `PrismaticConfigMessage` does not). A prefix on `SendMessageToAllHandlers` therefore also writes kind 13
for a message whose type is not in `sts2.dll` when the bus hands it to handlers then (not set aside by the bus's own
buffering, at least one handler registered) and none of its handlers is a run-location buffer's (`ModNetMessages`).
Those records carry key 7. Messages released inside `RunManager.Launch` come before `RunStarted` starts the session;
they are held and written with key 8 right after the session's start records. Findings: spgn-spec
`design/mod-net-messages.md`.

The replay script in `src/Spgn` classifies kind 13 and `action_resumed` as information, so neither changes the
decision count or the discarded-decision integrity count. Teammate RewardClaim and ShopBuy records are inputs there,
as teammate ShopBuy records already were; a replayer that drives one player must filter by the owner key.

## Header

Keys 1–7, 9, 100–103 always; 104–106 when present; **extension: key 120** = each player's own unlocks, copied from preamble key 20 (below). **Extension: key 121** = the tape a branched tape was copied from, from preamble key 21 ("Replays and branched tapes", below). **Extension (0.5.8): key 122** = the platform and the build's `main_assembly_hash`, copied from preamble key 36 (below; spgn-spec E20). Key 6 (and preamble key 6) is `["cairn-recorder", <version>]`, for example `"0.3.0"`. The 0.2.2 package still wrote `"0.2.1"` here.
Tapes written before the rename (up to commit c617d78, including the three co-op test tapes) say `["spgn-recorder", "0.1.0"]`;
both names mean this recorder. Spirebird writes `["spirebird-recorder", <version>]`. The numbers this recorder adds
(record kind 13, result 3, integrity 9.8, the owner keys, boundary key 12, action and aux keys, per-player unlocks) are its own
extensions; readers should interpret them only when key 6 names this recorder, since another producer could use the
same numbers for something else.
**Not written:** 107 (Autoslay).

**Unaudited version** (header 9.7, preamble key 11): `false` for the game builds this recorder is built and checked
against (`Recorder.AuditedGameVersions`: v0.111.0, v0.113.0, v0.113.1 and v0.114.0, exact match), `true` for any other build. Spirebird uses
the same keys with its own list (v0.108.0 to v0.110.1), so the two recorders disagree on v0.111 and v0.113 tapes.

Integrity (key 9):
- 1 sessions: session records + 1. Equals Spirebird's value on every test tape.
- 2 rollbacks: resumes that went back in time. The recorder keeps the highest run RNG counter per stream seen at
  boundaries; a session record with any counter below it is a rollback (the game reloads from the room's entry save,
  so this happens after a save and quit once RNG was used in the room). **Spirebird writes 0 on every tape:** its scan
  reads key 3 of each record as an RNG map and stops at the first record where it is not, which is always the
  preamble (key 3 is the commit). FNLLXR25XG54 has 2 rollbacks by this count and 0 in its header. A rollback is a
  normal save and quit, so it does not mark the tape incomplete (Spirebird's intended rule would; it never triggers).
- 3 discarded decisions: inputs and choices recorded between the last room entry and a session record, which the
  reload undid. Counted with the replayer's own `ReplayScript` rules. Spirebird always writes 0.
- 4 multiplayer, 5 faults, 6 incomplete, 7 unaudited version (above). A half-written journal tail cut on resume is a fault and marks the tape incomplete.
- **Extension: 8 resume anchor**, only on in-progress tapes (below).

## In-progress tapes (extension)
While a run is going, the recorder also keeps a tape of it so far, so a replayer can replay up to where the run can
be resumed.
- **File:** `tapes/<journal name>_inprogress.spgn`, for example `A9AG619MXV6L_NECROBINDER_Standard_0_v0_114_0_inprogress.spgn`
  (the journal key: seed, character of `Players[0]`, game mode, ascension, game version). The name stays the same
  for the whole run, and each write replaces the file (written to `.partial`, then moved over it).
- **Written:** after every room-entry boundary and on save and quit, off the game thread, once the journal has caught
  up. Off with `write_in_progress_tapes: false`.
- **Removed:** when the run's journal is finalized (run end, a new run with the same key, or the stale-journal sweep).
  The final tape takes its place.
- **Records:** every record in the journal at the time of writing, nothing cut. A record the writer was still
  appending is left out, without marking the tape incomplete.
- **Header:** result (7.1) = **3, in progress** (Spirebird defines only 0–2). Floor (7.2) and act (7.4) are those of the
  resume point; score is 0. Integrity 9.8 = the anchor of the **last room-entry boundary**: the game saves on room
  entry and a resume restarts that room (inferred from the game's save points, and consistent with every resume
  on the test tapes), so everything after it would be undone by resuming (on a save and quit
  snapshot it is kept as context, the same records the final tape will have before its session record). Anchors are
  not unique on a tape (checksums, actions and other records share them), so a reader finds the resume point as the
  last room-entry boundary with that anchor. After a resume that is the room entry the game echoes while reloading.
  No room entry yet: no key 9.8. Sessions, rollbacks, discarded decisions, faults and incomplete are counted as for
  final tapes.
- **Replay script:** `ReplayScript` marks every record after the resume point `Discarded`.

**Extension:** run params (header and preamble key 5) carry key 7 = the game's custom-run flag (`RunState.IsCustomGame`).
v0.113 keeps that flag apart from `GameMode` (`None, Standard, Daily, Dread, Blitz`), so `GameMode` alone no longer says
whether a run was custom. Readers that do not know key 7 ignore it.

Run params key 5 (daily) is true when the run is in `GameMode.Daily` or the game has a daily date
(`RunManager.DailyTime`, set only when the daily screen starts the run). Before 0.5.10 it was the date alone, so a daily
started any other way (a replay, which must not set the date: it is what uploads the daily score) said false.

**Extension (0.2.0):** run params key 8 = each modifier's saved settings, an array beside key 4 (same order and
length), `null` for a modifier without settings. Each entry is the game's `SavedProperties` for the modifier
(`SavedProperties.From`, what the run save and run history write as `modifiers[].props`), grouped by type: key 1 ints,
2 bools, 3 strings, 4 int arrays, 5 model IDs (`CATEGORY.ENTRY`), each a map from the game's property name to the
value; key 6 names card and card-array properties, which are not recorded. Written only when at least one modifier has
settings. **Why:** the custom-run "character cards" modifier (`MODIFIER.CHARACTER_CARDS`) cannot be set up without the
character whose cards it adds (`CharacterModel`; the game throws without it), and before this only the game's
run-history file had it. Confirmed from the v0.114.0 game code: `CharacterCards` is the only modifier with a saved
property. Specified as spgn-spec E10; tested (`ModifierPropsTests`), not yet recorded in a played custom run.

**Extension (0.4.6):** run params key 9 = the run's start time, Unix seconds (spgn-spec E16): the game's
`RunManager._startTime`, which the run save and the run-history file write as `start_time` and which names the history
file `saves/history/<start_time>.run`. Left out when it cannot be read. **Why:** a tape recorded from a continued save
starts at a later floor, and a replayer that simulates the earlier floors needs that run's history file; without the
start time it can only guess among runs with the same seed. **Confirmed** from the v0.111.0 and v0.114.0 game code:
`InitializeShared` sets the field before `RunStarted` (where recording starts), to the current time for a new run and
to the save's `start_time` for a continued one, so a resume keeps the original run's value; `RunHistorySaveManager`
names the file from `RunHistory.StartTime`, copied from the save. Cost: 6 bytes (key byte, then a 5-byte uint) in the
preamble and 6 in the header, 12 per tape. Tested (`StartTimeTests`); **not yet checked in a played run.**

**Extension (0.5.5):** run params key 10 = the run's act model IDs in act order (spgn-spec E19), from `RunState.Acts`;
session key 10 = the same, read from the resumed run. Left out when they cannot be read. **Why:** the game draws the
acts at embark from the `act_selection` RNG, every player's unlocks and (single player) the profile's discovered acts,
and mods can change the draw with settings from their own config files; a continued save restores them from the save.
Before this a replayer had only the run-history file, which exists only for a finished run. **Confirmed** from the
v0.111.0 and v0.114.0 game code (`ActModel.GetRandomList`, `RunState.CreateForNewRun`, `ActModel.FromSave`). Cost:
about 15 bytes per act, some 50 bytes each in the preamble, the header and each Session record. Tested (`ActsTests`);
**checked in a played run**: tape F575183ZBYHX (0.5.8, 2026-12-07, one save and quit) has the acts in the header and
in its Session record, and replays clean without the act-changing mod's settings file.

**Extension (0.5.8):** preamble key 36 = {1 = the platform, Godot's `OS.GetName()` (`"Windows"`, `"Linux"`, ...),
2 = `main_assembly_hash` from the game's `release_info.json`} (spgn-spec E20); either is left out when it cannot be
read, and the key when neither can. The header copies it to **key 122**. **Why:** the Windows and native Linux builds
of one release have the same version (key 2) and commit (key 101) but a different `main_assembly_hash` (v0.114.0:
-1918903744 on Windows, -18123171 on Linux), so the game version a tape is from stays key 2 alone, and this records
which platform's build made the tape in case a platform difference is ever found. Nothing compares it. Cost: about
20 bytes in the preamble and 20 in the header. Tested (`GameBuildTests`); **not yet checked in a played run.**

## Decision timing (extension, spgn-spec E12)

From 0.3.0 every record says when it was written, and the local player's decisions say how long the game had waited
for them. The format, the reasoning and how readers handle segments are in spgn-spec `spec/extensions/cairn.md`, E12.
What the recorder does:

| Key | Written | From |
|---|---|---|
| 22 think | Local Action records the player asked for, local Choice records, local RewardClaim (gold, relic, potion, special card, skips), local ShopBuy, local aux `event_option`, `rest_option`, `crystal_sphere_click` | Active ms from the last ready moment to the input |
| 23 delta | Every record, 0 included | Ms since the previous record (`Stopwatch`) |
| 24 segment start | The preamble of a new run, the session record of a resume (the preamble of a resume without a journal), and the first record after a hand-off | Unix ms |
| 25 paused | When > 0 | `RunManager.IsPaused` setter (pause menu) |
| 26 unfocused | When > 0, not while paused | The root window's `FocusEntered`/`FocusExited` (`FocusWatch`) |
| 27 lag | When > 0 | Action: from `ActionQueueSynchronizer.RequestEnqueue` (local) or `ActionQueueSet.ActionEnqueued` (others); ShopBuy: from the purchase start |
| 28 speed | Segment start and after a change | `SaveManager.Instance.PrefsSave.FastMode` by name, `Engine.TimeScale` × 1000 |

**Ready moments** (where think time starts): every boundary; `ActionExecutor.AfterActionExecuted` for an action of
the local player or of no player; `ActionQueueSet.PauseActionForPlayerChoice` for the local player; `NOverlayStack.Push`
and `Remove`; `NMapScreen.Open` unless opened from the top bar; and each local input. All these members exist in
v0.111.0 and v0.114.0 (checked in each decompile); both builds compile.

**Why:** reproducing a playthrough faithfully includes how long the player took over each decision; Spirebird's
format has only start and resume times in seconds. Spire Codex journals have `ms` per row, which was the only
source until now.

**Size** (measured, spgn-spec E12): +6.7 to +8.1 KB on real 155–163 KB tapes (4.2–5.2 %), re-encoded with the gaps
of the same runs' Spire Codex journals.

Not yet seen in a played run. Inferred, not confirmed: that the root window's focus signals follow the operating
system's focus; that `PauseActionForPlayerChoice` covers every in-combat choice prompt.

## Mod builds (extension, spgn-spec E13 part A)

**Preamble key 30** (the header holds no copy; 0.4.1 and earlier copied it to header key 130): an array in the order of preamble key 4 (the loaded mods), one map
per mod: 1 source (1 = `mods` folder, 2 = Steam Workshop, the game's `ModSource`), 2 Workshop item ID (Workshop mods
only), 3 `false` when the manifest sets `affects_gameplay` to false (absent otherwise), 4 and 5 the first 16 bytes of
SHA-256 of `<id>.dll` and `<id>.pck` (the files the game loads, `ModManager.TryLoadMod`), 6 the number of the mod's
registered assemblies that have no file under its folder (present when above 0), 7 the patch summary
`[methods, methods outside UI code, digest (8 bytes)]`, 8 the sorted hashes of other DLLs loaded from inside the mod's
folder (its registered assemblies and any loaded assembly whose file is under the folder). No folder paths.

- **Patches** (key 7): every Harmony patch (`Harmony.GetAllPatchedMethods`, `GetPatchInfo`) is attributed to the mod
  whose assembly declares the patch method: the mod's registered assemblies, any assembly loaded from inside its folder,
  then the game's `AssemblyInfo.ModForType`. One line per patch, `<declaring type full name>.<method>(<parameter type
  full names, comma-separated>)\t<prefix|postfix|transpiler|finalizer>`; the digest is the first 8 bytes of SHA-256 of
  the lines sorted by ordinal comparison and joined with `\n` (UTF-8). Methods are counted once per mod. UI code is a
  method declared in `MegaCrit.Sts2.Core.Nodes`, `.Audio`, `.Animation`, `.Bindings.MegaSpine`, `.Localization`,
  `MegaCrit.Nodes`, `Godot` (and their sub-namespaces) or a namespace containing "vfx": a heuristic.
- **Preamble key 31** (0.4.1 and earlier also copied it to header key 131): patches whose patch method belongs to no loaded mod, by Harmony owner ID:
  `[[owner, methods, outside UI, digest], …]`, sorted by owner. Absent when there are none.
- **Session key 30:** the resumed game's inventory, only when it differs from the journal's preamble (a mod updated or
  added between sessions). **Branched tapes:** preamble key 21 gains **key 7** = the live game's inventory, only when it
  differs from the copied preamble's key 30.
- **When:** files are hashed once per launch in the background, starting when the game has loaded every mod; a run
  start waits at most two seconds for it and hashes what is left itself. The patch summary is read at run start (and
  resume, and branch).
- **Run end:** if any mod's (or unattributed owner's) patch summary differs from the session's start, a **Fault**
  record names them (`mod patches changed during the run …`, owners as `harmony:<id>`). Like every fault it marks the
  tape incomplete.

Tested (`ModInventoryTests`): round trip, tapes with and without mods, session and branch keys, digest rules.

## Mod state (extension, spgn-spec E13 part B)

The mod-owned parts of the game's run save, so a replay can give mods back the state they kept in the run.

**Source.** The run save **as the game wrote it**: on `SaveManager.Saved` (raised by `RunSaveManager.SaveRun` after
the file is written) the recorder reads `current_run.save` (`current_run_mp.save` when this machine hosts a co-op
run) back through the game's own save store. A co-op client writes no run save and so records no mod state. Config
files are never read.

**What is mod-owned.** The save's JSON is walked along the game's own type metadata
(`JsonSerializationUtility.DefaultResolver`, without the resolvers mods add). Per object it keeps:
1. every `props` entry of a mod-added model (a card, relic, enchantment or modifier whose type `ModelDb` and
   `AssemblyInfo.ModForType` place outside `sts2.dll`);
2. every `props` entry of a game model whose name is not a `[SavedProperty]` member that `sts2.dll` declares on the
   model's type or its base types;
3. every JSON member the object's `sts2.dll` type does not declare (`[JsonPropertyName]`, or a public property or field
   without `[JsonIgnore]`): BaseLib's `save_dict_*`, RitsuLib's `_ritsulib`.
Saved properties are not walked further (a card inside a mod relic's props is part of that relic's entry).

**Record kind 14, ModState.** Key 2 occasion: 1 run start, 2 resume, 3 changed. Key 3 the save-entries, each
`{1: JSON Pointer to the object ("" for the run), 2: owning mod ID (rule 1 only), 3: the kept members as CBOR}`;
JSON becomes CBOR as RFC 8949 section 6.2 says (text-keyed maps in the save's order, integers, 64-bit floats for other
numbers). Key 6 what was left out, by location only: `"<pointer>: private name"`, `"<pointer>: local path"`,
`"<pointer>: too large (<n> bytes)"`. Key 4 is part C's declared config (occasions 1 and 2), and since 0.5.7 also every
setting each loaded mod registers with BaseLib's `ModConfigRegistry` (bare entries after the declared ones; mods whose
manifest says `affects_gameplay: false` are not scanned); key 8 lists the mods so scanned, written only with key 4 or
6. Key 5 (code contract) is
not written. Key 7, occasion 3 only, lists what disappeared: `[pointer]` for a whole entry, `[pointer, member]` for one
member, `[pointer, "props", name]` for one saved property. A record is written only when key 3, 4, 6 or 7 has anything.

- **Occasion 1:** the first save of a new run that has mod state (after the privacy rules and `mod_state_exclude`).
  ARAM: Mayhem adds its modifier after the run's first save, so this can be a later save than the first room's. A
  `/modifiers/<i>` entry holding only saved properties equal to what E10 wrote for that modifier (run params key 8) is
  left out of this record.
- **Occasion 2:** on a resume, from the save the game loaded (read when the session starts), written right after the
  reload's room-entry boundary.
- **Built-up state:** the last occasion 1 or 2 record's state with every later occasion 3 record applied in order. The
  recorder keeps it in memory: the whole walked state of that save, before the size cap and with the modifiers the E10
  skip left out of the record (a reader takes those as present with E10's values). It starts again at each occasion 1
  or 2 record; a resume whose save has no mod state (no occasion 2) starts it empty.
- **Occasion 3** (since 0.4.5, on by default; `mod_state_changes: false` turns it off): after every run save, at a
  room entry or in the middle of a room, whose mod state differs from the built-up state. Only the difference: in key
  3 each entry that is new or changed, with only its new or changed members, and inside `props` only the new or
  changed saved properties (compared by name; one that moves to another group counts as changed); in key 7 what
  disappeared. A save that changes nothing writes nothing; there is no size threshold. The difference is taken before
  the size cap, so applying the record to the built-up state gives the save's mod state except what key 6 names; a
  saved property the cap leaves out is named by its index in the save's entry. Key 6 also names what the privacy rules
  drop that they did not drop at the previous save. Before a resume's occasion 2 is written (at the reload's room
  entry), saves are only kept; a save in between would be written as occasion 3 right after it.
- **Branched tapes:** nothing is written at the hand-off; later saves still give digests.

**Boundary key 30**, room entries only: a uint32, CRC-32C of the lines `<pointer>\t<members as compact JSON>`
(one per entry, the game's relaxed escaping, `JavaScriptEncoder.UnsafeRelaxedJsonEscaping`), sorted by ordinal
comparison, joined with `\n`, UTF-8. Written when the game saved since the last room entry and the save had mod
state (the game saves on the way into each room, `RunManager.EnterMapPointInternal`); on the reload's room entry it is
the resumed save's. The digest covers the entries after the privacy rules and `mod_state_exclude`, before the size cap
and before the E10 skip, so a replayer computes it from its own save the same way.

**Privacy** (spgn-spec E13 section 6). A member, object key or saved-property name matching, case ignored,
`token|secret|password|passwd|api_?key|auth|cookie|credential|session_?id|email|steam_?id|user_?name` anywhere in the
name is dropped; a string containing the user's home, AppData or game user-data folder is dropped. Both are named in
key 6 by location, never by value.

**Size cap.** Each kept member, and each saved property inside `props`, whose CBOR is over 4,096 bytes is left out and
named in key 6 (the same cap as E10). The cap is per member and per property rather than per entry, so a modifier
with many saved properties (ARAM: Mayhem's) keeps the ones that fit.

**Config** (`cairn-recorder/config.json`): `mod_state` (default `true`) turns all of it off; `mod_state_exclude`
lists mod IDs whose entries are left out (entries without a mod, such as `save_dict_*`, are not affected);
`mod_state_changes` (default `true`) writes occasion-3 records; `false` turns them off; `config_scan` (default `true`,
since 0.5.7) records every BaseLib config setting of the loaded mods in key 4, `false` only what they declare. Before
0.4.5 `mod_state_changes` meant
"also write the whole state at room entries", off by default, and the first launch wrote `false` into `config.json`;
a file without `config_version` (written since 0.4.5) is taken to hold that old default, so the recorder sets the key to
`true` and rewrites the file once. A failure while reading mod state writes one Fault record
(`mod state …; mod state not recorded from here`, which marks the tape incomplete like every fault) and stops mod state
for the session; the rest of the recording goes on.

Tested (`ModStateTests`): the walker on a save with each kind of mod data (the walker file is compiled into the
tests), the privacy rules and their key-6 locations, the digest's lines and escaping, the cap, the E10 skip, JSON to
CBOR, and a tape with a ModState record and a digest parsing with a valid CRC. On a run save from ARAM: Mayhem 0.10.3
in a test environment (v0.114.0, copied into `tapes/saves/`), the walker finds exactly one entry, the mod's modifier
(`/modifiers/1`), and nothing in the game's own data; the record is 2,852 bytes with nothing left out. In a running game
(2026-12-03, two played runs in the same environment, one with a save and quit and Continue): occasion 1 at the
first save (in the Neow room), occasion 2 right after the reload's room entry, equal to what the walker gives on the
save the game loaded, and boundary key 30 on every later room entry, equal to that save's digest; no faults. Occasion
3 as changes only (0.4.5) has run only in tests (`ModStateChangeTests`): a difference with added, changed and removed
entries, members and saved properties that, applied to the built-up state, gives the save's state; no record when
nothing changed; the cap inside a difference; a modifier left out for E10 that changes later.

**Cost of reading the save after every save.** `SaveManager.Saved` already led to a read of the run save after every
save since 0.4.0 (for the digest), so 0.4.5 adds only the difference. Reading, walking, the privacy rules, the digest
and the difference together take 2.4 ms on a 54 KB ARAM: Mayhem save and 3.1–5.8 ms on 84 KB late-run saves
(`ModStateChangeTests.CostOfReadingTheSaveAfterEverySave`, a desktop CPU, outside the game): about 75–180 ms per run of
about 31 saves, spread over the run.

## Picks on a mod's own screens (extension, spgn-spec E13 part E, 0.5.2)

For a mod that opens its own screen and applies the result itself, so the pick never reaches
`PlayerChoiceSynchronizer` (ARAM: Mayhem's rune picks in single player).

**Source.** The postfix on `NOverlayStack.Push` walks the stack. The first frame whose type a loaded mod owns (not the
game, Harmony, MonoMod, a Cairn mod or the runtime; async state machines count as their outer type) makes the screen
a mod's, whether the screen type is the mod's or the game's. A push with `CardSelectCmd` or `PlayerChoiceSynchronizer`
on the stack is skipped: a Choice record covers it. Every `TaskCompletionSource<>` field of the screen (its type and
base types) gets a continuation that runs synchronously when the task finishes, before the mod's own code applies the
pick, so the deck and the RNG counters are still as they were at the pick.

**Record kind 16, ModChoice.** Key 2 the local player, key 5 the screen's full type name, key 6 the field only when the
screen has more than one task, key 8 the result `{1: value type, 2: value}` (absent unless completed), key 10 the
outcome only when not completed (1 cancelled, 2 faulted, 3 no task found), keys 9 and 11 the run and player RNG
counters after the pick for the streams that moved since the push (absent when none moved), key 4 the call site
(`Namespace.Type.Method`) only with `mod_choice_call_site: true` (default off). Value types: 0 none or empty, 1 model
IDs, 2 deck indexes, 3 `[pile type, index]`, 4 int, 5 bool, 6 text, 7 list of int, 99 unsupported (type name and
`ToString()`, at most 200 characters). A `CardModel` is looked up in the owner's deck, then its combat pile, else
written by ID. A single model is written as a list of one.

**Choice wins.** The record is held back until the next other record or half a second, whichever comes first. A
Choice record (kind 2) of the same player written while the screen is open, or while its record is held, drops it, so
a mod that syncs its pick (Downfall, ARAM: Mayhem in co-op) gets only the Choice. Records still held at save and quit
are written first.

Tested (`ModChoiceTests`): every value type through a written tape (valid CRC), the trimmed keys, and the replay roles
(completed: input; cancelled: information).

## Deliberate differences from Spirebird tapes
- Recorder name and version in preamble key 6 and header key 6.
- The unaudited-version flag uses this recorder's list of builds, so it is `false` on v0.111 and v0.113 where Spirebird writes `true`.
- Rollbacks and discarded decisions are counted (above) where Spirebird writes 0.
- Reward claims can have type 7 (card upgrade), which Spirebird's format does not define.
- Runs that do not save are not recorded unless `record_unsaved_runs` is on. A Cairn Playback replay is never recorded, whatever that setting says (unless the test option `record_replays` is on, below); a run it hands over is recorded as a branched tape (below).
- Combat-state dumps are off by default.
- In-progress tapes (result 3, integrity key 9.8), which Spirebird does not write.
- Decision timing (keys 22–28 on every record, below), which Spirebird does not write.
- The co-op extensions ("Co-op" above): kind 13, owner keys on RewardClaim (9), ShopBuy (8) and RestOption (5),
  boundary key 12, Action key 6, aux keys 8–10 and `action_resumed`, teammates' reward claims, and the buyer as
  owner of `shop_purchase`. Readers that do not know them ignore unknown kinds and keys. Single-player tapes differ
  from before only by Action key 6, the `hook_action` keys, `action_resumed` records and the owner keys.

## Files
`%APPDATA%\SlayTheSpire2\cairn-recorder\` (Godot's user data folder). Before the rename to Cairn Recorder (mod ID
`SpgnRecorder`) it was `spgn-recorder\`. The first launch after the rename copies `config.json` and
`journals/*.journal` from that folder, so saved runs keep their journal, and changes nothing there. Tapes written
before the rename stay in `spgn-recorder\tapes`.
- `journals/<SEED>_<CHARACTER>_<GameMode>_<Ascension>_<game version>.journal`: live journal, concatenated CBOR records, flushed per record.
- `tapes/<SEED>_<yyyyMMddTHHmmssZ>_<victory|defeat|abandoned>.spgn`: finished tapes. Each is parsed back before the journal is deleted.
- `tapes/<journal name>_inprogress.spgn`: the tape of a run still in progress (above), removed when the run is finalized.
- `journals/<journal key>_branch_<yyyyMMddTHHmmssZ>.journal`: the journal of a run a replay handed over (below). Its in-progress tape is named after it the same way.
- `journals/<journal key>_rerecord_<yyyyMMddTHHmmssZ>.journal`: a replay re-recorded with the test option `record_replays` (below).
- `failed/`: journals that could not be finalized (kept, never deleted).
- `config.json`: `enabled`, `record_checksums`, `dump_combat_states`, `record_unsaved_runs`, `stale_journal_days` (30), `write_in_progress_tapes` (true), `record_replays` (false; a test option, "Replays and branched tapes" below).

## Lifecycle
- **New run:** preamble, ID table, run-start boundary. An existing journal with the same key belongs to a run that can no
  longer be resumed; it is finalized as abandoned and incomplete first.
- **Room entry:** the in-progress tape is rewritten.
- **Save and quit:** `RunManager.CleanUp` closes the journal and keeps it, and the in-progress tape is rewritten.
- **Resume:** a session record, then the run-start boundary. A resumed run with no journal starts a new journal marked incomplete.
- **Run end** (victory, defeat, abandon): run-end boundary, then the journal is turned into a tape off the game thread
  and the in-progress tape is removed.
- **Replay** (Cairn Playback): nothing is written, and existing journals and in-progress tapes are left as they are.
- **Hand-off** (the replay ends, the player plays on): a branched journal starts with the replayed records (below).
- **Launch:** journals untouched for `stale_journal_days` are finalized as abandoned and incomplete.

## Game versions
The mod builds for two game versions from the same source (`build.ps1 -GameTarget v0113|v0111`; the targets and their
flags come from `GameVersions.props`, see the README's "Game versions"). The v0113 build defines `STS2_0111_OR_LATER`
and `STS2_0113_OR_LATER`; the v0111 build only `STS2_0111_OR_LATER`. Both builds hook the same events; where v0.111
names a member differently, the v0.111 equivalent is used (under `#if !STS2_0113_OR_LATER`).
The v0111 target must be built against a v0.111 game copy (`-GamePath`): built against the default Steam install
(v0.114) it fails with CS0117 on v0.111-only members such as `OnTryPurchaseWrapper`. `build.ps1` reads the game's
`release_info.json` and stops unless `-GameTarget` is the newest listed build at or below that version.
Confirmed from a decompile of each version's `sts2.dll`; not yet exercised in either game.

The `v0113` target compiles against the installed game, which is now v0.114.0. v0.114.0 needs no target of its
own: the same source compiles against it unchanged, every hook target and parameter name used by the patches exists
in it (checked in the v0.114.0 decompile, and by applying all patches against its `sts2.dll`), and the events the
recorder subscribes to have the same signatures. The package's `min_game_version` stays 0.113.0.

| What | v0.113 | v0.111 |
|---|---|---|
| Run end | `RunManager.OnEnded` → `PostRunProgressUpdateResult.run` | `RunManager.OnEnded` → `SerializableRun` |
| Shop purchase start | `MerchantEntry.OnTryPurchaseUnsynchronized(inventory, ignoreCost)` | `MerchantEntry.OnTryPurchaseWrapper(inventory, ignoreCost)` and `MerchantCardRemovalEntry.OnTryPurchaseWrapper(inventory, ignoreCost, cancelable)` |
| Shop inventory | `RunManager.MerchantSynchronizer.GetLocalInventory()` | `MerchantRoom.GetLocalInventory()` |
| Treasure relics | `RelicsAwarded(results, bool)` | `RelicsAwarded(results)` |
| Custom-run flag (run params key 7) | `RunState.IsCustomGame` | `GameMode == Custom` (v0.111's `GameMode` is `None, Standard, Daily, Custom`) |

Every other hook target and its parameter names are the same in both versions. No event is skipped on v0.111.
The v0.111 package (`content/CairnRecorder-v0111`, generated) has the same mod ID and DLL name, with
`min_game_version` 0.111.0. Both game copies use the same user folder (`%APPDATA%\SlayTheSpire2`), so tapes from both
land in the same `cairn-recorder\tapes`; the header's game version tells them apart.

## Per-player unlocks (extension)

Preamble key 20, header key 120 and session key 20 hold a map from player net ID to that player's unlocks at the
start of the run, in the shape of the game's `SerializableUnlockState`: key 1 = unlocked epoch IDs (text), key 2 =
seen encounter IDs (text), key 3 = number of runs. Written for every player, single player included (one entry).

**Why:** the game offers cards from the owning player's own unlocks (`Player.UnlockState`, filled from each player's
profile through the lobby and kept in the run save), not the run's merged `RunState.UnlockState`, which in co-op is the
union of every player's. Keys 104–106 come from the merged state, so on a co-op tape they cannot recreate each
player's card pools: for example the Fool's pool drops its Fool2/5/7 epoch cards when that player has not revealed them.
A replay that uses the wrong unlocks gets different card offers (seen in the game: a Scroll Boxes bundle came out
Ki Whip instead of Ki Hop). The unlocks do not change during a run; the session record repeats them so a reader of a
resumed journal can check them.

## Replays and branched tapes (extension)

**While a replay runs, nothing is written.** Cairn Playback 0.9.10 exposes `CairnPlayback.PlaybackStatus`, which the
recorder reads by reflection (no reference to that mod; without it the recorder behaves as before):
`IsReplaying` (true from before the replayed run starts until the replay stops, finishes or hands off) and the event
`HandedOff(tape path, index of the last record the replay performed, reason)`, raised after `IsReplaying` turns false.
When a run starts with `IsReplaying` true, the recorder opens no journal and writes no in-progress or final tape.
This matters even though replays run with `shouldSave: false` (and so were already skipped by default): with
`record_unsaved_runs` on, a replay of a saved run has the same journal key (seed, character, mode, ascension, version)
as the real run, and starting a session would have finalized the real run's journal as abandoned and rewritten its
in-progress tape. Confirmed: the contract, from Cairn Playback's source (`PlaybackStatus.cs`, `ReplayController.cs`).

**Test option `record_replays` (0.5.6, off by default): re-record replays.** With it on, a run that starts with
`IsReplaying` true is recorded like any other run, into a journal of its own,
`journals/<journal key>_rerecord_<UTC time>.journal` (its in-progress tape is named after it), so the replayed run's
own journal and in-progress tape are still never touched. A replay that reaches the run's end gives a final tape as
usual; one that stops at the tape's last record before the run ended leaves the journal and its in-progress tape. No
hand-off branch is started (a recording is already open). It exists for the round-trip test (sts2-envs
`sts2env.ps1 rerecord`): the re-record is compared with the tape that was replayed (`tools/spgn-diff --pairs`). Real
play never needs it; leave it off.

**When the replay hands the run over, the rest is recorded as a new run that starts with the replayed tape.** That is
when the player makes their first own move after pressing Take over (single player; from Cairn Playback 0.9.14 Take
over only pauses the replay, Resume replay cancels it, and the hand-off is raised just before that move runs, so the
move is the branch's first new record), or a single-player in-progress tape's replay reaches its resume point. Co-op
replays never hand off.
- **Journal:** `journals/<journal key>_branch_<UTC time>.journal`, so the original run's journal and in-progress tape
  are never touched. Before recording goes on, it gets the replayed tape's records 0 to the performed index, copied
  byte for byte from Cairn Playback's copy of the tape (the original file is not read or changed), except:
  - The preamble gains **key 21** = where the tape came from: 1 = source file name, 2 = source CRC-32C as stored in its
    last four bytes, 3 = index of the last record copied, 4 = index of the last record the replay reported performed,
    5 = the replayer's reason, 6 = branch time (Unix seconds). The header copies it to **key 121**. A branch of a
    branch keeps only the latest source.
  - Records at the end of that range that `ReplayScript` marks discarded are left out. The replay never performed them;
    at the end of an in-progress tape Cairn Playback reports the tape's last record as performed, which includes the
    tail after the resume point.
  - A last `shop_purchase` aux whose ShopBuy follows it uncopied is left out too. The recorder writes a purchase as the
    aux summary and then the ShopBuy; a replay steps past the summary (an Info step) before it performs the ShopBuy,
    so a hand-off between them would keep the summary of a purchase the game never made. Confirmed in the game
    (2026-12-02): Take over in a shop, Playback reported record #73 (the summary of a card purchase) while its log
    shows the replay paused before #74 (that purchase's ShopBuy); 0.2.0 copied #73, 0.2.1 stops at #72.
  - A source with no preamble record gets the preamble of the live run (marked resumed), and a fault record says so. A
    source that is not an `.spgn` tape (a Spire Codex journal) contributes no records: the journal starts with the live
    preamble, an ID table and a fault record, and the tape is incomplete.
- **No boundary or session record is written at the hand-off.** The game does not reload anything, so the records
  before it stay valid; a session record would make `ReplayScript` discard the room so far.
- **Anchors** go on from the highest anchor since the copied records' last session record.
- **Afterwards** the branched run records like any run: the in-progress tape is written at once and after each room
  entry, and the final tape (usual name, new time) when the run ends. A source that was marked incomplete, or failed
  its CRC, makes the branched tape incomplete.
- **Quit without ending:** the replayed run is not saved (Cairn Playback sets it up with `shouldSave: false`), so it
  cannot be resumed. On `RunManager.CleanUp` the branched journal is finalized at once as abandoned instead of being
  kept for a resume.
- **If the player stops the replay without a hand-off, nothing is written.**

Purchases after Take over in a shop are recorded whole (confirmed in the game, 2026-12-02): a card (aux summary and
ShopBuy with slot and price) and a card removal (the deck pick's choice, the summary and the ShopBuy with its deck
index). Cairn Playback's move guard hooks `MerchantSynchronizer.PurchaseLocalEntry`, which runs before the recorder's
`MerchantEntry.OnTryPurchaseUnsynchronized` prefix, so the branched session exists when the purchase starts.

A card reward taken after Take over is recorded whole (confirmed in the game, 2026-12-02, Cairn Playback 0.9.16):
Take over was pressed on a rewards screen after the replay had claimed the gold (#33) and a potion (#34), and the
player then took the card reward. The hand-off came at that move with record #34 as the last performed one. The
branched tape copies records 0–34 byte for byte, then has the pick's choice record (index 2) and its reward claim
(the card), matching the card the Spire Codex journal logged for the same run, then the player's map move and the
next room. With Cairn Playback 0.9.15 the card reward screen had no move guard: a pick made there while the replay
still ran was not handed off, so the recorder (correctly, as the run was still a replay) wrote nothing for it.

Inferred, not confirmed in the game:
- A card reward or reward card removal that the replay opened before the hand-off and the player completes would be
  recorded without its reward-claim record (the choice record still appears): its pending context lives in game
  objects the tape cannot rebuild. With Cairn Playback's deferred Take over this needs the replay to have claimed the
  reward and the player to make the pick as their first move.
- The game state at the hand-off is exactly what the copied records produced. That holds when the replay had no
  divergence; after a divergence the copied records describe the tape's run, not the one the player continues.

## Dev console commands (extension, 0.4.0)

Spec: spgn-spec `spec/extensions/cairn.md`, **E14**. Game facts below are from the v0.114.0 decompile (confirmed in
code, not yet in a played run unless marked).

**Record kind 15, ConsoleCommand**, written when the game runs a command, before the command's own effects:
key 2 = the command name as typed; key 3 = the arguments (text, blanks removed, as the command receives them;
absent when none); key 4 = the issuing player's net ID; key 5 = the game action ID of the `ConsoleCmdGameAction`
that ran it (co-op only); key 6 = the command's `IsNetworked`; key 7 = its `DebugOnly`. Keys 6 and 7 are absent when
the game has no command of that name (a typo, or `help`, which the game answers itself), so such a record did nothing.

- **Hook:** the private `DevConsole.ProcessCommand(Player, string, string[])`, a prefix. Both of the game's paths end
  there: a typed line (`ProcessCommand(string)`, local, run at once) and a received one
  (`ProcessNetCommand(Player, string)`, run by `ConsoleCmdGameAction.ExecuteAction` on every peer). `clear` and `exit`
  are handled by the console window and never reach it, so they are not recorded.
- **Co-op:** in a real multiplayer run a command with `IsNetworked` is not run when typed; the game enqueues a
  `ConsoleCmdGameAction` (net form `NetConsoleCmdGameAction {cmd, inCombat}`), which the recorder already writes as
  an action record (kind 1). The command record follows when the action runs, with key 5 naming that action. Commands
  without `IsNetworked` run on the typing player's machine only.
- **Which commands change the run:** exactly the ones with `IsNetworked` (v0.114.0: act, afflict, ancient, block,
  card, damage, die, draw, enchant, energy, event, fight, godmode, gold, heal, kill, potion, power, relic,
  remove_card, room, stars, travel, upgrade, win). The others touch the profile, settings or UI (unlock, achievement,
  cloud, leaderboard, instant, log, …) and a replayer must not run them. `act` uses `Rng.UpFront` to generate rooms;
  `fight` without a seed argument uses a chaotic seed, which only the kind-17 record (below) keeps.
- **What enables the commands:** `NDevConsole` allows the debug-only commands when the game is modded
  (`ModManager.IsRunningModded()`), on a dev branch, or with `SettingsSave.FullConsole`. Cairn Recorder is a mod, so
  on a recording machine every command is available whatever the setting.

**Record kind 17, ConsoleResult (extension, 0.5.9; spgn-spec E14 part B):** the game's answer to the command, written right
after each kind-15 record's command returns or throws (the same hook, a finalizer). Key 2 = `CmdResult.success`
(absent when the command threw); key 3 = `CmdResult.msg`, trimmed, at most 200 characters (absent when empty); key 4 =
the seed the command gave an encounter's RNG; key 5 = the full type name of the exception when it threw. Records of
the command's own effects can come between the two (a `fight` leaves the room first). The seed comes from a postfix
on `EncounterModel.DebugRandomizeRng` (it returns the seed it rolled from v0.113.0 on; v0.111.0 rolls one from the
clock and returns nothing, so no key 4 there) and a prefix on `DebugSetRng(ulong)` (`fight <id> <seed>`), counted only
while a command runs. **Not yet seen in a played run.**

**Preamble key 32 / session key 32:** {1 = `SettingsSave.FullConsole`, 2 = the run's own
`ExtraFields.UsedDebugCommand`}. The game sets that flag whenever a debug-only command runs, and keeps it in the run
save, so a resumed run carries it even when the command was typed in a session nobody recorded.

**Header key 132:** {1 = full console at the start (preamble key 32.1), 2 = debug flag (preamble or any session key
32.2, or any recorded command with key 7 true), 3 = number of kind-15 records, 4 = how many of them have key 6 true}.
Written whenever the preamble has key 32 or a command was recorded, so a tape without key 132 comes from an older
recorder. **A tape used the console when key 132.3 > 0 or key 132.2 is true**; key 132.4 > 0 means it changed the run.

**Seen in the game** (2026-12-03, v0.114.0, single player, SAVFMT3ADC5Z): 11 typed commands, each recorded with the right
flags and player; header key 132 = {1: false, 2: true, 3: 11, 4: 9}; Cairn Playback 0.9.18 replays the tape headless
with no divergence.

**Size:** a command record is about 30–40 bytes (most of it the 8-byte net ID and the anchor); preamble key 32 and header
key 132 add about 12 bytes to a tape. A run without console use pays only those 12 bytes. Always on.

Confirmed by tests (`ConsoleTests`): records round-trip, the header tally (including a debug flag from a resume only),
older tapes have no key 132, kind 15 from another producer reads as unknown, and the replay script makes only a
run-changing command without key 5 an input.

**Extension (0.5.1):** record keys 33 and 34 = attention and offers (spgn-spec E17). Neither changes the run and
neither adds a record: each rides on the next record written and describes the gap before it.
- Key 33, attention: screens the players had open (deck, draw, discard and exhaust piles, settings, map, inspect
  screens; a teammate's screen from their cursor messages), hovers of at least 250 ms (cards, relics, potions, rest
  options; every player, through the game's `HoveredModelTracker`), emotes and end-turn and map pings. Entry:
  `[type, ago, duration?, slot, detail...]`, `ago` = ms from the start to the carrying record.
- Key 34, offers: card rewards, choose-a-card and choose-a-relic screens, treasure relics, rewards screens, shop stock
  and event options, the recording player's only. Models are entry net IDs from the tape's net-ID table.
Config: `record_attention`, `record_offers` (both on), `min_hover_ms` (250). Hooks: `SidePatches.cs`; reader:
`src/Spgn/TapeSideData.cs`. Tested (`SideDataTests`); **not yet seen in a played run.**
