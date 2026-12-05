# More of the run than its decisions: attention and offers (E17)

Status: specified as [E17](../spec/extensions/cairn.md#e17-attention-and-offers-record-keys-34-and-35), written by
Cairn Recorder 0.5.0, read by Cairn Playback 0.9.44 (replay option "Show attention"). **Not yet seen in a played run.**
Game code read: `sts2.dll` v0.114.0 (decompiled with ilspycmd), checked by name in v0.111.0.

## Goal and rules

The user wants as much non-redundant data as possible: what was offered at each decision, what the players looked at,
and what teammates signalled. Disk size matters, replay memory does not. None of it changes a run, so none of it may
affect replay correctness, and old readers must ignore it (core 9.2).

## What the tape already has

| Item | Already on the tape | Rebuildable from the seed (cairn-sim) | Engine-free reader |
|---|---|---|---|
| Card reward options | the pick (Choice) or the skip (RewardClaim) | yes: `PlayerRng.Rewards`, unlock-filtered pools (E9), relic hooks | needs them (pick rates) |
| Rewards screen | each claim and skip | yes | mostly implied by claims |
| Shop stock | purchases only | yes: `PlayerRng.Shops` | needs it (what was passed over) |
| Event options | event ID (boundary 10), chosen index and page | yes, from the event's code and state; some pages are random (Neow, ancients) | needs option keys; index alone is meaningless |
| Relic offers (chest, choose-a-relic) | the relics taken (`treasure_relic`, claims) | yes: `TreasureRoomRelics`, grab bag from `UpFront` | needs the ones not taken |
| Choose-a-card (Discover …) | the Choice | yes: `CombatCardGeneration` | needs them |
| Map | votes (`VoteForMapCoordAction`, every change) and moves | yes: `act_{n}_map` from the seed alone | could use it; not recorded (below) |
| Rest-site options | boundary key 11 | yes | already there |
| Grid selections (upgrade, remove, transform) | the Choice | the offer is the deck | already there |
| Map votes and changes, end-turn ready/unready | Action records (`VoteForMapCoordAction`, `EndPlayerTurnAction`, `UndoEndPlayerTurnAction`) | — | already there |
| Shared-event votes | teammates' kind-13 `VotedForSharedEventOptionMessage` (E1) | — | already there |
| Pile views, hovers, inspect | nothing | no | — |
| Emotes, pings, teammates' screens and hovers | nothing: E1 skips `Messages.Game.Flavor` and the cursor messages | no | — |

Every gameplay offer comes from seeded RNG (non-seeded `Rng.Chaotic` is used only for cosmetics), so a correct
simulator rebuilds all of them. **Offers are recorded anyway, for engine-free readers** (stats, analysis, a viewer
without the game): the rule allows it, and they cost about 2 KB a run. They also give the simulator a check against
the game. Attention and co-op signals cannot be rebuilt at all.

## Hooks (v0.114.0)

| What | Hook | Players |
|---|---|---|
| Hover of a card, relic, potion | `HoveredModelTracker.HoverChanged(playerId)` → `GetHoveredModel` | all: the tracker runs in single player too (`RunManager.InitializeShared`), and teammates' hovers arrive in `PeerInputMessage` |
| Rest-site option hover | `RestSiteSynchronizer.PlayerHoverChanged` → `GetHoveredOptionIndex` | all |
| Local screens | `NCapstoneContainer.Open`/`Close` (+ `NCardPileScreen.ShowScreen` for the pile, `NMultiplayerPlayerExpandedState.Create` for the player), `NInspectCardScreen`/`NInspectRelicScreen` `Open`/`Close`, `NMapScreen.Open`/`Close` | recording player |
| Teammates' screens | `PeerInputSynchronizer.StateChanged` → `GetScreenType` | teammates (the game's `ScreenStateTracker` does not sync the local screen in single player) |
| Emotes | `ReactionSynchronizer.SendLocalReaction` (local), `HandleReactionMessage` (remote, private) | all |
| End-turn ping | `FlavorSynchronizer.SendEndTurnPing` (only when its 1 s gate let it through), `EndTurnPingReceived` | all; the event is v0.113+ |
| Map ping | `FlavorSynchronizer.MapPingReceived` (fires for local sends too) | all; v0.113+ |
| Offers | postfixes on `NCardRewardSelectionScreen.ShowScreen`, `NChooseACardSelectionScreen.ShowScreen`, `NChooseARelicSelection.ShowScreen`, `NTreasureRoomRelicCollection.InitializeRelics`, `NRewardsScreen.ShowScreen`, `NMerchantInventory.Initialize`, `EventModel.SetEventState` | recording player's screens |

## Design

1. **Keys on the next record, not new record kinds.** E12 rejected "offered" records because they shift record
   indices (which replayers report, and E11 copies) and need a hook per screen. A key on whatever record comes next
   avoids both: no index or anchor changes, no extra E12 timing, and the gap a key describes is exactly the one E12
   already times. Each entry carries `ago` (ms before the carrying record) and, for views, a duration, so a reader
   places it on the E12 timeline. A view open when a record is written is written when it closes.
