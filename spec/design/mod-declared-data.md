# Design: mod state in Cairn tapes (E13)

Status: **partly built.** Cairn Recorder writes part A (inventory) and part B (ModState kind 14 with save-entries,
boundary key 30), described in [`../spec/extensions/cairn.md`](../spec/extensions/cairn.md) E13. Cairn Playback 0.9.21
reads part B: it refuses a tape whose mod state names a missing mod, puts back saved properties with
`SavedProperties.Fill` (the fallback of 7.1 step 4, not the full resume-path reload) and checks the room-entry digest
(7.2). Parts C and D, and the rest of Playback's part (7.1 steps 1–3), are design only. The numbers are settled: see [Numbers](#numbers).

**Corrections since this design (2026-12-04).** Where this document and
[`../spec/extensions/cairn.md`](../spec/extensions/cairn.md) E13 disagree, the spec is right. Known differences:

- **Header keys 130 and 131 are gone.** The header holds no copy of preamble keys 30 and 31. Every mention of them
  below is historical.
- **The patch map (kind 14 key 7, `record_patch_map`) is dropped.** It was never specified, and kind 14 key 7 now lists the members removed since the built-up state (occasion 3). See
  [`mod-representation-review.md`](mod-representation-review.md), F5.
- **ARAM: Mayhem's rune picks bypass `PlayerChoiceSynchronizer` in single player.** They go through it only in co-op.
  Single-player picks are E13 part E, record kind 16 ([`mod-screen-choices.md`](mod-screen-choices.md)).
- **Occasion 1 is the first save that has mod state.** That is not always the first room's save: ARAM adds its
  modifier after the run's first save (§10).
- **The size cap is per member and per saved property, not per entry.**
- **The manifest key was tested.** The game ignores an `spgn` key (§10, prototype 4).
- **Playback restores with `SavedProperties.Fill`.** The resume-path reload of 7.1 step 4 was proven (§10, prototype 1)
  but not adopted.
- **Parts C and E are built and specified.** Part C is declared config. Part E (ModChoice, kind 16) is specified; see
  the spec.

Game code read: v0.114.0 (`a7b9a9c0`), `sts2.dll` decompiled with ILSpy. BaseLib v3.4.9 (Workshop 3737335127),
decompiled the same way. Ultimate Custom Run at `6ffd22b` (1.99.0). Sources of the Workshop's most-subscribed content
mods, read on 2026-12-03: [`workshop-top-25.md`](workshop-top-25.md). Labels as in [`../spec/core.md`](../spec/core.md):
**[decompile]** read in the game's or a library's compiled code, **[source]** read in a mod's source, **[inferred]**
reasoned, not yet tried.

## Summary

**The run save is the contract.** A mod that supports save and quit has already told the game everything it needs to
rebuild its part of a run: the game, BaseLib, RitsuLib, Ultimate Custom Run, ARAM: Mayhem and Auto-Anthonyology all put
mod state into the game's own run save file. So Cairn should record *the parts of the run save that mods own*, at the
points where the game saves, and Playback should give them back to the game through the same load path a resume uses.
Mods do no work for this, and need no ID, no registration and no reference to Cairn.

**A mod records faithfully when it already survives save and quit and plays in co-op without desyncs.** Co-op forces
the same things a replay needs: the game's own random number generators, choices through the game's choice sync, and
state in the save. Section 12 is the checklist for mod authors; section 13 covers characters, enemies and acts; and of
the 25 most-subscribed Workshop mods, 23 should need no work and 1 needs one manifest line (one could not be checked;
[`workshop-top-25.md`](workshop-top-25.md)).

E13 has four parts:

| Part | What | Mod author's work |
|---|---|---|
| **A. Mod inventory** (preamble key 30, header key 130) | For each loaded mod: where it came from, its Workshop ID, whether it affects gameplay, and a hash of its DLL and PCK files | none |
| **B. Mod save data** (record kind 14, key 3) | The mod-owned parts of the game's run save file: saved properties of mod-added models, saved properties mods add to the game's models, and JSON fields mods add to the save (BaseLib's extended saves, RitsuLib's run data) | none, if the mod already survives save and quit |
| **C. Declared config** (kind 14, key 4) | Config values the mod's author lists in the mod's manifest | one manifest line |
| **D. Code contract** (kind 14, key 5) | State the mod returns from a static `SpgnModState.Capture()` it defines itself | one small static class, no reference |

Plus a 5-byte digest on room-entry boundaries (boundary key 30), so Playback can check mod state at every save point.

