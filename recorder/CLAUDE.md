# Claude Code notes

## Mods: generic handling only

Never write product code that references a specific mod: no mod names, IDs, types or behaviour, and no per-mod
adapters, special cases or modelling. Handle mods only through generic mechanisms (mod inventory, declared config, mod
state, overlay-screen task completion as in spgn-spec E13 part E, net messages). If a mod can't be handled generically,
stop and report why, and list it as unsupported (for example `cairn-playback/docs/UNSUPPORTED-MODS.md`); don't add an
adapter. The only exception is an explicit override from the user for a particular case. Tests, test environments, docs
and surveys may name mods.

Standing exception (approved by the user 2026-12-07): BaseLib's config registry (`BaseLib.Config.ModConfigRegistry`)
may be read by reflection as a generic settings source, behind an interface, with BaseLib optional (absent or another
version means no scan, never a fault). No other BaseLib feature and no mod built on it may be special-cased. Design:
`docs/BASELIB-SETTINGS-SCAN.md`.

## Check every game build before merging to main (T0)

Before merging or pushing to main, commit everything, then run
`powershell -ExecutionPolicy Bypass -File tools\check-all-targets.ps1` and merge only if every line says OK, with zero
failed tests. For each game copy in `sts2-envs\builds` (v0.111, v0.113, v0.114, ...) it builds the mod for the target
`build.ps1` would pick (v0.114 builds as v0113) and runs `tests\CairnRecorder.Tests` against that game; nothing is
packaged or installed. A known failure gets `[Fact(Skip = "<reason, where it is tracked>")]`, never a by-eye pass. The
pre-push hook in `.githooks` runs it on any push to main (`git config core.hooksPath .githooks` turns it on); don't
skip it with `--no-verify`. The tiers are in `sts2-envs\TESTING.md`.