2. **Two keys**: 34 attention (players), 35 offers (the game). A reader can take one without the other, and the
   recorder can turn either off (`record_attention`, `record_offers`).
3. **Compact values.** Models are entry net IDs from the tape's own net-ID table (1–3 bytes, versus 15–25 for a text
   ID); screens, piles and emotes are small numbers from tables in the spec, with the game's name as text for a value
   the table lacks; players are slots, not 8-byte net IDs; event option keys drop the event and the fixed parts.
4. **Filters.** Hovers under 250 ms (`min_hover_ms`) are passing glances and not kept; a teammate's screen under
   100 ms is overlay flicker. At most 64 entries per record, the rest counted.
5. **Fail-safe.** A failure in any of it turns E17 off for the session and leaves the recording running.

## Size

Measured counts per single-player tape (six tapes, 1,933–2,945 records, 155–216 KB): 23–30 combats, 23–32 card
rewards, 1–5 shops, 6–10 events, 3–4 treasure rooms, 155–280 turn starts (about half the player's).

| Item | Bytes per entry (encoder) | Per run | |
|---|---|---|---|
| Card rewards | 16 | ~0.45 KB | measured counts |
| Rewards screens | 15 | ~0.4 KB | measured counts |
| Shops | ~100 | ~0.25 KB | measured counts |
| Event pages | 60–100 | ~0.9 KB | ~15 pages, assumed |
| Relic, choose-a-card | 14–15 | ~0.2 KB | assumed |
| Screens (piles, deck, map, inspect) | 13–14 | ~2 KB | 150 a run, assumed |
| Hovers ≥ 250 ms | 13–16 | ~4.5 KB | 350 a run, assumed |
| Emotes, pings | 9–15 | < 0.5 KB | co-op |
| Teammate screens and hovers | 13 | ~6 KB per teammate | assumed |

**Single player: about +8 KB, 5 %** (offers 2 KB, attention 6 KB). The first played run will replace the assumed
rates with real ones; hovers are the part to tune.

## Not recorded, and why

- **Cursor positions and targeting arrows** (`PeerInputMessage`, up to 20 a second): about 1 MB an hour per player.
  Only its screen and hover changes are kept.
- **Map drawings** (`MapDrawingMessage`, strokes of 5–6 bytes a point): could be large while drawing, and the game
  keeps the drawings itself (`NMapDrawings.GetSerializableMapDrawings`). Later, if wanted: one snapshot per act.
- **The map**: the simulator rebuilds it from the seed alone (no profile input); about 300 bytes an act if an
  engine-free reader ever needs it.
- **Tooltips** (`NHoverTipSet.CreateAndRegister`): they follow the hovers already recorded; keyword tips add volume
  without much meaning.
- **Teammates' offers**: their screens are not on the recording machine.
- **Settings and pause** are screens (3, 10) and pauses are E12 key 25 already.

## Replay mode

Cairn Playback's option "Show attention" (off by default; a panel toggle, `--cairn-show-attention` on the command
line, or `CAIRN_SHOW_ATTENTION=1`). Before performing a record, the replay shows that record's key-34 entries in the order they
started: it opens the recording player's pile and deck views (the game's own `NCardPileScreen` and `NDeckViewScreen`)
for the recorded duration scaled by the replay speed (capped at 3 s), and puts emotes and pings on the overlay as
lines ("player 1 reacted ThumbUp", "player 1 pinged map node 3,4"). Teammates' screens and hovers, and offers, are shown as
overlay lines. Nothing it does reaches the run: it opens only look screens, closes them before the record is
performed, and is off during seeks (a headless check shows it only when asked, to test it). See Cairn Playback's
`docs/ATTENTION.md`.

**Checked headless** (sts2-envs `e17-attention`, 2026-12-05): a single-player v0.114 tape and a co-op host tape, each
as recorded and with keys 34 and 35 injected (re-encoded byte for byte otherwise), replayed with "Show attention" on:
6 of 6 replays clean with the same step counts, 10 pile and deck views opened in each co-op replay, and cairn-sim
reached the same end on both single-player tapes. Recorder: 167 tests (`SideDataTests`), builds for v0.111 and v0.114.

## Checking it in a played run

What only a played run can show (one single-player run, then one 2-player co-op run, in an sts2-envs environment with
Cairn Recorder 0.5.0):

1. Single player, a few floors: in a combat open the draw, discard and exhaust piles (button and hotkey) for a few
   seconds each; open the deck from the top bar; right-click a card to inspect it and a relic; hover cards in hand,
   relics and potions for about a second each; open the map from the top bar. Take a card reward, skip one, enter a
   shop, play an event with a relic option if one comes, open a chest. Then save and quit and continue once.
2. Co-op (host and joiner): send two emotes from each side, an end-turn ping, a map ping (click the voted node again),
   open the teammate's state (click their portrait), and hover cards while the other player watches.
3. Send both machines' tapes. The checks: the entries appear with sensible `ago` and durations, the offers match the
   screens, and Cairn Playback replays the tapes clean with and without "Show attention".
