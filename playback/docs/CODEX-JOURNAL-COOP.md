# Spire Codex co-op journals: replaying without the action stream

Status: **proposal, parked** (2026-12-03). Codex journal work is secondary to Cairn tapes for now; this note is where to
pick it up again.

## Where things stand

Cairn Playback 0.9.17 replays Spire Codex v10 co-op journals as co-op, from any seat (16 of 16 headless checks clean).
It does so by translating the journal into a tape. The translation relies on the **action stream** that v10 journals
carry (ptrlrd/spire-codex-mod#45, `docs/replay-journal-v10.md` in the Codex mod): a copy of the game's own replay
stream, with `action`, `hook_action`, `choice`, `action_resume` (with `new_action_id`) and `checksum` rows.

## The cost of the stream

Measured on the 8 journals that have it:
- The stream is 23–28% of each journal: 39 KB of 165 KB on the shortest run, 144 KB of 504 KB on the longest.
- About a third of that is checksums.
- The stream alone is roughly the size of a whole Cairn tape of the run (55–104 KB).

## Why it's partly redundant

The stream records **inputs** (what each player asked the game to do). The journal's other rows record **effects**
(what happened). Many of them describe the same events:

| Stream row | Existing journal row | What the existing row lacks |
|---|---|---|
| `NetPlayCardAction` | `play`, one to one, with owner, card handle `c` and target | the game's combat card index (`combat_card_index`) and raw target ID |
| `NetUsePotionAction` | `potion_used`, one to one | the potion slot; potion discards have no row |
| `NetEndPlayerTurnAction`, undo | `end_turn`, but one per side, not per player | who ended the turn and when; undos |
| `choice` | `pick`, only for some choices (8 of 13 in one sample) | the teammate's option indexes; choices made by index with no pick row |
| `NetVoteForMapCoordAction` | none: `room` gives the path, not each player's vote | every player's vote |
| ordering across players | rows are in execution order | enqueue order (probably not needed, since the replay waits for each action to run; inferred) |

## Proposal: fold the missing input fields into the existing rows

Instead of a second stream, a leaner journal would add what's missing to the rows it already writes:
- `combat_card_index` and the raw `target_id` on `play` rows;
- the potion slot on `potion_used`, plus a potion-discard row;
- `end_turn` per player, plus an undo row;
- a per-player map-vote row;
- option indexes on `pick` for every player, and a `pick` row for every choice;
- checksums as they are now, if wanted.

Playback's translator would build tape records from those rows, so replay keeps one code path.

**Benefits:**
- Saves most of the stream's non-checksum bytes, roughly 15% of a journal (estimate).
- Single-player journals get the same input data for free, so the separate best-effort single-player journal driver
  (`CodexDriver`, which matches card handles to live cards at replay time) could be retired.

**Costs:**
- The stream works today and is exact by construction: the game's own replay code writes it.
- Folding the fields in means changing the Codex mod (a new journal version) and re-checking every journal.

**Not workable:** deriving the missing inputs offline from today's rows. The game assigns combat card indexes at combat
start and to every generated card, so working them out means tracking every draw and every generated card. Doing the
matching live during replay is possible, but that is a second driver, the thing this design avoids.

## To pick this up

1. Agree the field list with the Codex mod (PR #45's branch `replay/coop-journal-v10`, or a v11).
2. Teach Playback's journal translator (`src/Spgn/Codex`) to build tape records from the folded fields, keeping the
   stream path for v10 journals already recorded.
3. Re-run the headless co-op checks from every seat (`sts2-envs`, `check NAME`), and compare sizes with the stream
   version.

Source: the analysis in the "Replay Codex co-op journals as co-op" session, 2026-12-03.
