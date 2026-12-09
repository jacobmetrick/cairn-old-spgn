# Recording mod settings by scanning BaseLib's config registry

Design note, 2026-12-07. Status: **the BaseLib exception is approved (2026-12-07, see CLAUDE.md). Built on branches,
not merged:** Recorder 0.5.7 (this branch), Playback 0.9.93 and spgn-spec E13 part C (branches `claude/baselib-scan`).
See "Build status" at the end; a played run has verified it in the game.

## Short answer

- **D666:** yes. Act Toggler 2 keeps its act selection in a BaseLib config. A registry scan would have recorded it, and
  Playback already knows how to apply such a value. A fresh environment would have replayed D666 clean, even on a tape
  without E19's act list.
- **Recommendation:** record the whole of every config in BaseLib's `ModConfigRegistry` at run start and at each
  resume, written in the existing E13 part C format (ModState key 4). Read it by reflection, through a generic
  "settings source" interface. A full scan costs about 1–2 KB per session, so record all settings and don't try to
  sort gameplay settings from cosmetic ones.
- **The rule exception:** approve it, narrowly. BaseLib is *already* named in product code: part C's bare entries,
  Playback's `ApplyBaseLib` and `LibraryMods`. The scan adds no knowledge of any mod's gameplay. It only stops making
  each mod opt in to a registry it already uses.

## 1. What D666 was

Tape `D666EULNXUTP` is played run 5 (v0.114.0, Recorder 0.5.4, Defect, Acts from the Past plus Act Toggler 2).

- **What happened:** it replays clean 235/235 only when the environment has the recording player's
  `mod_configs\ActToggler2.cfg`. In a fresh environment (empty cfg) it diverges at record #2: RunStart, run RNG UpFront
  118 against 249 recorded. Playback gave no refusal and no warning.
  - Sources: sts2-envs `regression-2026-12-07.md` finding 1, `PLAYED-RUNS.md` rows 16 and 17,
    cairn-playback `docs/UNSUPPORTED-MODS.md`, spgn-spec `cairn.md` E19.
- **The cause:**
  - The config is `ActToggler2.ActToggler2Code.ActTogglerConfig : SimpleModConfig`, registered as
    `ModConfigRegistry.Register("ActToggler2", …)`.
  - It has three static string properties, `EnabledAct1`, `EnabledAct2` and `EnabledAct3`. Each is a list such as
    `"Overgrowth:100,ExordiumAct:0"`.
  - A finalizer on `ActModel.GetRandomList(Rng)` draws from the weights. So the settings change both which acts are
    drawn and how much of the run RNG is used.
  - The mod declares no `spgn.config` in its manifest, so part C recorded nothing.
- **What has been done:** E19 (Recorder 0.5.5, Playback 0.9.85) records the act list, which fixes the *acts*.
- **Would a registry scan have prevented it?** Yes.
  - `ModConfigRegistry.GetAll()` contains `ActToggler2`. Its three properties would have been written as bare entries
    in ModState key 4.
  - Playback's existing `DeclaredConfigReplay.ApplyBaseLib` would have set them in memory before the run. The mod reads
    them at draw time, so they take effect.
  - The RNG use would then match too. E19 alone fixes it only by overriding the draw.
- **What E19 doesn't cover, and a scan would:** Acts from the Past's own BaseLib config. Its settings change event
  pools and enemies: `RebalancedMode`, `AllowNonLegacySharedEventsInLegacyActs`,
  `AllowLegacySharedEventsInNonLegacyActs`, `DarvOnlyInLegacyActs` and `LegacyEnemiesGiveClassicSlimed`. No tape
  records them today. D666 passes only because every environment has the defaults.

## 2. BaseLib's config API (3.4.9; the 3.2.0 NuGet reference has the same core)

Only BaseLib 3.4.9 is in sts2-envs (one hash in every environment). The "3.4.8" in mod manifests is a `min_version`.

