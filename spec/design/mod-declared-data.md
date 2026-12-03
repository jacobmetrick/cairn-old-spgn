# Design: mod state in Cairn tapes (proposed E13)

Status: **design, not built.** Nothing here is in Cairn Recorder or Cairn Playback yet. The numbers are proposals and
depend on E12 (decision timing), which is still being designed: see [Numbers](#numbers).

Game code read: v0.114.0 (`a7b9a9c0`), `sts2.dll` decompiled with ILSpy. BaseLib v3.4.9 (Workshop 3737335127),
decompiled the same way. Ultimate Custom Run at `6ffd22b` (1.99.0). Labels as in [`../spec/core.md`](../spec/core.md):
**[decompile]** read in the game's or BaseLib's code, **[source]** read in a mod's source, **[inferred]** reasoned, not
yet tried.

## Summary

**The run save is the contract.** A mod that supports save and quit has already told the game everything it needs to
rebuild its part of a run: the game, BaseLib and Ultimate Custom Run all put mod state into the game's own run save
(`SerializableRun`). So Cairn should record *the parts of the run save that mods own*, at the points where the game
saves, and Playback should give them back to the game through the same load path a resume uses. Mods do no work for
this, and need no ID, no registration and no reference to Cairn.

E13 has four parts:

| Part | What | Mod author's work |
|---|---|---|
| **A. Mod inventory** (preamble key 30, header key 130) | For each loaded mod: where it came from, its Workshop ID, whether it affects gameplay, and a hash of its DLL and PCK files | none |
| **B. Mod save data** (record kind 14, keys 3) | The mod-owned parts of the game's run save: saved properties of mod-added models, saved properties mods add to the game's models, and JSON fields mods add to the save (BaseLib's extended saves) | none, if the mod already survives save and quit |
| **C. Declared config** (kind 14, key 4) | Config values the mod's author lists in the mod's manifest | one manifest line |
| **D. Code contract** (kind 14, key 5) | State the mod returns from a static `SpgnModState.Capture()` it defines itself | one small static class, no reference |

Plus a 5-byte digest on room-entry boundaries (boundary key 30), so Playback can check mod state at every save point.

Config files are **never** captured automatically. They hold upload tokens, user names and file paths (see
[Privacy](#6-privacy)), and the ones seen hold UI preferences, not gameplay settings. A mod author lists the config
values that change a run; nothing else is read.

Size: a few hundred bytes for the inventory, nothing else for a run whose mods keep no state of their own (Ultimate
Custom Run's settings are already in E10), and about 1–2 KB for a run with a content mod that keeps counters on its
cards or relics. A typical tape is about 150 KB.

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

A ModState record is written only when at least one of keys 3–5 is non-empty. A run with no mod state has none.

### 3.1 Part B: mod-owned parts of the run save

**Source.** The JSON of the game's own save, `RunManager.ToSave(null)` serialized with the game's serializer, taken at
the same moments the game saves (room entry) and on resume from the loaded save. This is the JSON the game writes to
`current_run.save`, with every mod's additions in it.

**What is mod-owned.** Cairn walks the JSON and keeps, for each object:

1. **Every `props` entry of a mod-added model:** a card, relic, enchantment or modifier whose model type
   `AssemblyInfo.ModForType` assigns to a mod.
2. **Every `props` entry a mod added to a game model:** a property name that is not a `[SavedProperty]` member of the
   model's type or its base types in `sts2.dll` (BaseLib's `SavedSpireField` names; Harmony-added props).
3. **Every JSON member the game's own type does not declare:** a property of the object's `JsonTypeInfo` with no
   matching member in `sts2.dll` (BaseLib's `save_dict_*`, or another library's).

Modifiers are skipped: E10 already records their props. **[inferred]**: that rule 3 can be checked through
`JsonTypeInfo.Properties` (BaseLib's properties are built with `JsonMetadataServices.CreatePropertyInfo` and have no
attribute provider in `sts2.dll`). This needs a prototype.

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
yet, so this needs a test.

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
| First save of a new run (entering the first room) | ModState, occasion 1, with every part. Before it, mods may still be setting up their run. |
| Every room-entry boundary | Boundary key 30 (digest). ModState, occasion 3, only when the digest differs from the last ModState's. |
| Resume | Session key 30 (inventory) when it differs. ModState, occasion 2, after the Session record and the reload's echoed boundaries, from the loaded save. |
| Tape finalized | Header key 130 copies preamble key 30. |

An occasion-3 record holds the whole mod state, not a difference, so each ModState stands alone.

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
| ModState, run start | 0 for Ultimate Custom Run (E10 has it); about 60 per mod-owned entry | |
| ModState, on change | the whole mod state again | a mod relic whose counter changes each fight: about 60 bytes × 30 = 1.8 KB |

So 0.5–3 KB on a 150 KB tape. For comparison, a whole run save is 75–86 KB of JSON and about 9 KB compressed mid-run;
writing it at every room entry would double a tape, which is why E13 keeps only the mod-owned parts.

**Cap:** a save-entry or code entry whose CBOR is over 4 KB is not written. Key 6 names it with
`"<pointer or config/code name>: too large (<n> bytes)"`, and the boundary digest still covers it, so Playback can still
check it. A recorder config `mod_state` (default on) turns parts B–D off; `mod_state_exclude` lists mod IDs to leave out.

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
   | Missing | refuses by default; the player can replay anyway, with that mod's entries skipped and reported |
   | Extra mod that affects gameplay, not on the tape | warns |

   Mods with `affects_gameplay: false` are listed but never block a replay.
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

1. Resuming a replay's run from its own patched save at the first save point (7.1 step 4): does the game accept it
   mid-room, and do mods behave as on a real resume? The fallback (`SavedProperties.Fill`) covers props only.
2. Telling mod-added JSON members from the game's (3.1 rule 3) through `JsonTypeInfo`.
3. That the game's manifest parser ignores an `spgn` key (3.2).
4. Co-op: each player's machine has its own config, and the co-op check compares only mod names
   (`PeerVersionInfo`). A tape records the local player's config only. Recording teammates' would need the mod to share
   it, which is out of scope.
5. Whether the Workshop can replace a mod's files during a session, which would make the hash taken at start-up differ
   from the files on disk. The hash is of what was loaded, which is what matters, but tools comparing with files on
   disk should know.
6. Number allocation with Spirebird (open question 1 in [`../spec/open-questions.md`](../spec/open-questions.md)).

## Numbers

Proposed, all meaningful only on Cairn tapes (core 9.3):

| Number | Where |
|---|---|
| kind **14** | ModState record |
| key **30** | preamble (inventory), Session (inventory when changed), Boundary (digest) |
| key **130** | header (inventory) |
| key **7** | inside E11's preamble key 21 / header key 121 |

**Depends on E12.** E12 (decision timing) is not final. Its draft adds keys 22–27 to every record kind, the preamble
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
  * int => any
}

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
