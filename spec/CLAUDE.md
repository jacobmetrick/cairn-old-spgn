# Claude Code notes

The rule on mods (generic handling only, with the BaseLib config registry exception) is in the root `CLAUDE.md`.

## Fast check (T0) before merging to main

Run `powershell -ExecutionPolicy Bypass -File tools\check-vectors.ps1` and merge only if it says OK (about 40 s once
built). It regenerates the golden vectors with `tools/spgn-dump` and fails on any diff against `vectors/`, so commit
regenerated vectors with the change that made them. It then reads every vector with Cairn Playback's reader (its
`SpecVectorTests`, from `..\playback` in the same checkout, built under `%TEMP%`): `bad-crc` must fail its CRC
and every other vector must match its `.json`. Then it checks the vectors against `schema/` (`tools/check-schemas.py`, run
by `uv`; it builds its CDDL validator `tools/spgn-cddl` with cargo the first time) and that Playback's `spgn-info` and
`spgn-dump` agree on them (`tools/check-readers.py`). A schema change that rejects a vector, or stops rejecting a
broken copy, fails it: fix the schema, or the vector if the spec text agrees. The root `.githooks/pre-push` runs it, through `tools\check-touched.ps1`,
on any push to main that touches `spec/`; don't skip it with `--no-verify`. The tiers are in
`sts2-envs\TESTING.md`.
