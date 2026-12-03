# Handoff: E13 design (mod builds and mod state)

State on branch `claude/cranky-bartik-d03783`, not pushed. Design only; nothing built.

- [`mod-declared-data.md`](mod-declared-data.md): the design. Sections 1–10 the proposal; 11 `.run` files; 12 mod
  authors' checklist; 13 characters, enemies, acts; 14 Harmony patch owners (compared with Spire Codex); appendices
  with the proposed `cairn.md` text and CDDL.
- [`workshop-top-25.md`](workshop-top-25.md): the 25 most-subscribed Workshop mods, 2026-12-03.

Open before building (design section 10): a prototype of restoring saved state through the game's resume path; whether
every save write goes through `RunSaveManager.SaveRun`; that the manifest parser ignores an `spgn` key; real sizes of
ARAM: Mayhem's and Auto-Anthonyology's saved state (E10 has no size cap today). Numbers (kind 14, keys 30/31, 130/131)
wait on E12's final numbers.

Inputs used, not in the repo: `sts2.dll` v0.114.0 and BaseLib v3.4.9 decompiled with ILSpy; public sources of
RitsuLib (`d1e0665`), HextechRunes (`dd79723`), WatcherMod (`33814b7`), Downfall (`062b370`), AutoAnthony; Ultimate
Custom Run and spire-codex-mod from the user's own folders.
