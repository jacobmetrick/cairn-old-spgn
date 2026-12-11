# Sweeps: the combat loader, step back and Back, headless

Repeatable versions of the measurements in `docs/UNDO-VIA-SIMULATOR.md` §8, which were run by scratchpad scripts
(`stage.ps1`, `roomsum.py`, `loadsum.py`, `contdiff.py`, `loaddiff.py`, `gaps.py`) until 2026-12-07.

| File | What it is |
|---|---|
| `Invoke-Sweep.ps1` | The runner: puts a set's inputs in an sts2-envs environment, launches the headless, muted check through `sts2env.ps1 check` with the sweep's switches, then summarizes |
| `summarize.py` | The summarizer: one row per room (or case), totals, and the comparison with a baseline (exit code 1 if a row got worse) |
| `savediff.py` | Not a sweep: diffs the engine's room saves (`cairn-sim seek --all`) with the game's own (`gsave-*-roomentry-*.json` from a replay with `--cairn-measure-undo --cairn-measure-dump-saves`), field by field, leaving out what the game rebuilds or never reads (§8.39) |
| `back-cases.tsv` | The Back hand plan (the `backtest` env of Playback 0.9.79) as `--cairn-check-back` cases |
| `back-v0111.tsv`, `back-more.tsv` | More Back cases (§8.28), each run on the input set of its name: v0.111.0 and v0.114.0 |
| `baselines\SET.tsv` | One row per room (per room and pass for step back, per case for Back): the result to compare against |

## Running

From sts2-envs, in an environment of its own (the sweep replaces its tapes folder), made with the Playback build to
test:

```powershell
.\sts2env.ps1 new sweep-loader -Lean -ModsFrom C:\path\to\mods-with-CairnPlayback
.\sts2env.ps1 sweep sweep-loader -Kind loader          # 89 rooms, ~10 min
.\sts2env.ps1 sweep sweep-loader -Kind stepback        # 19 rooms, two passes, ~15 min
.\sts2env.ps1 sweep sweep-loader -Kind back            # 13 cases, one whole tape each
.\sts2env.ps1 sweep sweep-loader -Kind loader -Set loader-more
.\sts2env.ps1 sweep sweep-v0111 -Kind loader -Set loader-v0111   # a v0.111.0 env with Playback built for v0111
.\sts2env.ps1 sweep sweep-loader -Kind loader -Set loader-l865 -WholeTape   # the whole tape, a jump in every fight
.\sts2env.ps1 sweep sweep-loader -Kind back -Set back-more       # Crystal Sphere's left-open overlay (v0.114.0)
.\sts2env.ps1 sweep sweep-v0111 -Kind back -Set back-v0111       # Tiny Mailbox's offered screen, the Fake Merchant
```