- **Registering:**
  - A mod subclasses `BaseLib.Config.ModConfig`, usually `SimpleModConfig`.
  - It calls `ModConfigRegistry.Register(modId, config)` at init. The config is kept only if it has settings or is
    visible in the mod list.
  - The registry is `private static Dictionary<string, ModConfig>`. Its public accessors are `Get(string)`,
    `Get<T>()` and `GetAll()` (ordered by ModId).
- **Settings:**
  - Settings are public static get/set properties on the config type. Instance properties are ignored.
  - `[ConfigIgnore]` or read-only means not a setting. `[ConfigHideInUI]` means a setting that isn't shown.
  - Types: bool, string, numerics (slider), enum (dropdown), Godot `Color`. Anything else throws, so every value has a
    `TypeDescriptor` invariant string.
- **Storage:**
  - Path: `OS.GetUserDataDir()/mod_configs/<Name>.cfg`.
  - Format: indented JSON `Dictionary<string,string>`, each value the invariant string.
  - BaseLib loads the file once, when the config is constructed at mod init. It saves on UI edit (debounced) and in a
    prefix on `NGame.Quit`.
- **Events:** `ConfigChanged` (a UI edit) and `OnConfigReloaded`.
- **Sizes seen:** BaseLib.cfg 812 B, SpireCodex 550 B, Downfall 351 B, ActsFromThePast 222 B, ActToggler2 155 B.

## 3. Which mods in our environments use it

| Mod | BaseLib config | Settings that affect gameplay |
|---|---|---|
| Act Toggler 2 | yes | all three (act draw and RNG) |
| Acts from the Past | yes | all five (events, enemies) |
| Downfall | yes (Downfall.dll) | `PrismaticOption` (card pools; already in the built-in declarations), `Hide*` ×8 (read once at launch); `AfterlifeColor` and `EnableCompendiumTools` are cosmetic |
| SpireCodex | probably (`SpireCodexConfig`; not decompiled) | likely none (UI) |
| BaseLib itself | `BaseLibConfig` | none (UI, logging) |
| Watcher (lamali) | depends on BaseLib, no config | — |
| Watcher (Boninall), Auto-Anthonyology, ARAM: Mayhem | no BaseLib config | they have their own JSON files, which a scan doesn't reach |

Of the 3 config-using gameplay mods, the scan covers all 3 with no work from their authors. The mods that keep their
own files still need a `user:`/`mod:` declaration, or stay listed in UNSUPPORTED-MODS.

## 4. Today's approach and where a scan plugs in

- **E13 part C** (ModState key 4, occasions 1 and 2) records only what a mod declares in `"spgn": {"config": [...]}`,
  or the embedded `ModDeclarations.json` fallback.
  - A *bare* entry already means "the BaseLib property of this name". It is read in
    `ModStateCapture.LiveConfigSource.BaseLibValue` through `AccessTools.TypeByName("BaseLib.Config.ModConfigRegistry")`,
    with no compile-time reference.
  - So the read path, the encoding and Playback's apply path exist already. What's missing is *enumeration*.
- **Seam:** `IDeclaredConfigSource` (`src/SpgnWriter/DeclaredConfig.cs`) and `ModStateCapture.ReadDeclared` /
  `DeclaredEntries` (`src/CairnRecorder/ModStateCapture.cs`). Proposed shape:
  - `ISettingsSource { string Name; IEnumerable<(string mod, string entry, string value)> Scan(loadedMods); }`
  - **`BaseLibRegistrySource`:** reflection only. It resolves `ModConfigRegistry.GetAll` once. If it is missing, or
    its shape is unexpected, it yields nothing and logs one line.
  - **`DeclaredSource`:** today's manifest entries, including `mod:`/`user:` files.
  - Results merge per mod. A declared entry wins over a scanned one with the same name. Mods left out by
    `mod_state_exclude` stay excluded.
