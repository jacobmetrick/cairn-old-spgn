# Claude Code notes

The rule on mods (generic handling only, with the BaseLib config registry exception) is in the root `CLAUDE.md`.

## Check every game target before merging to main (T0)

Before merging or pushing to main, commit everything, then run
`powershell -ExecutionPolicy Bypass -File tools\check-all-targets.ps1` and merge only if every target (v0.111, v0.113,
v0.114, ...) says OK with zero failed tests. It builds and tests each one against the game copies in `sts2-envs\builds`
(all targets at once: about 30 s when nothing changed, about 1 min after a change). A change can compile for the
newest game and still break an older one. A known failure gets `[Fact(Skip = "<reason, where it is tracked>")]`,
never a by-eye pass. The tests also read the user's tapes from the main checkout's `playback\tapes\` (git-ignored) and
the spec's vectors from `..\spec\vectors` of the same checkout (skipped when missing). The root `.githooks/pre-push`
runs it, through `tools\check-touched.ps1`, on any push to main that touches `playback/`; don't skip it with
`--no-verify`. The tiers are in `sts2-envs\TESTING.md`.

## The engine

Seek by simulation loads `cairn_sim`, built from the monorepo's `engine/` by `tools\build-cairn-sim.ps1` (or fetched
from the fork's CI for the commit in `native\cairn-sim.lock` while `engine/` is unchanged). See
`docs/ENGINE-SUBTREE.md` at the root.
