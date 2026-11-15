# SPGN Replay

A Slay the Spire 2 mod that replays a [Spirebird](https://spirebird.com) `.spgn` run tape inside the game.
You can step through it one recorded decision at a time or autoplay it at an adjustable speed. It reports the first
point where the game diverges from the recording.

Status: 0.1.0, built against game v0.113.0. Tapes recorded on another build (all current tapes are v0.111.0)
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

## Building
```powershell
.\build.ps1 -Install          # Release build, package in content/SpgnReplay, ZIP in artifacts, install into the game
dotnet test tests/SpgnReplay.Tests
dotnet run --project tools/spgn-info -- <tape.spgn> --summary --records
```
Tests read tapes from `tapes/` at the repository root (git-ignored). Copy tapes there; never point tests at
Spirebird's outbox. Tests whose tape is missing are skipped. `RunEndDeckCrcMatchesRunHistory` also needs the
matching run-history file copied as `tapes/<SEED>.run`.

## Layout
- `src/Spgn`: standalone tape reader (no game dependency): container, CBOR, typed records, net-ID table, deck CRC, replay script.
- `src/SpgnReplay`: the mod. Payload decoding (`TapeDecoding.cs`), run setup, controller, UI driver, overlay, tape browser.
- `tests/SpgnReplay.Tests`: reader tests and decoding tests against the installed `sts2.dll`.
- `tools/spgn-info`: command-line tape inspector.
- `docs/`: format notes and the step-back and old-build plan.

## Credits
The format description comes from studying Spirebird Stats tapes (no Spirebird code is included; Spirebird has no license).
The approach to driving rooms and screens follows the game's own AutoSlay bot. RunReplays (MIT, boardengineer)
and FasterSL were read as prior art; no code was copied from either.
