# E13 part C with the Recorder's built-in declarations: results in a played run (2026-12-04)

This note covers the test of E13 part C (declared mod config, ModState kind 14 key 4; [`../spec/extensions/cairn.md`](../spec/extensions/cairn.md))
when the mod's manifest has no `spgn` key. In that case Cairn Recorder 0.4.4 uses its built-in entry
(`src/CairnRecorder/ModDeclarations.json`, which declares Downfall's `PrismaticOption`). An earlier test,
`R0JWRL121DGQ`, used a Downfall manifest edited to carry the key. This test used the stock Downfall 0.1.28.

Setup: game v0.114.0, Cairn Recorder 0.4.4, Cairn Playback 0.9.29 (0.9.30 after the fix below), BaseLib 3.4.9, and
sts2-envs environments `e13-builtin` (Downfall) and `e13-nodecl` (ARAM: Mayhem 0.10.3). Both environments used lean
recording.

## What was played

Tape `4B4ZBNTFM1FB` (Necrobinder, standard, A1) was recorded in three sessions:

1. The player set Downfall's Prismatic Option from its default, `All`, to `DownfallOnly`. They played to a floor-4
   combat, then chose Save & Quit.
2. Continue, a few turns of the floor-4 combat, then Save & Quit again.
3. Prismatic Option was set back to `All` first. Then Continue, the floor-4 combat finished, the player entered
   floor 5, and chose Save & Quit.

Tape `HB02ZJ4AAG4V` (ARAM: Mayhem, no Downfall) was recorded in one session: Neow, the rune, one room, then Save & Quit.

## Confirmed

- **The built-in entry is used.** Every session logs *"Downfall declares no mod config in its manifest; using Cairn
  Recorder's built-in declaration (PrismaticOption)."*, followed by *"Mod config declared by Downfall is recorded."*
- **Kind 14 key 4 holds the value at each occasion** (dump with `tools/spgn-dump`):

  | Record | Occasion | Key 4 |
  |---|---|---|
  | session 1, anchor 3 | 1 (run start) | `{Downfall: {PrismaticOption: "DownfallOnly"}}` |
  | session 2, anchor 5 | 2 (resume) | `{Downfall: {PrismaticOption: "DownfallOnly"}}` |
  | session 3, anchor 4 | 2 (resume) | `{Downfall: {PrismaticOption: "All"}}` |

  No mod was excluded, so key 6 is absent.
- **Playback applies the value in memory and the replay does not diverge.** The headless check (`sts2env check`) ran
  with the player's file at `All`. Playback applied `DownfallOnly` before the run started. At session 2's resume record
  it logged "as already applied". At session 3's resume record it applied `All`. The result was clean: 68/68 steps,
  78/78 recorded checksums, and 5 of 7 mod-state digests compared, none differing. The replay stops at the resume
  point (the floor-5 room entry), as it should for an in-progress tape.
- **The player's own setting is back after the replay.** The log says *"Mod config: the player's own values put back
  (Downfall PrismaticOption)"*, and after the game quit `Downfall.cfg` still read `All`.
- **A mod with no declaration gives the same tape as before.** HextechRunes is in the built-in list, but its entry
  has no `spgn` block. On its tape, the kind 14 record has keys 0, 1, 2, 3 and 23. That is the same key set, with the
  same single `/modifiers/0` entry holding `props`, as Recorder 0.4.0's ARAM tape `BC4CTTQ7JP0D`. The log has no
  declaration line. On the Downfall tape, the undeclared mods (BaseLib, Spire Codex, Spirebird Stats) do not appear in
  key 4.

## Fixed

- **Cairn Playback 0.9.30** (main `dc5f7fe`). When a later record changed a value that an earlier record had already
  applied, the log line named the earlier record's value as the player's own. For example, session 3's record logged
  *"All applied for the replay (the player has DownfallOnly…)"*. The value kept and put back was already right; only
  the message was wrong. It now names the player's own value, and says "the player's own value as well" when they are
  the same. Test: `AppliedLineNamesThePlayersOwnValueNotAnEarlierRecords`. The rerun in the game printed the corrected line.

## Not covered

- What PrismaticOption does in the game (the characters whose cards Kaleidoscope or Prismatic Gem offer) was not
  observed: no such relic came up in five floors. Only the clean replay shows that the value had no unexpected effect.
- A replay that starts when the player's own value equals the recorded one ("as recorded"), and a co-op run.
- Whether Downfall reads PrismaticOption again on Continue (at `RunManager.Launch`) was not confirmed. The session-3
  record is the recorder's view at resume. It is correct either way, because Playback applies it at the resume's place.
- The Recorder writes key 4 only in occasion 1 and 2 records. A change made during a session (in the mod settings,
  mid-run) is not recorded until the next resume. This follows the spec and was not exercised.