- **E13 part E (mod screens) and E19 (acts)** are unaffected. They record *outcomes*; settings are *inputs*. Both stay:
  outcomes still help when a setting is read at launch (see section 6) or lives outside BaseLib.

## 5. What to record

- **Record every scanned setting.** Use the same property filter BaseLib uses: public static, readable and writable,
  not `[ConfigIgnore]`. Include `[ConfigHideInUI]`.
- **Don't try to classify settings.** Nothing in BaseLib marks a setting as gameplay or cosmetic, and guessing from
  names would be per-mod modelling by the back door. The cost of not classifying is small:
  - The whole of the current environments' configs is about 2 KB of text, less as CBOR. That's once per session,
    against tapes of hundreds of KB.
  - **Skip** configs whose owning mod's manifest says `affects_gameplay: false` (BaseLib's own). This is a generic
    rule that already exists in part A, it saves the largest config, and the information is redundant.
- **Non-redundant:**
  - Occasion 1 (run start) writes the full set.
  - Occasion 2 (resume) writes the full set again, as part C does today. That is about 1 KB per resume, and a reader
    then never needs an earlier session to know the settings. (Writing only changes was considered and left out.)
  - Optionally, a ModState diff (occasion 3) when `ConfigChanged` fires mid-run, written only if a value really
    changed.
- **Privacy:** the existing part C rules apply unchanged: the privacy regex, local paths left out, 4096 B per value,
  and left-out entries named in key 6. String settings are the risk; a free-text field could hold a name or a path.
- **Colours and enums** are written as BaseLib writes them, so a tape value is byte-identical to the cfg line.

## 6. Replay

- **Apply, don't just warn.** Playback already applies bare entries in memory (`DeclaredConfigReplay.ApplyBaseLib`).
  It restores the player's values at the end of the replay, ahead of BaseLib's quit save, so the player's cfg file is
  never overwritten. Scanned entries use the same path.
- **Warn when a recorded value differs from the player's.** That is one summary line per mod, plus the
  existing per-value log.
- **BaseLib missing, or a different version without `ModConfigRegistry`:** nothing is applied. Warn once: "this tape
  records N mod settings that could not be applied". Never refuse: BaseLib stays in `LibraryMods`.
- **A mod missing:** the existing `ModBuildCheck` rules apply. If the mod is present but at another version and a
  recorded property doesn't exist, warn and skip that one. If the player's config has a property the tape doesn't,
  leave it and note it (the tape came from an older mod version).
- **Settings read only at launch:** for example Downfall's `Hide*`, captured in its `CaptureStartupState`. Setting the
  property before the run doesn't change what the mod already captured, and Playback can't tell this generically.
  - Mitigation: record which values were *loaded at launch* separately from the current ones? No: BaseLib doesn't
    keep the loaded values apart, and the property holds the UI-edited value.
  - Instead, Playback says so in the mismatch warning: "values that differ were applied; a mod that reads its
    settings only at launch needs the game restarted with them". A later option is "write cfg and relaunch" in the
    headless `sts2env check` tooling. That is test tooling, not product.
- **Co-op seats from another player's view:** skipped, as part C is today.

## 7. Spec change (spgn-spec E13 part C, an extension, no new entry)

- **No new format.** Scanned values are bare entries in ModState key 4, the encoding part C already defines. Old
  Playback builds apply them already.
- **Add ModState key 8, `config_scanned`:** an array of mod IDs (preamble key 4 order) whose key 4 map is a full
  registry scan, not just declarations. A replayer can then say "settings complete" against "only declared".
- **Text:** a recorder MAY enumerate BaseLib's `ModConfigRegistry` (any version that offers `GetAll()` and static
  properties) and write every setting of each loaded mod whose manifest doesn't say `affects_gameplay: false`.
  Declarations still take precedence, and still cover files.
- **Session record:** no change. Resume diffs use the existing occasion-2 ModState.

## 8. The rule exception, honestly