Config files are **never** captured automatically. They hold upload tokens, user names and file paths (see
[Privacy](#6-privacy)), and the ones seen hold UI preferences, not gameplay settings. A mod author lists the config
values that change a run; nothing else is read.

Size: a few hundred bytes for the inventory, nothing else for a run whose mods keep no state of their own (Ultimate
Custom Run's settings are already in E10), and about 1–5 KB for a run with a content mod (section 5). A typical tape is
about 150 KB. Full mod state is written at run start and on resume; at other room entries only the 5-byte digest is
written, unless the player turns on change records for debugging.

## 1. What the game and the mods already do

### 1.1 The game knows every mod, its files and its content

- `ModManager.GetLoadedMods()` gives each loaded `Mod`: `manifest` (the JSON: `id`, `version`, `has_dll`, `has_pck`,
  `dependencies`, `affects_gameplay`, …), `path` (its folder), `modSource` (`ModsDirectory` or `SteamWorkshop`),
  `workshopId` and `assemblies`. **[decompile]**
- The game loads the DLL from exactly `<path>/<id>.dll` and the Godot pack from `<path>/<id>.pck`
  (`ModManager`, with `AssemblyLoadContext.LoadFromAssemblyPath` and `ProjectSettings.LoadResourcePack`). Hashing
  these two files pins the exact build. **[decompile]**
- `affects_gameplay` (default `true`) is a manifest field the game reads. Mods that set it to `false` (BaseLib does)
  are left out of the co-op mod check (`PeerVersionInfo.gameplayAffectingMods`) and of the model ID hash. **[decompile]**
- `AssemblyInfo.ModForType(type, out isBaseGame)` maps any type to the mod that added it. The game uses it to sort
  content for networking (`ContentSorter`). Cairn can use it to tell which mod owns a model or a saved property.
  **[decompile]**
- The model ID hash (core header key 100) already covers every model ID and every `[SavedProperty]` name and type
  of mods that affect gameplay (`ModelIdSerializationCache.Init`). It says *that* content differs, not *which mod* or
  *which build*. **[decompile]**

### 1.2 Saved properties reach cards, relics, enchantments and modifiers

`[SavedProperty]` members are saved in a `props` object (`SavedProperties`: `ints`, `bools`, `strings`, `int_arrays`,
`model_ids`, `cards`, `card_arrays`) on `SerializableCard`, `SerializableRelic`, `SerializableEnchantment` and
`SerializableModifier`. **[decompile]** So a mod's card, relic or enchantment with a `[SavedProperty]` counter is in
the run save with no extra work, on the model inside the player's deck or relic list.

Not covered by the game: potions, powers and anything in combat. Powers live only in combat, and the game does not
save mid-combat (it saves on room entry, core 6.5), so they need no capture: a replay rebuilds them from the inputs.
**[decompile]**, **[inferred]** for "needs no capture".

E10 already records modifiers' `props`, and it reads them through `ModifierModel.ToSerializable()`, so it also gets
props that mods add to that call with a Harmony postfix (Ultimate Custom Run does, below). E10 leaves out `cards` and
`card_arrays` props; E13 does not.

### 1.3 BaseLib extends the save in two ways

- **`SavedSpireField<TKey, TVal>`** attaches a value to any model. When its type is one the game can save, BaseLib
  writes it into the model's `props` under the name `<TypeName>_<name>`. **[decompile]**
- **`ExtendedSaveHandlers` / `ExtendedSaveTypes.RegisterSavedValue`** add values keyed by a string ID to
  `SerializableCard`, `SerializableRelic`, `SerializablePotion`, `SerializableEnchantment`, `SerializablePlayer`,
  `SerializableReward` and `SerializableRun`. They appear in the save JSON as extra properties named
  `save_dict_<Type>` (for example `save_dict_Int32`), each a map from ID to value, and travel in the co-op packet
  serialization too. **[decompile]**

Both end up in the JSON that `RunManager.ToSave()` produces. A recorder that reads that JSON gets every BaseLib mod's
saved state without knowing BaseLib.

BaseLib also has a **config system**: `ModConfig` subclasses with static properties, registered by mod ID in
`ModConfigRegistry`, written to `<user dir>/mod_configs/<name>.cfg` as a JSON map of property name to invariant string,
and saved again when the game quits (`NGameQuitModConfigSavePatch`). **[decompile]** That registry is how Cairn can
read a declared config value without parsing files (part C), and the save on quit is why Playback must put the
player's own values back after a replay (section 4).

### 1.3a RitsuLib writes its run data into the save file, not the save object

RitsuLib (Workshop 3747602295, about 900,000 subscribers, more than 1,300 dependent items) is the second framework.
Its `RunSavedDataStore` lets a mod register run-scoped values, per run or per player. RitsuLib builds them into a
document when the game calls `RunManager.ToSave()`, keeps it beside the `SerializableRun` object, and **injects it into
the save file's bytes** when the game writes `current_run.save`, as a top-level `_ritsulib` member
(`{"version": …, "run_saved_data": {…}}`). It reads it back when the game loads a save. **[source]** (`STS2-RitsuLib`
at `d1e0665`, `src/RunData`.)

So the in-memory `SerializableRun`, serialized again by anyone else, does **not** hold RitsuLib's data; only the file
does. This is why part B reads the save as written (3.1).

### 1.4 Ultimate Custom Run: every setting is already in the save

Ultimate Custom Run is the heavy case: custom modifiers with settings, a Headstart relic picker, enemy HP %, floors per
act. All of its run settings are in modifier `props`: **[source]**

- `CustomRunParameters` (floors per act, hand size, energy, enemy HP and damage %, player HP %) and its other modifiers
  expose `[SavedProperty]` members backed by a side table.
- The value sliders on vanilla modifiers (`ModifierValues`) add an int prop (`CustomValue`, and `SealedPoolSize` on
  Sealed Deck) to `SerializableModifier.Props` with a Harmony postfix on `ModifierModel.ToSerializable`, and read it
  back in `FromSerializable`.
- State that is not saved is rebuilt from those props on load (`AfterRunLoaded`: third bosses, floor overrides).
- Headstart's relic pick goes through the game's `PlayerChoiceSynchronizer`, as other player choices do.
  **[inferred]**: it is recorded as an ordinary choice; not yet checked on a tape.
- Its presets file (`ultimate_custom_run_presets.json`) only fills the custom-run screen; the chosen values end up in
  the props above.

So E10 already captures everything Ultimate Custom Run needs, and E13 part B adds nothing for it. This is the pattern
the design builds on: a mod that survives save and quit has put its state where Cairn can see it.

### 1.5 Config files seen on this machine

Keys only; no values were read. **[source]**

| File | Keys | What they are |
|---|---|---|
| `mod_configs/BaseLib.cfg` | 25, e.g. `LogFontSize`, `ShowCardModSource`, `HarmonyPatchDumpOutputPath` | UI and logging preferences; one is a file path, which can hold the user's name |
| `mod_configs/SpireCodex.cfg` | 17, e.g. `UploadRuns`, `ShareLiveStatus`, `OverlayKey` | uploading, sharing and overlay preferences |
| `mods/spirebird_stats/config.json` | about 100, including `uploadToken` and `user:<name>` keys | an upload token and other players' names |

None of these changes how a run plays. Some hold secrets or personal data. That settles the config policy: opt-in only.

### 1.6 Large content mods copy their settings into the save themselves

The two most-subscribed mods with gameplay settings both do what part B relies on: **[source]**

- **ARAM: Mayhem** (`HextechRunes` at `dd79723`) reads its settings from its own `rune_config.json`, then freezes them
  for the run in `SavedHextechRunConfigurationSnapshotJson`, a `[SavedProperty]` string on its modifier, next to about
  20 other saved properties holding its per-act state. In co-op the frozen snapshot is the host's. Rune picks go through
  the game's `PlayerChoiceSynchronizer` in co-op only; in single player they bypass it (corrected 2026-12-04, E13 part E).
- **Auto-Anthonyology** (`AutoAnthony`) generates every card from the run seed (a SHA-256 of the seed and a fixed
  label), and saves the generated pool as `PoolSnapshot` plus its settings as `[SavedProperty]` members of its modifier,
  so a resume or a teammate gets the same cards.

Their authors did this for save and quit and co-op, and it is also exactly what a replay needs. One consequence: a
mod's saved state can be large, and E10 copied modifier props into the preamble and header with no size limit. Sizes
estimated from the sources (2026-12-03; **[source]** for what is saved, **reasoned, not measured** for the byte counts;
neither mod is installed on this machine and no run file holds their modifiers):

| Mod, property (all on its modifier) | Holds | Estimated size |
|---|---|---|
| Auto-Anthonyology (`6518a31`), `PoolSnapshot` (string) | `"AA1:"` + Base64(GZip(JSON)) of all 7 generated pools, 606 cards, each with descriptions in two languages, operations, art paths, upgrade plan (`ChaosMode/ChaosPoolSnapshot.cs`) | about 150–400 KB; the mod itself guards at 512,000 characters |
| Auto-Anthonyology, `SurpriseKnowledge` (string) | known card IDs | under 2 KB |
| ARAM: Mayhem (`dd79723`), `SavedHextechRunConfigurationSnapshotJson` (string) | the frozen `rune_config.json` settings: hex counts, reroll limits, disabled rune/hex/forge IDs, rarity weights (`HextechMayhem.RunConfiguration.cs`) | about 1.4 KB with the default config; over 4 KB only when about 150 or more runes are disabled (up to about 13 KB) |
| ARAM: Mayhem, `SavedPlayerRuneConfigDisabledIdsJson` | disabled player rune IDs | about 0.8 KB default, up to 8.5 KB |
| ARAM: Mayhem, `SavedCombatTrackingJson`, `SavedTelemetryChoicesJson`, `SavedRuneSelectionJournalJson` | per-run tracking | 0.5–3 KB each; the telemetry list can pass 4 KB with 4 players |
| ARAM: Mayhem, about 15 other props | ints, int arrays, short strings | under 100 bytes each |

So the 4 KB cap (section 5) keeps ARAM: Mayhem's frozen configuration with default settings and leaves out
Auto-Anthonyology's pool, which that mod regenerates from the run seed anyway. **E10 now has the same cap** (Cairn
Recorder `8048daf`): a string or int-array property over 4 KB of CBOR is left out and named in key 6.

## 2. Part A: the mod inventory

Written once per tape, in preamble key **30**, copied to header key **130**. An array with the same length and order as
preamble key 4 (the loaded mods, in load order); entry *i* describes mod *i*. Header key 3 is not used for the order,
since producers append metadata entries to it (core 4.0.1).

| Key | Type | Content |
|---|---|---|
| 1 | uint | Source: 1 = `mods` folder, 2 = Steam Workshop (the game's `ModSource`). |
| 2 | uint | *opt* Workshop item ID. Public; it names the Workshop page. |
| 3 | bool | *opt*, present only when `false`: the manifest's `affects_gameplay`. |
| 4 | bytes (16) | *opt* DLL hash: the first 16 bytes of SHA-256 of `<id>.dll`, the file the game loaded. Absent when the mod has no DLL. |
| 5 | bytes (16) | *opt* PCK hash, the same for `<id>.pck`. |
| 6 | uint | *opt* Number of other assemblies the mod registered (`AssociateAssemblyWithMod`, e.g. generated at run time), present only when above 0. They have no file to hash. |
| 7 | `[uint, uint, bytes (8)]` | *opt* Patch summary (section 14): game methods this mod patches with Harmony, how many of them are outside UI code, and a digest of the list. Absent when it patches none. |
| 8 | array of bytes (16) | *opt* Hashes of other DLLs the mod loaded from its own folder, sorted (section 14: ARAM: Mayhem's loader loads its real code this way). |

**Why a hash of the files, not the version:** the version string is whatever the author typed, and local builds often
keep it (Ultimate Custom Run's integration build is `1.99.0` across many commits). The hash names the exact build, so a
reader can tell "same mod, different build" and a tool can match a tape with the build that recorded it (the backlog
item "exact mod builds"). SHA-256 cut to 16 bytes is plenty to tell builds apart and keeps each entry under 50 bytes.

**When computed:** once per game launch, off the game thread (mods cannot be unloaded, so the files cannot change while
they are loaded). The Workshop can update a mod's files on disk while the game runs; the hash is of the file at hashing
time, which Cairn SHOULD take as early as possible (at its own initialization), and SHOULD reuse for the whole launch.

**Not recorded:** the mod's folder path (it contains the Windows user name), the manifest's description and author.

**On resume:** Session (kind 4) key **30** holds the inventory of the resumed game, only when it differs from the
preamble's (a mod updated or added between sessions). **On a branched tape (E11):** E11's key 21 gains key **7** with the
live game's inventory, only when it differs from the copied preamble's.

## 3. Parts B, C and D: the ModState record (kind 14)

| Key | Type | Content |
|---|---|---|
| 1 | uint | Anchor. |
| 2 | uint | Occasion: 1 = run start, 2 = resume (after a Session record), 3 = changed since the last ModState, at a room entry. |
| 3 | array of save-entry | *opt* Part B: the mod-owned parts of the run save. |
| 4 | map text → map text → any | *opt* Part C: declared config values, by mod ID, then by name. |
| 5 | map text → `[uint, any]` | *opt* Part D: by mod ID, `[schema version, value]` from the mod's `SpgnModState.Capture()`. |
| 6 | array of text | *opt* What was left out, by location only, never by value: entries dropped by the privacy rules or the size cap (section 6, section 5). |
| 7 | array | *opt*, occasion 3 only: members removed since the built-up state (spec E13 part B). The patch map once planned for this key is dropped. |

A ModState record is written only when at least one of keys 3–5 is non-empty. A run with no mod state has none.

### 3.1 Part B: mod-owned parts of the run save

**Source.** The save **as the game wrote it**: the bytes of `current_run.save` (`current_run_mp.save` in co-op),
read right after each write (after `RunSaveManager.SaveRun` completes), and the bytes the game read on resume. Reading
the file rather than serializing `RunManager.ToSave()` again is what catches data that libraries add at write time,
such as RitsuLib's `_ritsulib` member (1.3a). The game saves on room entry, so these are the same moments as before.
**[inferred]**: that every write of the run save goes through `SaveRun`; a prototype should confirm it, and fall back
to watching the file.

**What is mod-owned.** Cairn walks the JSON and keeps, for each object:

1. **Every `props` entry of a mod-added model:** a card, relic, enchantment or modifier whose model type
   `AssemblyInfo.ModForType` assigns to a mod.
2. **Every `props` entry a mod added to a game model:** a property name that is not a `[SavedProperty]` member of the
   model's type or its base types in `sts2.dll` (BaseLib's `SavedSpireField` names; Harmony-added props).
3. **Every JSON member the game's own type does not declare:** a member with no matching property in the `sts2.dll`
   type that the object deserializes to (BaseLib's `save_dict_*`, RitsuLib's top-level `_ritsulib`, or another
   library's). Cairn knows the game's own members from the `sts2.dll` types' `[JsonPropertyName]` attributes, so it
   needs no list of libraries.

**Modifiers are included.** E10 records modifiers' props at run start and on resume only, but mods change them during
the run: ARAM: Mayhem keeps its frozen run configuration and its per-act state in about 20 saved properties on its
modifier, written after the run starts (1.6). So mod-owned modifier props go through part B like any other model's,
and the boundary digest covers them. A run-start record leaves out a modifier whose mod-owned props equal what E10
already wrote, so they are not stored twice.

**save-entry.**

| Key | Type | Content |
|---|---|---|
| 1 | text | Location: a JSON Pointer (RFC 6901) to the object in the save, e.g. `/players/0/relics/3`, or `` for the run. |
| 2 | text | *opt* The mod that owns it, when Cairn can tell (rule 1, or a type that `ModForType` assigns). Absent for BaseLib's shared `save_dict_*` maps, whose keys come from many mods. |
| 3 | any | The kept members of that object, as an object: only the mod-owned members, with `props` cut down to the mod-owned properties, in the game's grouping. |

Example (a relic from a BaseLib mod with a counter, and a BaseLib extended save on the player):

```
3: [ { 1: "/players/0/relics/4", 2: "SomeContentMod",
       3: { "props": { "ints": [ { "name": "Charges", "value": 2 } ] } } },
     { 1: "/players/0",
       3: { "save_dict_Int32": { "somecontentmod_curse_level": 1 } } } ]
```

**Why pointers by position:** the save's lists (players, deck, relics) are in a fixed order, and a faithful replay
reaches the same order at the same save point. When it does not, the pointer no longer lands on the same model, which
is itself the divergence Playback reports. Pointers need no IDs from the mods and nothing new from the game.

**Encoding.** JSON is turned into CBOR as RFC 8949 section 6.2 says: objects to maps with text keys, arrays to arrays,
strings to text, `true`/`false`, integers to integers, other numbers to floats (64-bit). The game's own props are all
integers, strings, bools and arrays; a mod's own values can be floats. Floats appear on no tape so far, and core 3 says
readers MUST be able to skip them, so this is allowed but new. A reader turns the value back into JSON to give it to the
game.

### 3.2 Part C: config values declared in the manifest

A mod lists the config values that change a run in its own manifest, under one new key the game ignores:

```json
{
  "id": "SomeDifficultyMod",
  "version": "1.2.0",
  "has_dll": true,
  "spgn": { "config": ["EnemyScaling", "ExtraElites", "mod:settings.json#/rules/deck_size"] }
}
```

Each entry is one of:

- **A BaseLib config property name.** Cairn reads it from `ModConfigRegistry.Get(<id>)`, the static property of that
  name, and stores it as BaseLib stores it (the invariant string of `TypeDescriptor`'s converter).
- **`mod:<file>#<pointer>`**: a JSON file in the mod's own folder, and an RFC 6901 pointer into it.
- **`user:<file>#<pointer>`**: a JSON file under the game's user data folder (`OS.GetUserDataDir()`), e.g.
  `user:mod_configs/SomeDifficultyMod.cfg#/EnemyScaling`.

Paths with `..` or a drive letter are refused. Cairn reads the manifest file itself (the `.json` in `Mod.path` that
holds the mod's `id`).

**Why the manifest:** it is the one file every mod already has, the game reads it, and adding a key changes no code.
**[inferred]**: the game's manifest parser ignores unknown keys (System.Text.Json's default, and
`ModManifest.ReadFromStream` sets no option that refuses them). No installed manifest has a key the game does not know
yet, so this needed a test. Tested since: the game ignores the key (§10, prototype 4).

### 3.3 Part D: the code contract

For state that is neither in the run save nor in a config file: values computed at run start, static fields, a mod's
own RNG. The mod adds one static class, **named `SpgnModState`, in any namespace of its own assembly**:

```csharp
// No reference to Cairn or BaseLib. Cairn finds this class by name in the mod's assemblies.
public static class SpgnModState
{
    public const int SchemaVersion = 1;            // optional; 0 when absent

    public static string? Capture()                // JSON, or null when there is nothing to record
        => JsonSerializer.Serialize(new { MyMod.State.Difficulty, MyMod.State.Streak });

    public static void Restore(string json)         // optional; Playback calls it before the run starts
    {
        var s = JsonDocument.Parse(json).RootElement;
        MyMod.State.Difficulty = s.GetProperty("Difficulty").GetInt32();
        MyMod.State.Streak = s.GetProperty("Streak").GetInt32();
    }
}
```

- Cairn looks for the type only in that mod's assemblies (`Mod.assemblies`), so two mods can both have one, and the
  entry is stamped with that mod's manifest ID. No registration, no attribute to share, nothing to compile against.
- Called on the game thread, at run start, on resume and at each room entry. Cairn compares the JSON with the last one
  it wrote and writes a ModState record (occasion 3) only when it changed.
- An exception or a result that is not valid JSON is caught: Cairn writes a Fault record naming the mod and stops
  calling that mod for the rest of the run.
- The value is stored as CBOR (as in 3.1) with the schema version beside it. The version is the mod's own, for its
  own `Restore`; Cairn does not interpret it. The inventory's DLL hash says which build wrote it.

**The recommended path is still part B.** A mod that puts its state in `[SavedProperty]` members or BaseLib saved
fields also gets save and quit right, which it needs anyway. Part D is for what cannot or should not be in the save.

**Why not BaseLib integration:** BaseLib's saved fields already end up in the save JSON (1.3), so part B captures them
with no BaseLib code in Cairn. Ultimate Custom Run does not use BaseLib at all. Tying the contract to BaseLib would
leave out mods without it and would break when BaseLib changes.

### 3.4 The boundary digest

Boundary key **30**, on room-entry boundaries (type 1) only: a uint32, CRC-32C of the mod state Cairn would write at
that moment, present only when there is any. Like the deck checksum (core 8.1), it is built from lines:

- one line per save-entry: `<pointer>\t<value as compact JSON>`, the JSON exactly as the game's serializer writes it;
- one per config value: `config:<mod id>:<name>\t<value as compact JSON>`;
- one per code entry: `code:<mod id>\t<the JSON the mod returned>`;

sorted by ordinal string comparison, joined with `\n`, encoded as UTF-8. Playback builds the same lines from its own
live game and compares the CRC. A digest on every room entry costs 5–6 bytes and lets a replay find the first room where
mod state went wrong, even when no ModState record was written there.

## 4. When it is written, and resumes

| Moment | Written |
|---|---|
| Recording starts | Preamble key 30 (inventory). |
| First save of a new run that has mod state (not always the first room's: §10) | ModState, occasion 1, with every part. Before it, mods may still be setting up their run. |
| Every room-entry boundary | Boundary key 30 (digest). With the recorder config `mod_state_changes: true` (default off), also ModState, occasion 3, when the digest differs from the last ModState's. |
| Resume | Session key 30 (inventory) when it differs. ModState, occasion 2, after the Session record and the reload's echoed boundaries, from the loaded save. |
| Tape finalized | Nothing for E13 (header keys 130 and 131 were dropped on 2026-12-04). |

An occasion-3 record holds the whole mod state, not a difference, so each ModState stands alone. Change records are
off by default for the same reason checksum dumps are: the digest already says *where* mod state diverged, which is
enough for everyday recording, and the full values (*what* differs) are for debugging a mod or a replayer. A mod such as
ARAM: Mayhem rewrites several KB of saved JSON as a run goes on, which would make change records cost more than the rest
of the extension. Replays need only the run-start and resume records.

**In-progress tapes (E6).** Nothing changes: a ModState after the resume point is undone with every other record there,
and a replayer MUST NOT apply it. The last ModState at or before the resume point is the state the game will resume
with.

**Resumed sessions.** Comparing the occasion-2 record with the last ModState before the resume point shows a mod that
loses state across save and quit, or a declared config that changed between sessions. Playback reports both. The
resumed state is what the game used from there on, so a replay applies it at that point.

**Branched tapes (E11).** The copied records keep their ModState records. No ModState is written at the hand-off (the
game reloads nothing). E11 key 21 key 7 holds the live inventory if it differs from the source's (2). Playback must keep
the recorded config values in force after a hand-off until the run ends (4.1), or the branched run would continue
under the player's own settings without any record of the change.

## 5. Size

| Part | Typical bytes | Notes |
|---|---|---|
| Inventory | about 45 per mod, twice (preamble and header) | 6 mods: about 550 bytes |
| Boundary digest | 6 per room entry | about 55 room entries: about 330 bytes, only on runs with mod state |
| ModState, run start | 0 for Ultimate Custom Run (E10 has it); about 60 per mod-owned entry; a few KB for ARAM: Mayhem's frozen configuration | |
| ModState, resume | the same again, per resume | |
| ModState, on change (off by default) | the whole mod state again | a mod relic whose counter changes each fight: about 60 bytes × 30 = 1.8 KB |

So 0.5–5 KB on a 150 KB tape with the defaults. For comparison, a whole run save is 75–86 KB of JSON and about 9 KB
compressed mid-run; writing it at every room entry would double a tape, which is why E13 keeps only the mod-owned parts.
Estimates for ARAM: Mayhem and Auto-Anthonyology from their sources are in 1.6; not yet measured on real runs.

**Cap:** a member or saved property (as built; this design first said a whole save-entry) whose CBOR is over 4 KB is not written. Key 6 names it with
`"<pointer or config/code name>: too large (<n> bytes)"`, and the boundary digest still covers it, so Playback can still
check it. A recorder config `mod_state` (default on) turns parts B–D off; `mod_state_exclude` lists mod IDs to leave out.

**As built (stage 4, recorder):** the part B cap applies to each kept member and to each saved property inside
`props`, not to a whole save-entry, so a modifier with many saved properties (ARAM: Mayhem's) keeps the ones that fit,
as E10 does. A record with only key 6 (everything left out) is still written. Measured on one real ARAM: Mayhem 0.10.3
save (default config, v0.114.0): its modifier is the only entry, 2,852 bytes as a ModState record. See
`spec/extensions/cairn.md` E13 part B.

## 6. Privacy

**The rule: nothing is captured by a name the recorder guesses; secrets are refused even where a mod asks.**

1. **Config files: never automatic.** Only the values an author lists in the manifest (3.2). The files seen hold an
   upload token, other players' names and a file path (1.5), and their gameplay-relevant content is nil, so automatic
   capture would add risk for no gain. An allow-list by the author is the only source.
2. **A deny-list applies on top, to every part.** A config entry, save member, props name or object key whose name
   matches, case-insensitively, `token`, `secret`, `password`, `passwd`, `api_?key`, `auth`, `cookie`, `credential`,
   `session_?id`, `email`, `steam_?id` or `user_?name` is dropped, even when the manifest lists it. Key 6 records the
   location, never the value.
3. **No local paths.** A string value that contains the user's home folder or user data folder is dropped the same way.
   The inventory has no folder paths.
4. **Run save data is run state.** Part B holds only what a mod saved into the run, which the game already sends to
   co-op teammates. The deny-list still applies.
5. **Part D is the mod's own choice.** Its author decides what `Capture` returns; the deny-list and path rule still run
   over the JSON.
6. **The player can turn it off:** `mod_state: false`, or `mod_state_exclude` per mod.

Net IDs: a mod's saved state could hold player net IDs, which in online co-op can be Steam IDs. Core tapes already carry
net IDs (core 6), so E13 adds no new kind of identifier, but readers that print mod state SHOULD treat it like the rest
of a co-op tape.

## 7. How Playback uses it

### 7.1 Before the run

1. **Compare inventories.** For each recorded mod with `affects_gameplay`:

   | Live game | Playback |
   |---|---|
   | Same ID, same DLL and PCK hash | replays |
   | Same ID, different hash or version | warns ("recorded with build X, running build Y"), replays, and checks every boundary digest |
   | Missing, and the tape uses its content | refuses by default; the player can replay anyway, with that mod's entries skipped and reported |
   | Missing, and nothing on the tape is from it | warns and replays |
   | Extra mod that affects gameplay, not on the tape | warns |

   "Uses its content" means a ModState entry owned by the mod, or a model ID in the run params or records that the live
   game cannot resolve. Missing alone is not enough, because `affects_gameplay` defaults to `true`: a skin or card-art
   mod (11 of the Workshop's top 25) counts as affecting gameplay unless its author set the field, and their manifests
   could not be checked from the Workshop pages. Mods with `affects_gameplay: false` never block a replay.
2. **Apply declared config (part C)** in memory: set the BaseLib static property, or hand the file value to the mod
   through its own config object. Never write to the player's files, and **put the player's values back** when the
   replay ends or the game quits, before BaseLib's quit-time save (1.3) could write the replayed values to their file.
3. **Call `Restore` (part D)** for each mod that has it, with the recorded JSON. A mod without `Restore` is checked
   only.
4. **Apply the run-start save data (part B).** The plan, **[inferred]**, needs a prototype: once the replay's run exists
   and has reached its first save point, take its own `ToSave()`, write each recorded entry's members into the object
   at its pointer, and load the result through the game's resume path (`SerializableRun` → `RunState`). That is the
   code path every mod that survives save and quit already supports. A cheaper fallback for props only:
   fill the model the pointer names with the game's `SavedProperties.Fill`.

### 7.2 During the run

At each room entry, Playback computes the digest (3.4) and compares it with boundary key 30. A mismatch is reported as
mod-state divergence, with the first differing line when the tape has a ModState there, like a state-anchor mismatch.
It does not stop the replay by default. At a resume point, Playback applies the occasion-2 record as in 7.1 (steps 2–4).

### 7.3 Missing pieces

A pointer that does not resolve in the live save, or an entry for a mod that is not loaded, is skipped and reported. A
declared config name the live mod no longer has is skipped and reported. None of these is an error in the tape.

## 8. Without it

A reader without E13 skips kind 14 as an unknown kind (core 9.1) and ignores preamble key 30, header key 130, session
key 30, boundary key 30 and E11 key 21 key 7 (core 9.2). It still reads the whole run, and still has every loaded mod's
ID and version (core header key 3). It loses the mod builds, so it cannot tell a different build of the same version,
and it starts every mod with its default or the local player's own settings, so a replay of a modded run can diverge
without the reader knowing why. A replayer SHOULD treat kind 14 as information, never as an input.

## 9. Alternatives considered

- **The earlier ModData idea** (`{mod id, key, value, schema version}` records, header list of contributing mods,
  reflection-found contract). Kept: namespacing by manifest ID, reflection, schema version. Changed: most state is
  taken from the save with no contract at all, and the contract is a fallback. Its record number went to E1.
- **Snapshot the whole run save at every room entry.** No mod work and no attribution needed, but 9 KB compressed per
  room, which would roughly double a tape. Kept as a debug option in the spirit of checksum dumps, not proposed here.
- **Capture BaseLib configs automatically.** Every BaseLib mod would be covered with no work, but the configs seen are
  UI and log preferences plus a file path, and text fields can hold anything. Rejected for privacy and noise.
- **Hash config files.** Cheap and private, but UI preference changes would flag every replay as different. Rejected.
- **A Cairn assembly mods compile against.** Strong typing, but a dependency on Cairn for every mod. Rejected for goal 2.
- **Attribute by Harmony owner ID.** Harmony IDs are not manifest IDs and are free-form. `ModForType` on the patch's
  declaring type is better where attribution is needed, and attribution is optional anyway.

## 10. Open questions and what needs a prototype

### Prototype results (2026-12-03, v0.114.0)

| # | Question (handoff stage 3) | Answer |
|---|---|---|
| 1 | Restore through the resume path (7.1 step 4) | **Yes for ARAM: Mayhem**, in the game: the reloaded run keeps the recorded configuration, not the player's file. The props-only fallback works too. Two findings change stage 4 (below). |
| 2 | Every run save write goes through `RunSaveManager.SaveRun` | **Yes**, with one limit: co-op clients write no run save. |
| 3 | Mod-added JSON members found by the `sts2.dll` types' `[JsonPropertyName]` names | **Yes**: no false positives on 600 run files and 2 run saves; every injected member found. |
| 4 | The game ignores an `spgn` key in a mod manifest | **Yes**: the game's own parser offline, and a running game that loaded a mod whose manifest has one. |

**1. Restore through the resume path.** Run in the game on 2026-12-03, in the isolated test environment `e13-aram`
(`sts2-envs`, v0.114.0). Mods: ARAM: Mayhem 0.10.3 (Workshop 3747501308, the 0.114.0 variant), BaseLib, Cairn
Recorder, and Cairn Playback with a throwaway prototype (cairn-playback branch `claude/e13-restore-prototype`,
`E13Prototype.cs`). ARAM: Mayhem adds its modifier to every new run, so a headless Playback check of a vanilla
single-player tape (`29DK4U7SKR7L`) gives an ARAM run. At the replay's first room entry, once the mod's modifier exists:
1. **Capture**, with the default `rune_config.json` (configuration A): the run's own `ToSave()` JSON was written to a
   file, standing in for the recording.
2. **Restore**, after changing the file to configuration B (player hexes per act 1 → 2, reroll limit 1 → 3, forge
   price 250 → 175):
   - Before: the live modifier held B (`playerHexCountsByAct: [2,2,2]`), so ARAM froze the file's values at run start.
   - The prototype put A's modifier props into the run's own save at `/modifiers/1/props` (an E13 save-entry), stopped
     the replay, went to the main menu, and loaded the patched save with the main menu Continue's steps, saving off
     (Playback's `SavedRun.SetUp`, `NGame.LoadRun`).
   - After the load: the modifier's props **equal A's exactly** (all 3,791 bytes, configuration snapshot included),
     and so does a save written after the load. The game accepted the save taken in the middle of the Neow event room.
3. **Fill** (the fallback), configuration B in the file: `SavedProperties.Fill` with A's props on the live modifier
   also left it equal to A. ARAM restores its configuration in a `[SavedProperty]` setter
   (`SavedHextechRunConfigurationSnapshotJson` → `RestoreRunConfigurationSnapshot`; `HextechMayhem.SavedState.cs:110`,
   `dd79723`), which is why both work.

Findings that change stage 4:
- **A mod's state can appear after the run's first save.** ARAM adds its modifier in a continuation after
  `NGame.StartRun` completes (`HextechRunLifecycleHooks.StartRun.cs`), after the first room entry (the Neow event) and
  its save. So "ModState occasion 1 at the first save of a run" (section 4) would miss it. Occasion 1 needs to be the
  first save at which mod state exists, or a capture after `StartRun` completes (the prototype polled for the modifier).
  The game's next save is at the next room entry, after ARAM's act-1 rune choice.
- **Patch the game's own save, not a fresh `ToSave()`.** After reloading the `ToSave()` taken mid-room, the run
  reported total floor 2 where it had been at floor 1 (`TotalFloor` counts map-point history entries). Not
  investigated further. Playback should patch the save the game wrote at the room entry (the bytes the recorder records,
  question 2), which the game's own Continue loads.
- **Not covered:** BaseLib `save_dict_*` and RitsuLib `_ritsulib` data through this path (no mod here writes them), and
  co-op.

Sizes measured on that run (default configuration): the configuration snapshot is 1,425 characters (estimated 1,380 in
1.6); all of ARAM's props at the first room are 3,791 bytes of JSON. The capture file is kept in the environment's
`results\`.

ARAM: Mayhem turns **telemetry on** by default: it writes `telemetry_config.json` with `"enabled": true` and posts
run results to a remote endpoint at a run's end. The test runs never reached a run end; it was set to false in the
environment afterwards. Test environments with this mod should turn it off before playing to a run end.

**2. Run save writes.** **[decompile]** Every in-run write of `current_run.save` / `current_run_mp.save` goes through
`RunSaveManager.SaveRun(SerializableRun, bool)`:
- The other overload, `SaveRun(AbstractRoom?)`, builds `RunManager.ToSave()` and calls it.
- Callers: `SaveManager.SaveRun` (room entry, events, combat end, `RunManager`) and `SaveManager.IncrementNumReloads`.
- It serializes with `JsonSerializationUtility.GetTypeInfo<SerializableRun>()`, writes through the save store, then
  raises `RunSaveManager.Saved`.
- The only other writers of those paths are outside a run: cloud sync, `ModManager.CopyUnmoddedSaveFilesIfNeeded`
  and profile deletion.

RitsuLib injects `_ritsulib` in a prefix on the save store's `WriteFile`/`WriteFileAsync` (`GodotFileIo`,
`CloudSaveStore`), active only inside its own prefix/postfix on both `SaveRun` overloads
(`src/RunData/Patches/RunSavedDataPatches.cs`, `RunSavedDataSaveStoreWritePatch`, `RunSavedDataSaveRunPatch`, `d1e0665`).
**[source]** So the file read when `RunSaveManager.Saved` fires holds RitsuLib's bytes.

**Limit:** `SaveRun(AbstractRoom?)` saves only in single player or as the co-op **host**. A co-op client's machine writes
no run save, so a client's tape gets part B only from the host's save. A client could serialize `RunManager.ToSave()`
itself, but that misses data injected at write time (RitsuLib). Part B is **host and single-player only** unless a
later design adds a client path.

**3. Mod-added members.** Prototype (scratch console program, game's `sts2.dll`, not committed). It walks a save's JSON
along the game's own type metadata (`JsonSerializationUtility.DefaultResolver`, without resolvers mods add) and calls a
member mod-added when no member of the `sts2.dll` type declares it: `[JsonPropertyName]`, or a public property or field
without `[JsonIgnore]`. Results:
- **No false positives.** 600 run histories (`RunHistory`, 276,495 objects, 400 from the modded profile) and 2 run
  saves (`SerializableRun`, one single player and one co-op, 874 objects) gave 0 members flagged.
- **Every injected member found.** BaseLib-style `save_dict_Int32` on a player, `save_dict_String` on a card and
  `save_dict_Boolean` on a relic, RitsuLib's top-level `_ritsulib`, and an extra member on an act were all found, on the
  right type.
- **Use the attributes, not the generated metadata.** Comparing with the generated metadata's property names instead
  gave 10 false positives (fields such as `SerializableRng.s0`, `SavedProperties.ints`), so implement rule 3 from the
  attributes as written in 3.1.
- **Not walked:** `map_point_history[][].player_stats[].event_choices[].variables`, typed `object` (free-form) in the
  run history only. The run save has none.
- **Not tried:** a save BaseLib or RitsuLib actually wrote. Neither writes on this machine; the member names come from
  their sources.

**4. `spgn` key in a manifest.**
- **In the game** (2026-12-03, environment `e13-aram`): with `"spgn": {"config": [...]}` added to Cairn Recorder's
  manifest there, the game found the manifest, loaded and initialized the mod, and reported "Loaded 5 mods (5 total)".
- **[decompile]** `ModManifest.ReadFromStream` deserializes with the game's `MegaCritSerializerContext`, generated with
  `UnmappedMemberHandling = Skip`.
- **Offline**, through the game's own `ModManifest.ReadFromStream`: a manifest with the key parsed with the same id,
  `has_dll` and `affects_gameplay` as the same manifest without it, and no errors.

### Questions

1. Resuming a replay's run from its own patched save at the first save point (7.1 step 4): does the game accept it
   mid-room, and do mods behave as on a real resume? The fallback (`SavedProperties.Fill`) covers props only.
   For ARAM: Mayhem this decides whether its frozen configuration comes back from the save or is taken again from the
   player's own `rune_config.json`.
2. Telling mod-added JSON members from the game's (3.1 rule 3) by the `sts2.dll` types' JSON property names.
3. That every run save write goes through `RunSaveManager.SaveRun`, so Cairn sees RitsuLib's injected bytes (3.1).
4. That the game's manifest parser ignores an `spgn` key (3.2).
5. Co-op: each player's machine has its own config, and the co-op check compares only mod names
   (`PeerVersionInfo`). A tape records the local player's config only. Downfall sends each player's `PrismaticOption`
   to the others in its own network message, which E1 does not record (E1 takes only messages through the game's
   `RunLocationTargetedMessageBuffer`). Mods that settle settings by their own messages need the host's or each
   player's values in the save (as ARAM: Mayhem and Auto-Anthonyology do) to replay a co-op run from one tape.
   **Answered 2026-12-04** ([`mod-net-messages.md`](mod-net-messages.md)): E1 now also records a teammate's message
   of a mod's type from `NetMessageBus.SendMessageToAllHandlers`, with the owning mod (key 7), so Downfall's message
   from each teammate is on the tape. The local player's own value is still config (part C).
6. Whether the Workshop can replace a mod's files during a session, which would make the hash taken at start-up differ
   from the files on disk. The hash is of what was loaded, which is what matters, but tools comparing with files on
   disk should know.
7. The size of the largest mods' saved state (Auto-Anthonyology's pool snapshot, ARAM: Mayhem's configuration), for
   both E13's cap and E10, which has none.
8. Number allocation with Spirebird (open question 1 in [`../spec/open-questions.md`](../spec/open-questions.md)).

## 11. Run history files (`.run`) and saved properties

A `.run` file is the game's run history: written once, when a run ends (`RunHistoryUtilities.CreateRunHistoryEntry`),
from the final run save. **[decompile]** It holds:

| From the final save | In the `.run` file |
|---|---|
| Each player's deck, relics, potions (`SerializableCard`, `SerializableRelic`, `SerializablePotion`, the same objects as in the save) | yes, with their `props` and any `save_dict_*` BaseLib adds to these types |
| Modifiers (`SerializableModifier`) | yes, with `props` (this is what E10 reads as a fallback) |
| Acts | IDs only |
| Map point history, seed, ascension, game mode, times | yes |
| Player gold, HP, RNG counters, odds, relic grab bag, unlock state, `extra_fields` | no |
| Run RNG, odds, maps, events seen, shared relic grab bag | no |
| BaseLib extended saves on players and the run, RitsuLib's `_ritsulib` | no |

So saved properties and the `.run` file are the same data at one moment: **the end of the run**. Part B takes the same
JSON at every save point instead, so a replay can start from the run-start state and check each room. A `.run` file can
still serve as a fallback for E10 (as Cairn Playback already uses it) and as an end-of-run check for cards and relics,
but it cannot restore anything at run start, and it has lost player-level and run-level mod data.

On this machine (1,174 run histories, 646 of them in the modded profile, read 2026-12-03): 122 different saved
properties appear, all on the game's own models (relic counters such as `RELIC.PEN_NIB` `AttacksPlayed`, Archaic
Tooth's cards). The only mod-owned values are Ultimate Custom Run's `CustomValue` and `SealedPoolSize` on vanilla
modifiers, which E10 records. No `.run` file has a mod-added model with saved properties, or any `save_dict_*`. That
matches the mods installed here (Ultimate Custom Run, plus recording and statistics mods), not the Workshop at large.
**[source]**, from a script that counted property names and printed no player IDs.

## 12. What a mod author needs to do

Most mods need to do nothing. A mod records and replays faithfully when it already does what save and quit and co-op
require; the checks are the same.

**Nothing to do if:**

1. Run state is in the save: `[SavedProperty]` members on its cards, relics, enchantments or modifiers, BaseLib's
   `SavedSpireField` or extended saves, or RitsuLib's `RunSavedDataStore`. State only alive during a combat needs no
   saving.
2. Random choices that affect play use the game's generators: the run's and players' RNG streams, or a monster's
   `Rng`. Not `System.Random`, `GD.Randi`/`GD.RandRange`, `Rng.Chaotic`, `Guid` or the clock. (Those are fine for
   visual effects and sound, which is how Downfall uses them.)
3. Player decisions go through the game's choice system (`PlayerChoiceSynchronizer`, the card and relic selection
   commands), so they are recorded as choices.
4. Model IDs and saved property names stay the same between versions. Renaming one breaks old saves and old tapes alike.

**One manifest line if** a gameplay setting is read live from a config file rather than saved into the run:

```json
"spgn": { "config": ["PrismaticOption"] }
```

Better, for co-op and resumes as well: copy the setting into a `[SavedProperty]` on a modifier when the run starts,
as ARAM: Mayhem and Auto-Anthonyology do. Then nothing needs declaring.

**One small class (`SpgnModState`, 3.3) if** the mod keeps run state somewhere else (static fields, its own files) and
cannot move it into the save.

**Recommended for everyone:** set `"affects_gameplay": false` in a cosmetic or UI mod's manifest. The game already uses
it for the co-op mod check, and Playback uses it to know a missing mod cannot break a replay. Keep saved state small:
entries over 4 KB are digested, not stored (section 5).

**What a recorder cannot fix:** decisions made through a mod's own network messages or UI that bypasses the game's
choice system are not on the tape at all, so the mod has no way to replay them. Those mods need to use the game's
choice system.

## 13. Characters, enemies and acts

**[decompile]** for what the game saves; **[inferred]** for what each kind of mod therefore needs.

### Characters

The save keeps a player's character as an ID only (`SerializablePlayer.character_id`), and the tape has it in run params
key 1. Starting deck, relics, HP and energy come from the character model, so they are rebuilt from the ID.
A character mod needs:

- **Nothing** for its cards, relics and powers, if they follow section 12. The lamali port of the Watcher has no saved
  properties and no unseeded randomness; stances and other combat resources (including BaseLib's custom resources,
  kept on `PlayerCombatState`) live only in combat.
- **Saved state for anything that lasts between combats** and is not on a card or relic: a run-long resource, a
  transformation, a choice made at Neow. Usual places: a `[SavedProperty]` on the starter relic, or a per-player BaseLib
  or RitsuLib saved value. The game's own characters do this through relics (`RELIC.TOUCH_OF_OROBAS`'s `StarterRelic`,
  `RELIC.SEA_GLASS`'s `CharacterId`).
- **A declaration for per-player settings**: Downfall's `PrismaticOption` changes which characters' cards some effects
  offer, is read from the config and is not saved (1 manifest line).
- **Stable IDs** for the character and its epochs: E9 records each player's unlocks by epoch ID, and mod characters'
  unlocks follow the same path.

### Enemies

Combat is never saved (the game saves on room entry), so an enemy's state never needs capturing: a replay rebuilds
each fight from the encounter ID and the inputs. Encounter lists per act (`normal_encounter_ids`, `boss_id`, …) are in
the save and come from the run seed. An enemy mod needs:

- **Its AI and intents to use `MonsterModel.Rng` or `RunRng`**, which the game seeds per creature. The game's own
  comment on `Rng` says it is for things that should stay in sync between players; `Rng.Chaotic` (what an immutable
  monster gets) does not replay.
- **Saved state only for memory across fights** (an enemy that remembers an earlier encounter): put it on the run, with
  a BaseLib or RitsuLib run value, or on its modifier.
- **Its encounters registered as models** (BaseLib's `CustomEncounterModel`, or the game's own registration), so their
  IDs are in the model ID hash and can be checked.

### Acts

The save keeps each act as its ID, its room lists and, when there is one, its saved map (`SerializableActModel`:
`id`, `rooms`, `saved_map`). The tape has no list of acts: a reader learns which act it is in only from boundaries'
encounter and event IDs. An act mod needs:

- **Map and room generation from the game's RNG streams** (the run's `RunRngType` streams, such as `UpFront`), so the same seed gives
  the same act. Ultimate Custom Run's floors-per-act and Double Trouble's third boss are deterministic, and are rebuilt
  from saved settings on load.
- **Any setting that decides whether or where the act appears** (for example "replace act 2") saved into the run, or
  declared (section 12).
- **A stable act ID**, registered as a model (BaseLib's `CustomActModel`).

A small addition would help every act mod: E13 could record the act model IDs at run start (from the save's
`acts[].id`), for example as run params key 9. About 60 bytes, and it lets Playback refuse a tape whose acts it cannot
build before the run starts, instead of diverging at the first room of a missing act. Not in the numbers below yet;
it is a decision for when E13 is built.

## 14. Which mods patch the game: Harmony owners

Spire Codex records, at run start, the Harmony IDs of every owner of a patch on any method
(`Harmony.GetAllPatchedMethods()`, then `GetPatchInfo(m).Owners`, deduplicated). It also checks during the run that its
own patches are still in place, re-applies any another mod removed, and logs a `hook_lost` row with the method and its
current owners. **[source]** `spire-codex-mod` `dde1fc8`, `ReplayRecorder.HarmonyOwners`, `HookPatcher.Restore`.

**Does E13 already get this signal?** No. The inventory says which mods are loaded and which build; ModState says what
state they keep. Neither says which mods change the game's code. The one gameplay signal from the mod itself,
`affects_gameplay`, is self-declared and defaults to `true`, and the model ID hash covers added content, not patches to
existing behaviour. Patches are how mods change behaviour (Ultimate Custom Run's sliders, Downfall's prismatic filter),
so they are the zero-work baseline E13 lacks.

**What to record.** A per-method owner map is too big for every tape. In source, ARAM: Mayhem has 225 patch attributes,
Auto-Anthonyology 176, Downfall 82, Ultimate Custom Run about 80 and RitsuLib about 400 patch targets. **[source]**, by
counting patch declarations, not patched methods at run time. A heavily modded game can have around 1,000 patched
methods; at 60–80 bytes for each method name with its owners, that is 60–80 KB, half a typical tape. So, per mod, in
inventory key 7:

1. **The number of game methods it patches**, and **how many of them are outside UI code**. UI code here means methods
   declared in `MegaCrit.Sts2.Core.Nodes.*` and the audio, animation, VFX and localization namespaces. This is a
   heuristic, but it removes most of the noise: 51 of ARAM's 225 patch attributes, 50 of Auto-Anthonyology's 176 and 38
   of Downfall's 82 target UI node types (`N…` classes). **[source]**
2. **An 8-byte digest** of the sorted lines `<declaring type>.<method>(<parameter types>)\t<prefix|postfix|transpiler|finalizer>`.
   It changes when the mod's applied patches change, even with the same build: patches gated on config or on which
   other mods are present.

**Owner to mod.** Harmony IDs are free-form strings (Ultimate Custom Run's is `vertopolka.UltimateCustomRun`, not its
manifest ID), so key 7 attributes each patch by its patch method's declaring type, through `AssemblyInfo.ModForType`
(1.1). That ties patches to the manifest IDs the rest of the tape uses. A patch whose assembly belongs to no loaded mod
(loaded by another mod at run time, or patched in outside the game's mod loader) cannot go in an inventory entry. Those
patches are listed in preamble key **31** (header key **131**) as `[Harmony owner ID, count, count outside UI, digest]`.
That list catches exactly what Codex's owner list is best at: code that changes the game without being a declared mod.

**When.** At run start, after every mod has initialized, and again on resume (Session key 30 already carries the
inventory when it differs). A Codex-style `hook_lost` check is outside E13's scope: Codex re-applies its own patches.
But if the digests at run end differ from run start, Cairn SHOULD write a Fault record naming the mods whose patches
changed, so a reader knows behaviour changed mid-run.

**A full map for debugging (dropped 2026-12-04, never built).** With a recorder config `record_patch_map` (off by default, like checksum dumps), Cairn
writes the whole method → owners → kind map once, in a ModState record (occasion 1, key 7). This is for finding which
patch makes a replay diverge, not for everyday tapes.

**How Playback uses it.** It compares the summary with its own. Same build and same digest: the mod's code and its
hooks are the same. Same build, different digest: the mod patched differently (config or other mods), so Playback
warns. A mod that patches non-UI methods and is missing counts as "the tape uses its content" (7.1), which is a better
test than `affects_gameplay`.

**Relation to "exact mod builds."** The hash says *which code is on disk*; the patch digest says *what that code did
to the game in this session*. Both are needed, and the patch survey showed the hash alone has a hole: ARAM: Mayhem's
`<id>.dll` is a loader that loads its real code from another DLL (`LoaderBootstrap`, `LoadFromAssemblyPath` on a
version-specific variant). Hashing `<id>.dll` pins only the loader. So inventory key 8 also hashes every other
assembly loaded from inside the mod's folder (found by `Assembly.Location`, plus `Mod.assemblies`, plus the declaring
assemblies of the mod's patch methods). **[source]** for ARAM's loader; **[inferred]** that other mods do the same.

**`full_console`** (Codex's other header flag, the game's `SettingsSave.FullConsole`) is a game setting, not mod data,
and console commands are being designed in a separate session, so E13 leaves it out.

## Numbers

Proposed, all meaningful only on Cairn tapes (core 9.3):

| Number | Where |
|---|---|
| kind **14** | ModState record |
| key **30** | preamble (inventory), Session (inventory when changed), Boundary (digest) |
| key **130** | header (inventory) |
| key **31** / **131** | preamble / header: Harmony patch owners that belong to no loaded mod (section 14) |
| key **7** | inside ModState (kind 14): members removed since the built-up state, occasion 3 (the patch map planned here is dropped) |
| key **7** | inside E11's preamble key 21 / header key 121 |

**Checked 2026-12-03:** E12 is final on spgn-spec branch `claude/decision-timing` (`6126c66`) with keys 22–28 on
every record and no record kind; E14 (console commands, branch `claude/console-commands`, `a7985f9`) took kind 15,
preamble and session key 32 and header key 132. None of E13's numbers is taken, so they stand as proposed. Part A
(inventory) is built and described in `spec/extensions/cairn.md`.

**Depended on E12** (kept for the record). E12 (decision timing) was not final when this was written. Its draft adds keys 22–27 to every record kind, the preamble
included, and no new record kind. E13 therefore starts its keys at 30 to leave E12 room, and takes kind 14 on the
assumption that E12 needs no record kind. If E12 takes kind 14, ModState becomes the next free kind; if E12's final
number is not E12, this extension takes the number after it. Settle both when E12 is final.

---

## Appendix A: proposed text for `spec/extensions/cairn.md`

To be added once built, after E12, with the summary row:

| # | Number | Where | What | Without Cairn support a reader… |
|---|---|---|---|---|
| E13 | kind **14**, preamble key **30**, header key **130**, session key **30**, boundary key **30**, E11 key 21 key **7** | record, preamble, header, Session, Boundary | the mods' builds and the mod-owned state of the run | skips the record and keys; replays mods with their defaults |

> ## E13. Mod builds and mod state
>
> **What.** Two things a replay of a modded run needs that the core does not hold: which build of each mod recorded the
> tape, and the state mods keep in the run.
>
> - **Inventory**, preamble key 30 (header key 130 copies it): an array in the order of preamble key 4. Entry keys:
>   1 source (1 mods folder, 2 Workshop), 2 Workshop ID, 3 `affects_gameplay` (only when `false`), 4 and 5 the first 16
>   bytes of SHA-256 of `<id>.dll` and `<id>.pck`, 6 the number of other assemblies the mod registered. Session key 30
>   and E11 key 21 key 7 hold the live inventory when it differs.
> - **ModState** (kind 14): key 2 occasion (1 run start, 2 resume, 3 changed at a room entry); key 3 the mod-owned parts
>   of the game's run save, as `{1: JSON Pointer, 2: mod ID, 3: the mod-owned members}`; key 4 config values the mod's
>   manifest lists under `"spgn": {"config": [...]}`; key 5 `[schema version, value]` from a static
>   `SpgnModState.Capture()` the mod defines; key 6 what was left out, by location.
> - **Boundary key 30**, room entries only: CRC-32C of the mod state, built from sorted lines like the deck checksum.
>
> **Why.** A mod that survives save and quit has already put its state in the run save, so recording the mod-owned parts
> of that save covers it with no work from the mod and no registration of IDs. The hashes name the exact build, which a
> version string does not. Config values and other state are recorded only when the mod's author declares them, because
> config files hold tokens, names and paths.
>
> **Without it.** A reader skips kind 14 and ignores the keys. It still has each mod's ID and version (header key 3),
> but not the build, and a replay starts each mod from its defaults.

## Appendix B: CDDL sketch

For [`../schema/spgn.cddl`](../schema/spgn.cddl), once built:

```cddl
; header
  ? 130 => mod-inventory,          ; cairn E13: each loaded mod's build, preamble key 4 order

; preamble (kind 0)
  ? 30 => mod-inventory,           ; cairn E13

; session (kind 4)
  ? 30 => mod-inventory,           ; cairn E13: only when it differs from the preamble's

; boundary (kind 3), room entry only
  ? 30 => uint32,                  ; cairn E13: mod state digest

; branch-source (E11, preamble key 21 / header key 121)
  ? 7 => mod-inventory,            ; cairn E13: live inventory, only when it differs

mod-inventory = [* mod-build]
mod-build = {
  1 => 1 / 2 / uint,               ; source: mods folder / Workshop
  ? 2 => uint,                     ; Workshop item ID
  ? 3 => false,                    ; affects_gameplay, only when false
  ? 4 => bstr .size 16,            ; SHA-256 of <id>.dll, first 16 bytes
  ? 5 => bstr .size 16,            ; SHA-256 of <id>.pck, first 16 bytes
  ? 6 => uint,                     ; other registered assemblies
  ? 7 => [uint, uint, bstr .size 8],   ; patched game methods, of them outside UI, digest
  ? 8 => [+ bstr .size 16],        ; other DLLs loaded from the mod's folder
  * int => any
}

; preamble key 31 / header key 131: Harmony owners that belong to no loaded mod
unattributed-patches = [+ [owner: tstr, uint, uint, bstr .size 8]]

mod-state-record = {               ; cairn E13: kind 14
  0 => 14,
  1 => anchor,
  2 => 1 / 2 / 3 / uint,           ; run start / resume / changed
  ? 3 => [+ save-entry],
  ? 4 => { + tstr => { + tstr => any } },     ; mod ID -> config name -> value
  ? 5 => { + tstr => [uint, any] },           ; mod ID -> [schema version, value]
  ? 6 => [+ tstr],                 ; left out, by location
  * int => any
}

save-entry = {
  1 => tstr,                       ; JSON Pointer into the game's run save
  ? 2 => tstr,                     ; owning mod's manifest ID
  3 => { * tstr => any },          ; the mod-owned members (JSON as CBOR, RFC 8949 6.2)
  * int => any
}
```