`-Trials` (Invoke-Sweep.ps1 itself: `.\tools\sweeps\Invoke-Sweep.ps1 -Env NAME -Kind loader -Set SET -Trials`) also
loads the engine state at each of a fight's decisions from its first and compares each with the reference checksum:
the `trials` and `trials_equal` columns, against `baselines\SET-trials.tsv`. A room with fewer equal trials than its
baseline row counts as worse. The baselines with them: `loader-v0111-trials` (The Hunt's, Armaments' and Phantom
Blades' rooms), `loader-l865-trials` and `loader-l865-tape-trials`.

`-WholeTape` (loader only) replays the set's tapes in `full\` from their first record instead of its start files, with
`--cairn-measure-undo-load-jump=last` and no guard: in every fight a load to its last decision (and with `-Trials`, to
each decision), then on. A row per fight, named `TAPE@FIRST` (its first decision's record). A fight is clean if the
replay is clean or first differs in a later fight; the fight it differs in gets the replay's result, and the fights after
it `after-divergence`. Its baselines are `baselines\SET-tape.tsv` and `SET-tape-trials.tsv`. It covers fights whose
room save from the engine doesn't match the game, where a start file can't be used.

`-Playback DIR` runs the sweep scripts of another checkout (a worktree). Results go to
`envs\NAME\results\sweep\SET-TIME\` (`rows.tsv`, `summary.txt`, the check's own files). After a change that is meant
to move the numbers, copy the new `rows.tsv` over the baseline (keep the `#` line saying where it came from).

A single Back check needs no sweep: `.\sts2env.ps1 check NAME -Back 304:3 -PlaybackArgs --cairn-engine-states`.

### On Linux (the solomon CI)

The solomon CI's full tier (nightly) runs the same sets as `Test.ps1 full` on the native Linux game, with no
PowerShell: sts2-envs `ci/solomon/cairnci.py sweep` is the Python counterpart of `Invoke-Sweep.ps1` (same switches,
inputs, order and baselines) and runs this folder's `summarize.py` from the checkout it tests. To change a sweep's
switches or sets, change both. Setup, results and the Linux-only differences are in sts2-envs `ci/solomon/README.md`
(step 6); on 2026-12-08 (Playback 0.9.98) every set equalled its baseline there.

## Kinds and sets

- **loader** (`--cairn-measure-undo-load-jump=mid -notrials -guard`, stopping at the next room): each room's fight
  jumps by an engine load to its middle decision, with the load guard, and plays on. A row says whether it jumped,
  whether the state was checksum-equal at the target, and whether the room played clean to its end.
  - `loader-rooms`: every fight room of 0VSKKWZQY9D2, ER0ZY92QYFGU, LHDBKP9JATAT (89; v0.114.0).
  - `loader-more`: §8.20's v0.114.0 rooms: Thieving Hopper steal then kill (2Q8ER2S6B9XM f19, ERFLJ51GL2PP f19,
    N5WQALPVD6BR f22), Fat Gremlin escape (ERFLJ51GL2PP f9) and kill (N5WQALPVD6BR f11), Gremlin Merc (2Q8ER2S6B9XM f6).
  - `loader-v0111`: §8.20's v0.111.0 rooms: The Hunt kill (NMNC7U0MFERB f24), Hopper flee (LB8XDS1UKDKM f20), Kunai /
    Letter Opener / Charge (ST60VAQ1W5RV f8, f11, f45), Shuriken (14_10_2026_1P f11), Metronome (26_10_2026_1P f38),
    Demon Tongue (96Q473680MAC f42), Whispering Earring (YFP3NGN47W5D f34), selects the game settles: Charge
    (5BQ4H4HN08VR f28), Armaments (P8XD0G5B7FMD f31), Photon Cut (Q2KTXBGM3L8N f43), Seeker Strike (ZY3Z4DM04F41 f17);
    and Phantom Blades' Shivs (04_10_2026_1P f7, Byrdonis, records #459-#557; §8.26), added 2026-12-10: 14 rooms.
  - `loader-l865` (v0.114.0, added 2026-12-10, §8.37): the played, console-heavy L865GRZWSP5A, whose loads §8.31-8.36
    fixed. Start files: 14 fights, floors 2, 4, 5, 6, 7, 9, 11 and, since the engine's room saves match the game's
    for every floor (§8.39), 14, 19, 21, 23, 33, 46, 52. With `-WholeTape` (`loader-l865-tape`): all 16 of its
    fights with more than one decision. Floor 4's start-file row (two Corpse Slugs, the first killed before the jump) is
    clean since 0.9.119 (§8.40): a guard write paired the survivor with the dead slug.
- **stepback** (`stepback-rooms`, 19 rooms): pass `in-fight`, 15 Backs after 8 fight decisions; pass `rewards`, 8 Backs
  from the room's last reward decision. A row counts the Backs, their path (copy, engine, game), how many were
  checksum-equal to the reference, and whether the room played clean to its end.
- **back** (`back-cases.tsv`, 13 cases, on `loader-rooms\full`): each case replays a whole tape, steps back at a record, and plays
  on to the tape's end. Pass: clean, with every Back landed. `-Set SET` runs the cases of `SET.tsv` on `SET\full`:
  - `back-v0111` (v0.111.0): a Back inside the rewards screen Tiny Mailbox's HEAL offers (05_10_2026_1P), and the
    Fake Merchant's three purchases (18E0P229R2SD).
  - `back-more` (v0.114.0): Crystal Sphere's mini-game overlay, closed before the event's copy (29NTCMDF6R1Q);
    Battleworn Dummy's fight, the event's copy written back over it (ER0ZY92QYFGU, §8.33).

## Numbers (2026-12-07, Playback 0.9.90, engine 8ea26722)

| Set | Result | Against the last hand-run numbers |
|---|---|---|
| loader-rooms | 85/89 (0.9.96: 86/89; 0.9.119: 88/89, 19 guard writes, §8.40) clean to the room end; 87/89 jumped, all 87 checksum-equal at the target; 31 guard writes | 0.9.72's 77/89 (`guard-fwd`, 84 equal); the combat-loader session's latest by hand, 82/87 (0.9.76). On 0.9.85 the sweep gave 82/89: the 3 Exoskeleton rooms hung because the measurement read the move table only from the work folder (fixed in 0.9.89) |
| stepback-rooms | in-fight 19/19 (255 Backs); rewards 19/19 | §8.18 (0.9.82): 19/19 and 17/19. On 0.9.85 the sweep gave the same as §8.18. Since 0.9.89, 22 Backs by the copy+game path arrive with a checksum that differs from the reference (0 before), and play on clean |
| loader-more | 6/6 | §8.20 (without the guard): 3/6; 4/6 on 0.9.85 |
| loader-v0111 | 8/13 (0.9.96, engine 8e745feb: 11/13, 206/206 trials equal, docs 8.27; 0.9.113 with 04_10_2026_1P f7: 12/14, 236/236) | `o111-mid`: 8/13 |
| loader-l865 | 0.9.119 (§8.40): start files 14/14 clean, 14 jumps all equal, trials 120/120 (0.9.118, §8.39: 13/14, 120/120; 0.9.115, engine 30f58e58: 6/7, 94/94); whole tape 16/16 fights clean, 16 jumps all equal, trials 130/130 (§8.37) | `hunt-l865` by hand (§8.36): 130/130, 16/16 |
| back-cases | 9/9 (0.9.97: 13/13 with the four §8.28 cases). back-v0111 2/2, back-more 1/1 (0.9.105, §8.29) | 8/9 on 0.9.85: `card-choice` wrote back the copy of #151 while the game waited inside that action (fixed in 0.9.89) |

What the v0.111 rooms do and don't test: The Hunt kill, Shuriken, Charge and Armaments jump and play on clean; Photon
Cut and Seeker Strike jump equal and differ later. The Hopper flee (LB8XDS1UKDKM f20) and Charge at ST60VAQ1W5RV f45
differ right after the room's start, before the jump: the engine's room save on v0.111.0, not the loader. Metronome,
Demon Tongue, Kunai, Letter Opener and Whispering Earring's rooms never jump, so the loader isn't tested there and their
rows only guard the room's replay (Kunai and Letter Opener: no fight decision in that room, §8.20; Demon Tongue: a
difference at an event before the fight; Metronome and Whispering Earring: not looked into). Those cases need a
start file at a room with a fight, or a v0.114.0 tape (played run 8).

