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
cairn-recorder `docs/BASELIB-SETTINGS-SCAN.md`.

## Fast check (T0) before merging to main

Run `powershell -ExecutionPolicy Bypass -File tools\check-vectors.ps1` and merge only if it says OK (about 30 s once
built). It regenerates the golden vectors with `tools/spgn-dump` and fails on any diff against `vectors/`, so commit
regenerated vectors with the change that made them. It then reads every vector with Cairn Playback's reader (its
`SpecVectorTests`, from the `cairn-playback` checkout beside this one, built under `%TEMP%`): `bad-crc` must fail its CRC
and every other vector must match its `.json`. The pre-push hook in `.githooks` runs it on any push to main
(`git config core.hooksPath .githooks` turns it on); don't skip it with `--no-verify`. The tiers are in
`sts2-envs\TESTING.md`.