- **For:**
  - BaseLib is a library with no gameplay of its own (`affects_gameplay: false`).
  - The scan names one *type* (`BaseLib.Config.ModConfigRegistry`) and never a gameplay mod.
  - It turns "each mod author must opt in" into "works for every BaseLib-config mod". That is the north star.
  - The dependency already exists in part C and in Playback's library list, so approving this formalises current
    practice rather than opening a new door.
- **Against:**
  - It couples Recorder to a third-party API that could change. Mitigated: reflection only, shape-checked, and a
    failure means "no scan", never a fault.
  - It is a precedent. Other libraries could ask for the same.
  - It records cosmetic settings too, a negligible cost.
- **Proposed wording for CLAUDE.md:** "Exception: BaseLib's config registry (`BaseLib.Config.ModConfigRegistry`) may be
  read by reflection as a generic settings source, behind an interface, with BaseLib optional. No other BaseLib
  feature and no mod built on it may be special-cased."

## 9. Step plan

1. **User decision** on the exception and the CLAUDE.md wording (section 8).
2. **spgn-spec:** extend E13 part C (scan, precedence, `affects_gameplay` skip, key 8).
3. **Recorder:**
   - Add `ISettingsSource` with `DeclaredSource` and `BaseLibRegistrySource`, and merge them in
     `ModStateCapture.ReadDeclared`.
   - Add a `config_scan` recorder option, on by default.
   - Unit tests with a fake registry type, and a missing registry. Run check-all-targets.
4. **Playback:**
   - Read key 8.
   - Add the per-mod mismatch summary, the "could not apply" warning, and skip-and-warn for unknown properties.
5. **Test:**
   - Record a D666-like run in a new env (`sts2env new baselib-scan`, Act Toggler 2 with non-default weights, and
     ActsFromThePast with RebalancedMode on).
   - Replay it in a fresh env with an empty cfg; expect a clean replay.
   - Add a regression row, and update UNSUPPORTED-MODS (Act Toggler 2 fully supported from that Recorder).
6. **Later:** a ModState diff on `ConfigChanged` mid-run, if a played run shows settings changed mid-run.

## Build status (2026-12-07)

- **Recorder 0.5.7:**
  - `SpgnWriter/BaseLibSettingsScan.cs` (reflection only; BaseLib's own `ConfigProperties` list, else the same rule)
    and `DeclaredConfig.Merge`. Wired in `ModStateCapture.ReadDeclared`, with ModState key 8 and the config option
    `config_scan`.
  - Unit tests: `SettingsScanTests`. check-all-targets: all OK (v0.111, v0.113, v0.114).
- **Playback 0.9.93:**
  - Reads key 8. Writes one summary per apply: the values in effect, the mods whose values differ from the player's,
    and a warning when some could not be applied.
  - Unit test in `DeclaredConfigTests`. check-all-targets: all OK.
- **spgn-spec:** E13 part C "Scanned settings", ModState key 8, and the replay rules.
- **In the game** (headless env `baselib-scan`, real BaseLib 3.4.9): Recorder logged "Mod config of ActToggler2,
  ActsFromThePast is recorded (all BaseLib settings of ActToggler2, ActsFromThePast)".
  - SpireCodex was not listed. Its manifest says it doesn't affect gameplay, or it registers no settings.
- **Played run (verified 2026-12-07):** PLAYED-RUNS 24, tape `F575183ZBYHX` (sts2-envs played-tapes, commit a9a5a8a),
  with Act Toggler 2 weights that aren't the default.
  - Recorder 0.5.8 logged "Mod config of ActsFromThePast, ActToggler2 is recorded (all BaseLib settings of …)". The
    tape has 6 ModState records.
  - Playback 0.9.96 in a fresh env with no `ActToggler2.cfg`: "Mod config: 8 of 8 value(s) in effect for the replay",
    4 of them differ from the env's own and are put back afterwards. Clean 75/75, no warning.
  - This is the check a re-record can't do: a re-record writes no ModState records, because ModState is written at run
    saves and a replay writes none.
