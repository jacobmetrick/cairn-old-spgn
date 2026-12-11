# Claude Code notes

**Frozen old world (2026-12-10).** This repository is now `jacobmetrick/cairn-old-spgn`; the Cairn mods are being rebuilt
on the `.cairn` format in the new `jacobmetrick/cairn` (local checkout `C:\Users\jacob\Development\cairn`; this one is at `C:\Users\jacob\Development\cairn-old-spgn`). Change
this repository only to keep the old mods runnable for replaying `.spgn` tapes and re-recording old scenarios.

The Cairn monorepo: `recorder/` (Cairn Recorder mod), `playback/` (Cairn Playback mod), `spec/` (the SPGN format
specification and its vectors) and `engine/` (the Spire Mentor engine, a squashed subtree: `docs/ENGINE-SUBTREE.md`).
Each folder has its own `CLAUDE.md` with its build and T0 notes; read the one for the folder you work in.

## Mods: generic handling only

Never write product code that references a specific mod: no mod names, IDs, types or behaviour, and no per-mod
adapters, special cases or modelling. Handle mods only through generic mechanisms (mod inventory, declared config, mod
state, overlay-screen task completion as in the spec's E13 part E, net messages). If a mod can't be handled
generically, stop and report why, and list it as unsupported (for example `playback/docs/UNSUPPORTED-MODS.md`); don't
add an adapter. The only exception is an explicit override from the user for a particular case. Tests, test
environments, docs and surveys may name mods.

Standing exception (approved by the user 2026-12-07): BaseLib's config registry (`BaseLib.Config.ModConfigRegistry`)
may be read by reflection as a generic settings source, behind an interface, with BaseLib optional (absent or another
version means no scan, never a fault). No other BaseLib feature and no mod built on it may be special-cased. Design:
`recorder/docs/BASELIB-SETTINGS-SCAN.md`.

## Merge and push without asking (user's rule, 2026-12-08)

Work in your own worktree (`.claude\worktrees\<name>`), never the shared main checkout. When your work is done and
its checks pass, merge it into `main` and push `main` to origin yourself; don't ask the user first. Never clobber main:
`git fetch`, then rebase onto or merge in the latest `origin/main`, resolve conflicts keeping both sides' work, rerun
the checks, and push with a plain (non-force) push. If the push is rejected, repeat from the fetch. Still ask first for
force pushes, pushes to other people's repos, and the fork's `main` (jacobmetrick/spire-mentor; Cairn engine work goes
to its `cairn/*` branches). This rule holds until the mods go public on the Workshop, when the user may tighten it.

## Fast checks (T0) before merging to main

Commit everything, then run `powershell -ExecutionPolicy Bypass -File tools\check-touched.ps1`: it runs the T0 of each
folder the branch changes against `origin/main` (`-List` shows which, `-All` runs all of them) and merge only if it
says OK. The per-folder commands are in each folder's `CLAUDE.md`; engine changes run `cargo nextest` and doc tests
for the touched crates. The root `.githooks/pre-push` runs it on any push to main (`git config core.hooksPath .githooks`
turns it on); don't skip it with `--no-verify`. Game builds come from `sts2-envs\builds` beside the main checkout. The
tiers are in `sts2-envs\TESTING.md`.

## Data and installs

- Never install into the real game's `mods` folder unless the user asks; tests use the copies in `sts2-envs\builds`.
- Tapes, saves and run files are the user's data: copy them into `recorder/tapes/` or `playback/tapes/` (git-ignored)
  for tests, never commit them. Don't print Steam IDs or tokens. After adding tapes there (main checkout), run
  `bash ci/solomon/sync-inputs.sh tapes` in sts2-envs (Git Bash, SSH agent unlocked) so the solomon CI's tests have them
  too; otherwise those tests skip there.
- Each mod is packaged for the Workshop from its own folder (`recorder/build.ps1`, `playback/build.ps1`). Don't
  publish to the Workshop without an explicit request.

## Cross-folder changes

A spec extension (an `E` entry) usually changes `spec/` (text, schema, vectors), `recorder/` (writer) and `playback/`
(reader) together: make it one branch and run all three T0s. `recorder/src/Spgn` and `playback/src/Spgn` are still two
copies of the reader, and `playback/src/CairnPlayback/ModSaveWalker.cs` and `ModStateCore.cs` copy recorder code; keep
each pair in sync in the same commit.
