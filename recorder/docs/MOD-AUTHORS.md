# Making your mod record and replay with Cairn

Cairn Recorder writes every Slay the Spire 2 run to a `.spgn` tape, and Cairn Playback replays that tape inside the
game and reports the first place the replay differs. This page is for mod authors: what Cairn records about your mod,
what you need to do (usually nothing), and how to check your mod yourself.

The format is specified in [spgn-spec](https://github.com/jacobmetrick/spgn-spec), `spec/extensions/cairn.md`, section
E13 ("Mods"). The design behind it, with the 25 most-subscribed Workshop mods checked one by one, is
`design/mod-declared-data.md` there.

## Most mods need to do nothing

A mod replays faithfully when it already does what save and quit and co-op require. You need to do nothing if:

1. **Run state is in the run save.** `[SavedProperty]` members on your cards, relics, enchantments or modifiers,
   BaseLib's `SavedSpireField` or extended saves (`save_dict_*`), or RitsuLib's `RunSavedDataStore`. Cairn reads the
   save file the game wrote and keeps the parts your mod owns, with no registration. State that only lives during one
   combat needs no saving.
2. **Random choices that affect play use the game's generators**: the run's and players' RNG streams, or a monster's
   `Rng`. Not `System.Random`, `Random.Shared`, `GD.Randi` / `GD.RandRange`, `Rng.Chaotic`, `Guid` or the clock.
   Those are fine for visual effects and sound.
3. **Player decisions go through the game's choice system**: `PlayerChoiceSynchronizer` (`SyncLocalChoice`), and the
   card and relic selection commands (`CardSelectCmd`, the game's choose-a-card and card-grid screens). Do this in
   single player too, not only in co-op: in single player a pick made on your own screen that never reaches the
   synchronizer leaves nothing on the tape, and a replay stops at that screen.
4. **Deck and relic changes go through the game's commands** (`CardPileCmd`, `CardCmd`, the relic and potion
   commands), not by editing lists in place.
5. **Model IDs and saved property names stay the same between versions.** Renaming one breaks old saves and old tapes
   alike.
6. **Your own co-op network messages** (`INetMessage` types sent through the game's net service) are recorded with your
   mod's ID; nothing to do.

## One manifest line: config that changes a run

If a gameplay setting is read live from a config file and never saved into the run, a replay would use the replaying
player's setting instead of the recording player's. Declare it in your manifest, under a key the game ignores:

```json
{
  "id": "MyMod",
  "version": "1.2.0",
  "has_dll": true,
  "spgn": { "config": ["EnemyScaling", "mod:settings.json#/rules/deck_size"] }
}
```

Each entry is one of:

- **A BaseLib config property name** (a public static property of your `ModConfig` class registered with
  `ModConfigRegistry`). Cairn records it as BaseLib writes it to your `.cfg` file. Since Cairn Recorder 0.5.7 you
  need not list these: every setting your config registers with `ModConfigRegistry` is recorded anyway (unless your
  manifest says `"affects_gameplay": false`). List them only to put them first, or for a Recorder older than 0.5.7.
- **`mod:<file>#<pointer>`**: a JSON file in your mod's folder and an RFC 6901 JSON Pointer into it.
- **`user:<file>#<pointer>`**: a JSON file under the game's user data folder, for example
  `user:mod_configs/MyMod.cfg#/EnemyScaling`.

What happens:

- The values are recorded when each run starts or resumes. Mods usually read config when the run launches, so that is
  the value the run used.
- Cairn Playback sets BaseLib values in memory before the replayed run starts, and puts the player's own values back
  when the replay ends and before the game quits, before BaseLib saves configs. It never writes the player's files.
  File values (`mod:` / `user:`) are compared and reported, not applied.
- Only what you list, and your BaseLib settings, is read. A name that looks like a secret (`token`, `password`, `api_key`, `auth`, `email`,
  `steam_id`, `user_name` and similar) or a value holding a local folder path is never recorded, even if listed; values
  over 4 KB are left out. The tape names what was left out, never its value.
- The game's manifest parser ignores the `spgn` key (checked on v0.114.0), so the line is safe to ship.

**Better, if you can:** copy the setting into a `[SavedProperty]` on a modifier when the run starts, as ARAM: Mayhem
does with its settings. Then a resume and every co-op player get the same value, and nothing needs declaring.

Only declare settings that change the run. Cosmetic settings (colors, hiding UI) don't belong here.

## Recommended for everyone

- Set `"affects_gameplay": false` in a cosmetic or UI mod's manifest. The game already uses it for its co-op mod
  check, and Cairn Playback uses it to know that a missing mod cannot break a replay.
- Keep saved state small. A saved property or member over 4 KB is digested but not stored on the tape.

## What Cairn records about your mod

- **Your build:** manifest ID and version, the first 16 bytes of the SHA-256 of `<id>.dll` and `<id>.pck`, other DLLs
  loaded from your folder, and a summary of the game methods you patch with Harmony (how many, how many outside UI
  code, and a digest). No folder paths. Playback warns when the build replaying a tape differs from the one that
  recorded it.
- **Your run state:** the parts of the run save your mod owns (see the list above) at the run start and what changes in them after each save, and a 4-byte digest of them at
  each room entry, which Playback compares to find the first room where your state went wrong.
- **Your declared config** (above), and **your network messages**.

A player can leave a mod's state out with the recorder setting `mod_state_exclude` in
`%APPDATA%\SlayTheSpire2\cairn-recorder\config.json`; the tape then says the mod was left out on purpose.

## Checking your mod yourself

1. Install Cairn Recorder and Cairn Playback in the game's `mods` folder next to your mod (each README's "Building"
   section makes the package).
2. Play a run with your mod's features, ideally with a save and quit and Continue in the middle. The tape is written
   to `%APPDATA%\SlayTheSpire2\cairn-recorder\tapes` when the run ends (an `_inprogress.spgn` tape exists while it is
   going).
3. On the main menu choose **Replay tape…**, pick the tape and press **Replay**, or run it unattended:
   `SlayTheSpire2.exe --cairn-check "<path to tape>" --headless`.
4. Read the replay log in `%APPDATA%\SlayTheSpire2\cairn-playback\logs`:
   - `check: clean` and no divergence: your mod replays.
   - `Mod state digests: n of n recorded compared, 0 differ`: your saved state came back the same at every room.
     A difference names the room and the first entry and saved property that differ.
   - `Mod config …: … applied for the replay`: your declared config was used.
   - A stop at **a mod screen with no recorded choice** names your screen: route its pick through
     `PlayerChoiceSynchronizer` (item 3 above).
   - A divergence in RNG counters, HP, gold or the deck checksum right after your mod acts usually means unseeded
     randomness (item 2) or a change made outside the game's commands (item 4).

## Mods we have declarations for

Until a mod ships its own `spgn` key, Cairn Recorder carries one for it in
[`src/CairnRecorder/ModDeclarations.json`](../src/CairnRecorder/ModDeclarations.json), used only while the mod's
manifest has no `spgn` key (yours always wins). The same file lists the other changes we'd like to ask of each mod.
If your mod is there, adding the block to your manifest is all it takes; tell us and we'll remove the entry.

| Mod | What we'd ask |
|---|---|
| Downfall | `"spgn": { "config": ["PrismaticOption"] }` (built in until then), or save `PrismaticOption` on a modifier at run start |
| ARAM: Mayhem | send single-player rune and forge picks through `PlayerChoiceSynchronizer`, as co-op already does |
| Auto-Anthonyology | a seeded RNG for the identity reroll; Training Room deck edits through the game's card commands |

## Not built yet

- **A code contract** for state that is neither in the save nor in a config file (static fields, a mod's own RNG):
  a static class `SpgnModState` with `Capture()` and `Restore()` that Cairn would find by name, with no reference to
  Cairn. It is designed (E13 part D) but not built; tell us if your mod needs it.
- **Picks on your own screens without the synchronizer** (E13 part E, record kind 16) are specified but not recorded
  yet. Routing picks through `PlayerChoiceSynchronizer` works today.
