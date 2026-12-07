# The Workshop's 25 most-subscribed mods under E13

The 100 most-subscribed, against E13 as built, are in [`workshop-top-100.md`](workshop-top-100.md) (2026-12-05).

Companion to [`mod-declared-data.md`](mod-declared-data.md). Read 2026-12-03, from the Slay the Spire 2 Workshop sorted
by total unique subscribers (6,292 items in the list). Workshop pages and Steam's public file-details API for the
descriptions; the public source for the content mods where one exists. Workshop pages are the authors' own words, not
checked against the mods' code except where a commit is given.

**"Out of the box"** means: replays faithfully under the E13 design with no work from the mod's author, assuming Cairn
builds E13 as designed, including reading the save file as written (3.1) and covering modifier props that change during
the run. It is about the mod's run state and settings. It does not cover the mod's own visuals.

## Result

| | Mods | Author's work |
|---|---|---|
| No effect on a run's content: libraries, skins and art, UI, save/reload tools | 19 | none |
| Content mods whose state is already in the save, or that keep none | 4 | none |
| Content mod with a gameplay setting read live from config | 1 (Downfall) | one manifest line |
| Content mod whose source could not be found, checked by a played run | 1 (Boninall's Watcher) | none: a played run replays clean (2026-12-06) |

So for run state and settings (not player input; see the correction below), **23 of 25** should work out of the box, **1** needs one manifest line, and **1** could
not be checked from source but replays clean in a played single-player run (2026-12-06).

**Correction (2026-12-03): player input.** The survey checked where each mod keeps its state, not whether the player's
choices reach a tape. A recorded ARAM: Mayhem run showed that some do not: the mod takes single-player choices on a
screen of its own and sends them through the game's `PlayerChoiceSynchronizer` only in co-op. Auto-Anthonyology's Card
Tinkering follows the same pattern. Runs with these mods do not replay, whatever E13 records. Cairn Playback keeps the
list of unsupported mods, with reasons, in `docs/UNSUPPORTED-MODS.md`. Downfall's own screens send through the
synchronizer in single player too **[source]**.

## The list

Subscriber counts are current subscribers, as Steam showed them.

| # | Mod | Workshop ID | Subscribers | Kind | Under E13 |
|---|---|---|---|---|---|
| 1 | BaseLib | 3737335127 | 1,096,754 | library: content registration, saved fields, extended saves, config | none; its saved data is in the save (part B) |
| 2 | RitsuLib | 3747602295 | 899,335 | library: content registration, run saved data, settings, Workshop tools; adds no content | none; its `_ritsulib` run data is in the save file (part B, read from the file). `affects_gameplay: false` |
| 3 | ARAM: Mayhem | 3747501308 | 471,948 | content: 350+ player and 140+ enemy "Hextech" runes, forges, cards; co-op; in-game config | none: config frozen into its modifier's saved props; rune picks through the game's choice sync only in co-op **[source]**: **single-player rune picks and rerolls are not recorded, so its runs do not replay** (corrected 2026-12-03) |
| 4 | Quick Restart 2 | 3737322022 | 325,475 | tool: reload the room from the last save (needs BaseLib) | none; a reload is a resume, recorded as a Session as today **[inferred]** |
| 5 | MSGK_Regent | 3748603697 | 326,702 | skin: Regent | none |
| 6 | Regent FX Omnistar | 3747497501 | 314,161 | visual effects for the Regent's cards | none |
| 7 | JmcModLib | 3747526103 | 324,980 | library: config, reflection, logging | none |
| 8 | Merchant2CuteII | 3748331824 | 278,619 | skin and voice: merchant | none |
| 9 | ARAM: Mayhem: Extra Expansion Pack | 3749708876 | 255,705 | content: more runes, enchantments and forges for #3 | as #3 **[inferred]** from it plugging into #3's pools: its runes are picked on #3's screens, so not supported in single player |
| 10 | Crimson Blade Valkyrie | 3747952763 | 221,828 | skin and card art: Ironclad | none |
| 11 | Minty Spire 2 | 3737336234 | 271,292 | UI: quality-of-life displays and reminders; "without changing any system" (needs BaseLib) | none |
| 12 | 皮皮配置: ModConfig | 3747557003 | 251,243 | library: shared settings screen | none |
| 13 | 观者 Watcher (Boninall) | 3747526116 | 179,053 | character: the Watcher | **none (played run, 2026-12-06)**: no public source found, but a played single-player run (0.10.21, BaseLib 3.4.9; Neow and fights to floor 7, Save & Quit) replays clean 76/76 on Cairn Playback 0.9.73 (sts2-envs `played-tapes`, seed 17LQB799MZ2F). Co-op not checked. Its page says the Prophet form is a separate mod so both co-op players agree on it |
| 14 | 劣人TV之尖塔MOD | 3787753911 | 242,656 | skin: Silent | none |
| 15 | anaer necrobinderSkin | 3747597614 | 162,634 | skin: Necrobinder | none |
| 16 | anaer regentSkin | 3747589574 | 144,351 | skin: Regent | none |
| 17 | Quick SL | 3747539544 | 199,391 | tool: quick save and load, co-op (needs JmcModLib) | none; reloads are resumes **[inferred]** |
| 18 | Orchis Necrobinder Skin | 3749627968 | 139,702 | skin: Necrobinder | none |
| 19 | neowSkin | 3747611326 | 139,066 | skin: Neow | none |
| 20 | 卡面娘化 - 储君 | 3747751411 | (212,548 lifetime) | card art: Regent | none |
| 21 | The Watcher (lamali) | 3747492505 | (199,649 lifetime) | character: the Watcher (needs BaseLib) | none: no saved properties, no unseeded randomness, no gameplay config **[source]** `WatcherMod` `33814b7` |
| 22 | Intent Graph | 3747528152 | (192,618 lifetime) | UI: monster intents as a graph | none |
| 23 | More Ironclad Animations | 3798368044 | (190,217 lifetime) | animations: Ironclad | none |
| 24 | Auto-Anthonyology | 3786611028 | (190,096 lifetime) | content: every card regenerated per run from the seed; modifiers; settings | none: generated pool and settings are saved props on its modifier, generation seeded from the run seed **[source]**. Its pool snapshot is large (see the design's 1.6). **Card Tinkering edits are sent through the game's choice sync only in co-op, so single-player runs that use it do not replay** **[source]** `AutoAnthony` `6518a31` (added 2026-12-03) |
| 25 | Downfall - Classic | 3747508091 | (182,684 lifetime) | characters: 8 Spire 1 bosses as playable characters (needs BaseLib) | **one manifest line**: `"spgn": {"config": ["PrismaticOption"]}`. That setting changes which characters' cards some effects offer and is read from its BaseLib config, not saved. Its other saved state (card props, a BaseLib card save) is covered; its `Rng.Chaotic` and `GD.Rand` uses are sounds, particles and card portraits **[source]** `Downfall` `062b370` |

Items 20–25 show lifetime subscriptions from the API, because the Workshop pages were rate-limited.

## Caveats

- ARAM: Mayhem and Auto-Anthonyology work out of the box only if Playback can give the saved props back before the
  mod reads its own config at run start (the design's open question 1). If it cannot, each would need one manifest line
  declaring its settings file, or Playback would replay with the player's own settings and report divergence.
- In co-op, Downfall and Auto-Anthonyology also send their own network messages, which a tape does not record
  (the design's open question 5). Single-player replays are unaffected.
- Skin and art mods probably keep `affects_gameplay` at its default `true`; their manifests were not checked. Playback
  must not refuse a replay just because one is missing (the design's 7.1).
