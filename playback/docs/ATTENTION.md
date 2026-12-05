# Show attention (spgn-spec E17)

Cairn Recorder 0.5.0 writes what happened around the decisions: what the players looked at and signalled (record key
34: screens, hovers, emotes, pings) and what the game offered the recording player (key 35: card rewards, rewards
screens, shops, relic offers, event options). Neither changes the run. The format is spgn-spec
`spec/extensions/cairn.md` section E17; the design and size estimates are `design/more-data.md`. The reader is
`src/Spgn/TapeSideData.cs` (the same file as in Cairn Recorder).

## The option

**Attention: on/off** in the replay panel; `--cairn-show-attention` on the command line, or the environment variable
`CAIRN_SHOW_ATTENTION=1`, turns it on at start. Off by default. `AttentionShow.cs`.

Before a step is performed, the replay shows the entries of its record and of the records since the last step, in
the order they started:

- **The recording player's pile and deck views** (screen 6 with pile 1 draw, 3 discard or 4 exhaust, in combat;
  screen 5 deck) open as the game's own screens (`NCardPileScreen.ShowScreen`, `NDeckViewScreen.ShowScreen`) for the
  recorded duration divided by the replay speed, at most 3 s, and close (`NCapstoneContainer.Close`) before the step.
- **Everything else** is a line in the panel (the last four) and in the replay log (`attention: ...`): other screens,
  hovers, emotes, pings, teammates' screens and hovers, and the offers with their models resolved by the tape's
  net-ID table.

**Why it cannot change a replay:** the entries are never steps (the replay script ignores keys 34 and 35), the only
screens opened are look screens, closed before the step runs, and nothing is shown during a seek. A headless check
shows it only when asked (the environment variable), to test it.

## Checked

- `AttentionTests` on the spec's vector `cairn-attention.spgn`.
- Headless (sts2-envs `e17-attention`, 2026-12-05, Cairn Playback 0.9.44, Cairn Recorder 0.5.0): a single-player
  v0.114 tape and a co-op host tape, each as recorded and with keys 34 and 35 injected on 15 and 26 records (pile and
  deck views, hovers, emotes, card offers), checked with `CAIRN_SHOW_ATTENTION=1`. All 6 replays (co-op from both
  seats) clean, the same step counts as the tapes without the keys; the co-op replays opened 10 views each; the
  simulator reached the same end on both single-player tapes.

## Not done

- **Not seen with a played tape** yet (Cairn Recorder 0.5.0 has not recorded a played run).
- Teammates' views are lines, not screens: the replay shows the recording player's seat.
- Hovers are not drawn on the cards; emotes are not drawn at their screen position (the entries have the position,
  `NReactionContainer.DoRemoteReaction` could show them).
- Times are approximate: a view's wait is scaled by the replay speed, and entries whose record is not a step are
  shown with the next step.
