# Claude Code notes

The rule on mods (generic handling only, with the BaseLib config registry exception) is in the root `CLAUDE.md`.

## Check every game build before merging to main (T0)

Before merging or pushing to main, commit everything, then run
`powershell -ExecutionPolicy Bypass -File tools\check-all-targets.ps1` and merge only if every line says OK, with zero
failed tests. For each game copy in `sts2-envs\builds` (v0.111, v0.113, v0.114, ...) it builds the mod for the target
`build.ps1` would pick (v0.114 builds as v0113) and runs `tests\CairnRecorder.Tests` against that game; nothing is
packaged or installed. A known failure gets `[Fact(Skip = "<reason, where it is tracked>")]`, never a by-eye pass. The
root `.githooks/pre-push` runs it, through `tools\check-touched.ps1`, on any push to main that touches `recorder/`;
don't skip it with `--no-verify`. Real tapes for the tests go in the main checkout's `recorder\tapes\` (git-ignored). The tiers are in `sts2-envs\TESTING.md`.
