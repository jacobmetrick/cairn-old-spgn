# Claude Code notes

## Mods: generic handling only

Never write product code that references a specific mod: no mod names, IDs, types or behaviour, and no per-mod
adapters, special cases or modelling. Handle mods only through generic mechanisms (mod inventory, declared config, mod
state, overlay-screen task completion as in spgn-spec E13 part E, net messages). If a mod can't be handled generically,
stop and report why, and list it as unsupported (for example `cairn-playback/docs/UNSUPPORTED-MODS.md`); don't add an
adapter. The only exception is an explicit override from the user for a particular case. Tests, test environments, docs
and surveys may name mods.
