# E1 keys 7 and 8 (mods' own co-op messages): results in a played run (2026-12-04)

This note covers the first played co-op run with the second E1 source, which records a mod's own network messages
(record kind 13 key 7 = owning mod, key 8 = handled before the run started; [`../spec/extensions/cairn.md`](../spec/extensions/cairn.md) E1,
findings in [`mod-net-messages.md`](mod-net-messages.md)).

Setup: game v0.114.0, Cairn Recorder 0.4.4, Cairn Playback 0.9.29, BaseLib 3.4.9, stock Downfall 0.1.28 (Workshop,
manifest without an `spgn` key), and sts2-envs environment `e1-modnet` (repro recording). The co-op used two game
copies on one machine (`sts2env coop`, `--fastmp` over 127.0.0.1): the host (net ID 1) with Downfall's
`PrismaticOption` set to `DownfallOnly`, and the joiner (net ID 1000) with `VanillaOnly`.

## What was played

Run `E0TVEN98PAA9` (host Ironclad, joiner Silent, standard, A1): Neow, the first combat, card rewards, the next room,
then Abandon Run from the host. Each seat wrote its own tape (114 records each, CRC valid).

## Confirmed

- **Downfall's `PrismaticConfigMessage` is on both tapes, with key 7 = `"Downfall"`** (dump with `tools/spgn-dump`):

  | Tape | Anchor | Sender | Payload (owner net ID, u64 LE; mode) | Key 8 |
  |---|---|---|---|---|
  | host | 3 | 1000 | `e803000000000000`, `00` = VanillaOnly | `true` |
  | host | 4 | 1000 | the same | absent |
  | joiner | 3, 4, 5 | 1 | `0100000000000000`, `02` = DownfallOnly | absent |

  Each payload carries the sender's own setting, so the records match both players' configs. Key 5 (type ID) is 36.
- **Key 8 is written when it should be.** On the host, the joiner's first message arrived while the host's run was
  loading, was buffered by the bus and released inside `RunManager.Launch`; the recorder wrote it right after the
  session's start records with key 8. The joiner's tape has no key 8: the host's messages reached the joiner after
  the joiner's run had started. The joiner's tape has three of the host's messages and the host's tape two of the joiner's: Downfall sends
  from its `Launch` postfix and again when a teammate's message arrives.
- **The game's own messages are unchanged.** `OptionIndexChosenMessage` and `RewardSelectedMessage` records have keys
  1–5 plus the E12 timing keys 23 and 26, the same as Recorder 0.1.0's co-op tape `GF3JAA623YPV` apart from E12; no
  key 7 or 8. No game message was recorded twice.
- **The joiner-side tape** is now seen too (E1 listed it as not yet seen).
- **Playback delivers the mod message and the replay does not diverge.** `sts2env check e1-modnet` replayed both
  tapes from both seats: 4 of 4 clean (45/45, 42/42, 45/45 and 43/43 steps). From the recording seat each message is
  an input step, for example *"#3 step 1: player 2 sends PrismaticConfigMessage (Downfall), which the recording game
  handled before the run started"*, and `host.Deliver` found Downfall's handler (no "nothing handles" or decode
  report). From the other seat the same records are Info steps, as designed.

## Fixed

Nothing: no bug found.

## Not covered and limits seen

- **Replaying from the non-recording seat gives that seat the recorder's mod config.** Replaying the host tape as
  player 2, Playback applied the host's declared `DownfallOnly` (E13 part C) to the local game, whose player is now
  player 2, who played with `VanillaOnly`; that value is on the tape only inside player 2's own (Info) messages. The
  host's own setting is not on the joiner's tape at all: a co-op client records no mod state, and a player's own
  messages are never recorded. The replays stayed clean; whether anything in these two rooms depended on the value was
  not checked. **Fixed in Cairn Playback 0.9.31** (cairn-playback `54e909e`): watching as a teammate, Playback no
  longer applies the recording player's declared config, and logs one line instead: "the recorded config belongs to
  player 1, who recorded the tape, not to player 2, whose seat this replay is seen from; not applied". Rerun of
  `sts2env.ps1 check e1-modnet -NoSim` with 0.9.31: 4 of 4 clean; the host tape from its own seat still applies
  `DownfallOnly`, and the joiner's tape carries no key 4.
- Key 6 (a deferred message) was still not seen; no game message was held for a location in this run.
- What Downfall does with the received mode (which characters' cards Kaleidoscope offers to each player) was not
  observed in the game.
- A run on two real machines (Steam networking) was not played; the loopback co-op uses the same message bus.