Phantom Blades' room (04_10_2026_1P f7) jumps equal from #463 to #510, plays clean to the room's end (through The
Hunt's kill at #553), and all 30 trials are equal. On v0.111.0 Phantom Blades gives a Shiv Retain when it enters
combat, and the loader gives the Shivs it makes that Retain twice over: `Hook.AfterCardEnteredCombat` for each card it
creates (§8.26), and Phantom Blades' own `AfterApplied` (`CombatLoadPowerData.KeywordOnApply`, §8.27). A scratch build
without either (2026-12-10, 0.9.113) got 9/30 trials equal, every one from #491 differing, the jump not equal and the
replay diverging at #534 on a Shiv play. Without the hook call alone it was still 30/30, so this room catches a loss
of the Retain, not the hook call by itself.

Not covered: v0.113.1. Its only tapes with these cases (Headbutt, Conductor's Baton, Whispering Earring) were
re-recorded in another environment's profile and diverge at their first fight's end in a fresh profile (§8.20), so a
loader sweep on them would measure the tapes, not the loader.

## Inputs

In sts2-envs, `regression\tapes\sweeps\SET\` (git-ignored copies, never the originals): the start files
(`*.cairnstart.json`, room saves the engine made with `cairn-sim seek --all`, kept for rooms with a fight), `full\` with
their tapes, and `undo-load-ref.tsv` (tape, record, the game's state checksum before that combat decision in a normal
replay, from the combat dumps of §8.8), which the loader and step back compare against. They were copied from the
environments of §8: `guard-fwd` (loader-rooms), `stepback` (stepback-rooms), `sw-mid` (loader-more), `o111-mid`
(loader-v0111). `loader-l865` was made on 2026-12-10 with engine 30f58e58 (`cairn-sim seek --all` on the tape's JSONL
from `tape-convert`; the start files that don't match the game left out) and a plain replay with
`--cairn-measure-undo-combat` (Playback 0.9.115, env `l865-ref`; the same 148 checksums as `hunt-l865`'s). The Back sets `back-v0111` and `back-more` hold only `full\`, copied from `regression\tapes\v0111` and
the monorepo's `playback\tapes`.
