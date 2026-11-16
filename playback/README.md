# SPGN Replay

A Slay the Spire 2 mod that replays a [Spirebird](https://spirebird.com) `.spgn` run tape inside the game.
You can step through it one recorded decision at a time or autoplay it at an adjustable speed. It reports the first
point where the game diverges from the recording.

Status: 0.4.2, built against the installed game (v0.113.1). Tapes recorded on another build (most current tapes are v0.111.0)
are expected to diverge; the replayer shows where. Stepping backwards and loading old builds are planned in
[docs/PLAN.md](docs/PLAN.md).

## Using it
1. Install (below) and start the game.
2. On the main menu, choose **Replay tape…**. The list shows every tape in each profile's `spirebird/outbox`,
   newest first, plus copies in the mod's own folder.
3. Pick a tape and press **Replay**. The tape is copied to `%APPDATA%\SlayTheSpire2\spgn-replay\tapes` and read
   from there; originals are never written.
4. A run starts with the tape's seed, character, ascension, game mode, modifiers and act order. The panel at the
   top right shows:
   - `step k / N`: recorded decisions (actions, choices, event and rest options, reward claims, shop buys).
   - The current record and what the replayer is waiting for.
   - The first divergence: RNG counters, HP, max HP, gold, deck checksum, potions or relic count that differ from a
     recorded boundary, or a decision the game did not offer.
   - **Step** performs the next decision. **Play/Pause** toggles autoplay. The slider sets 0.25–16 decisions per second.
   - **Skip** moves past a step the replayer is stuck on, after you do it by hand. **Stop** ends the replay and leaves the run open.
5. Each replay writes a log to `%APPDATA%\SlayTheSpire2\spgn-replay\logs`. It records the setup, every decision and every divergence.

The replay run is started with saving off: no current-run save, run history, progress or achievements.
Achievement unlocks and "card seen" marks are also blocked while a replay runs. If Spirebird Stats is loaded, it
records the replay as a new tape; the tape list warns about this.

## How it replays
- **Combat and map actions** are decoded with the game's own `PacketReader` and net action types, through the
  tape's own content-ID table, and enqueued with `ActionQueueSynchronizer.RequestEnqueue`, the path the UI uses.
- **Card choices** are answered through an automated selector on the game's `CardSelectorStack`, the hook the
  game's AutoSlay bot uses. **Card rewards** answer the reward screen with the recorded index.
- **Events, rest sites, rewards and treasure** are clicked with the game's own buttons (`ForceClick`). **Shop
  purchases** go through `MerchantSynchronizer`.
- **Boundaries** (room, act, combat and turn) are snapshotted inside the same game events Spirebird records from and
  compared with the recorded RNG counters and state anchor.

**Crystal Sphere:** the recorded board is compared with the generated one, and each divination switches to the recorded tool (Big or Small) and clicks the recorded cell.

**Relic choices:** the game's relic choice screen (used by `RelicSelectCmd` and by mods such as Ultimate Custom Run's Headstart picker) is answered with the recorded relic indexes, or skipped when the tape skipped it.
Multiplayer tapes are not supported.

**Save and quit:** the game saves at room entry and when a combat ends. Records after the latest save point and
before the resume were undone in the real run, so the replay skips them and carries on without reloading.

## Spire Codex journals (best effort)
The tape list also shows Spire Codex replay journals (`%APPDATA%\SpireCodex\replays\SEED-START.jsonl`,
`replay_version` 8, Spire Codex mod v1.4.0). They are imported into the same replay script and run with the same
Step, Play and Skip controls. The importer reads the file format only; no Spire Codex code is used.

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

**Shop purchases** are written as `"kind": "other"` with only the price paid, at normal and Blitz merchants alike.
The replayer buys the one stocked entry at that price (the five buys on 3MJEV8H4U1DM match the .spgn tape's prices).
When several stocked entries share the price, as every Blitz entry does at 0, the replay pauses: buy the same entry
by hand and press **Skip**, and the card pick or relic claim it opens is then replayed. In-combat hand selections
and remove or transform selections follow the same path as the tested ones but have not been seen in a journal.

**End of a won run:** after the last boss the game moves on with an act-change vote into the Architect's room; the
journal writes no act line there, so the importer adds it. Leaving after the Architect is the run's final exit, not a
save and quit, and a journal that reaches the Architect is reported as a victory (inferred; it has no victory marker).

**Blitz** (checked on 5N4GN1NF8L8Y): the next act starts in its ancient's room with no map vote, and a potion
discarded to make room for a reward is replayed. A .spgn tape drives Blitz merchants too: it has no ShopBuy record
there, but its shop_purchase record names the entry type (for example `BlitzMerchantColorlessCardRewardEntry`).
Both recorders write a purchase after the reward it led to, so the scripts move each purchase in front of it.

Known false divergence: the journal captures combat-start RNG at a slightly different moment from the game's
combat set-up event. On YZG7Z1T6S8HN the floor-27 `monster_ai` counter reads one higher than the game's, even though
the .spgn tape of the same run (captured at set-up) matches the game.

## Building
```powershell
.\build.ps1 -Install          # Release build, package in content/SpgnReplay, ZIP in artifacts, install into the game
dotnet test tests/SpgnReplay.Tests
dotnet run --project tools/spgn-info -- <tape.spgn> --summary --records
dotnet run --project tools/spgn-info -- <journal.jsonl> --records   # a Spire Codex journal as a replay script
```
Tests read tapes from `tapes/` at the repository root (git-ignored). Copy tapes there; never point tests at
Spirebird's outbox. Tests whose tape is missing are skipped. `RunEndDeckCrcMatchesRunHistory` also needs the
matching run-history file copied as `tapes/<SEED>.run`. The Spire Codex tests need both recordings of
YZG7Z1T6S8HN: the journal `tapes/YZG7Z1T6S8HN-1794780636.jsonl` and its `.spgn` tape.

## Layout
- `src/Spgn`: standalone tape reader (no game dependency): container, CBOR, typed records, net-ID table, deck CRC, replay script.
  `src/Spgn/Codex`: Spire Codex journal reader and script builder.
- `src/SpgnReplay`: the mod. Payload decoding (`TapeDecoding.cs`), run setup, controller, UI driver, Spire Codex
  driver (`CodexDriver.cs`), overlay, tape browser.
- `tests/SpgnReplay.Tests`: reader tests, Spire Codex importer tests against the .spgn tape of the same run, and
  decoding tests against the installed `sts2.dll`.
- `tools/spgn-info`: command-line tape and journal inspector.
- `docs/`: format notes and the step-back and old-build plan.

## Credits
The format description comes from studying Spirebird Stats tapes (no Spirebird code is included; Spirebird has no license).
The approach to driving rooms and screens follows the game's own AutoSlay bot. RunReplays (MIT, boardengineer)
and FasterSL were read as prior art; no code was copied from either.
