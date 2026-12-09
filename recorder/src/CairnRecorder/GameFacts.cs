using System.Text;
using HarmonyLib;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Debug;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves.Runs;
using MegaCrit.Sts2.Core.Timeline;
using Spgn;
using SpgnWriter;

namespace CairnRecorder;

/// <summary>Reads the facts the recorder writes from the running game.</summary>
internal static class GameFacts
{
    public static string GameVersion => ReleaseInfoManager.Instance?.ReleaseInfo?.Version ?? "UNKNOWN";

    public static string GitCommit => ReleaseInfoManager.Instance?.ReleaseInfo?.Commit ?? "UNKNOWN";

    /// <summary>
    /// E20: the platform (Godot's <c>OS.GetName()</c>) and the build's <c>main_assembly_hash</c>, which differs between
    /// the platforms' builds of one release. Null when neither can be read.
    /// </summary>
    public static GameBuildInfo? Build()
    {
        string? platform = null;
        int? hash = null;
        try { platform = Godot.OS.GetName(); }
        catch (Exception ex) { ModEntry.LogError($"Could not read the platform (left out): {ex.Message}"); }
        try { hash = ReleaseInfoManager.Instance?.ReleaseInfo?.MainAssemblyHash; }
        catch (Exception ex) { ModEntry.LogError($"Could not read the main assembly hash (left out): {ex.Message}"); }
        return string.IsNullOrEmpty(platform) && hash == null ? null : new GameBuildInfo { Platform = string.IsNullOrEmpty(platform) ? null : platform, MainAssemblyHash = hash };
    }

    public static List<ModEntryInfo> LoadedMods() => ModManager.GetLoadedMods()
        .Select(m => new ModEntryInfo(m.manifest?.id ?? "unknown", m.manifest?.version ?? "unknown"))
        .ToList();

    public static bool IsMultiplayer(RunState state) =>
        RunManager.Instance.NetService?.Type != NetGameType.Singleplayer || state.Players.Count > 1;

    /// <summary>The player whose anchors are written: the local player, or the first player.</summary>
    public static Player? AnchorPlayer(RunState state)
    {
        try { return LocalContext.GetMe(state) ?? state.Players.FirstOrDefault(); }
        catch { return state.Players.FirstOrDefault(); }
    }

    public static ulong LocalOwner(RunState state) => AnchorPlayer(state)?.NetId ?? 0;

    public static PreambleInfo Preamble(RunState state, bool resumed)
    {
        List<string> lockedEpochs = new(), unseenEncounters = new();
        bool firstRun = false;
        try
        {
            var unlocks = state.UnlockState.ToSerializable();
            var unlockedEpochs = unlocks.UnlockedEpochs.ToHashSet();
            var seenEncounters = unlocks.EncountersSeen.Select(id => id.ToString()).ToHashSet();
            lockedEpochs = EpochModel.AllEpochIds.Where(id => !unlockedEpochs.Contains(id)).ToList();
            unseenEncounters = ModelDb.AllEncounters.Select(e => e.Id.ToString()).Where(id => !seenEncounters.Contains(id)).ToList();
            firstRun = unlocks.NumberOfRuns == 0;
        }
        catch (Exception ex)
        {
            ModEntry.LogError($"Could not read the unlock state for the preamble (left out): {ex.Message}");
        }
        var (inventory, unattributed) = ModInventory();
        return new PreambleInfo
        {
            Seed = state.Rng.StringSeed ?? "",
            GameVersion = GameVersion,
            GitCommit = GitCommit,
            Mods = LoadedMods(),
            RunParams = new RunParamsInfo
            {
                Characters = state.Players.Select(p => p.Character.Id.ToString()).ToList(),
                Ascension = state.AscensionLevel,
                GameMode = (int)state.GameMode,
                Modifiers = state.Modifiers.Select(m => m.Id.ToString()).ToList(),
                ModifierProps = state.Modifiers.Select(ModifierProps).ToList(),
                // A daily run is in GameMode.Daily. DailyTime (the daily's date, for the score upload) is set only when
                // the daily screen starts the run, so a replay of a daily, which must not upload, has none.
                Daily = RunManager.Instance.DailyTime.HasValue || state.GameMode == GameMode.Daily,
                PlayerCount = state.Players.Count,
#if !STS2_0113_OR_LATER
                // v0.111 has no separate flag: custom runs are GameMode.Custom (3).
                IsCustom = state.GameMode == GameMode.Custom,
#else
                IsCustom = state.IsCustomGame,
#endif
                StartTime = RunStartTime(),
                Acts = Acts(state),
            },
            ModelIdHash = ModelIdSerializationCache.Hash,
            StartUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            Resumed = resumed,
            Multiplayer = IsMultiplayer(state),
            UnauditedVersion = !Recorder.IsAudited(GameVersion),
            LockedEpochs = lockedEpochs,
            UnseenEncounters = unseenEncounters,
            FirstRunProfile = firstRun,
            PlayerUnlocks = PlayerUnlocks(state),
            Console = ConsoleState(state),
            Build = Build(),
            ModInventory = inventory,
            UnattributedPatches = unattributed,
        };
    }

    /// <summary>
    /// E19: the run's act model IDs in act order, from <c>RunState.Acts</c> (drawn at embark, restored from a continued
    /// save). Null when they cannot be read.
    /// </summary>
    public static List<string>? Acts(RunState state)
    {
        try { return state.Acts.Select(a => a.Id.ToString()).ToList(); }
        catch (Exception ex)
        {
            ModEntry.LogError($"Could not read the run's acts (left out): {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// E16: the run's start time, <c>RunManager._startTime</c> (private in v0.111.0 and v0.114.0). The game sets it in
    /// <c>InitializeShared</c> before <c>RunStarted</c>: the current time for a new run, the save's <c>start_time</c>
    /// for a continued one. It names the run-history file. Null when it cannot be read or is not set.
    /// </summary>
    public static long? RunStartTime()
    {
        try { return Traverse.Create(RunManager.Instance).Field("_startTime").GetValue() is long t && t > 0 ? t : null; }
        catch (Exception ex)
        {
            ModEntry.LogError($"Could not read the run's start time (left out): {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// E14: the game's full-console setting and the run's own "used a debug command" flag, which the run save keeps
    /// across resumes. Read by name, so a build without either leaves it out. Any loaded mod already enables every
    /// console command (v0.114.0 <c>NDevConsole</c>), so the setting says what the player chose, not what was available.
    /// </summary>
    public static ConsoleStateInfo? ConsoleState(RunState state)
    {
        bool? fullConsole = null, usedDebug = null;
        try { fullConsole = Traverse.Create(AccessTools.TypeByName("MegaCrit.Sts2.Core.Saves.SaveManager")).Property("Instance").Property("SettingsSave").Property("FullConsole").GetValue() as bool?; }
        catch (Exception ex) { ModEntry.LogError($"Could not read the full-console setting (left out): {ex.Message}"); }
        try { usedDebug = Traverse.Create(state).Property("ExtraFields").Property("UsedDebugCommand").GetValue() as bool?; }
        catch (Exception ex) { ModEntry.LogError($"Could not read the run's debug flag (left out): {ex.Message}"); }
        return fullConsole == null && usedDebug == null ? null : new ConsoleStateInfo { FullConsole = fullConsole, UsedDebugCommand = usedDebug };
    }

    /// <summary>
    /// E13's mod inventory (each loaded mod's build and patch summary, in <see cref="LoadedMods"/> order) and the
    /// Harmony patches no loaded mod owns. Empty lists when they cannot be read.
    /// </summary>
    public static (List<ModBuildInfo> Inventory, List<UnattributedPatches> Unattributed) ModInventory()
    {
        try { return ModBuilds.Read(); }
        catch (Exception ex)
        {
            ModEntry.LogError($"Could not read the mod inventory (left out): {ex.Message}");
            return (new List<ModBuildInfo>(), new List<UnattributedPatches>());
        }
    }

    /// <summary>
    /// A modifier's saved settings as the game writes them into the run save and run history
    /// (<c>ModifierModel.ToSerializable().Props</c>, spgn-spec E10): its <c>[SavedProperty]</c> members, plus anything a mod
    /// adds there (Ultimate Custom Run adds its slider values to the game's own modifiers in a postfix on
    /// <c>ToSerializable</c>); null when it has none or they cannot be read. In v0.114.0 only the
    /// custom-run "character cards" modifier has one: the character whose cards it adds.
    /// </summary>
    public static ModifierPropsInfo? ModifierProps(ModifierModel modifier)
    {
        try
        {
            if (modifier.ToSerializable().Props is not { } saved) return null;
            // Card properties are a whole SerializableCard; not recorded (spgn-spec E10), only named.
            return ModifierPropsInfo.FromGroups(
                saved.ints?.Select(p => (p.name, p.value)),
                saved.bools?.Select(p => (p.name, p.value)),
                saved.strings?.Select(p => (p.name, (string?)p.value)),
                saved.intArrays?.Select(p => (p.name, (int[]?)p.value)),
                saved.modelIds?.Select(p => (p.name, (string?)p.value?.ToString())),
                (saved.cards?.Select(p => p.name) ?? []).Concat(saved.cardArrays?.Select(p => p.name) ?? []),
                (name, size) => ModEntry.Log($"Modifier {modifier.Id}: setting {name} is {size} bytes, over the " +
                                             $"{ModifierPropsInfo.MaxPropertyBytes}-byte cap; left out (named in run params key 8 key 6)."));
        }
        catch (Exception ex)
        {
            ModEntry.LogError($"Could not read the settings of modifier {modifier.Id} (left out): {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Each player's own unlocks (<c>Player.UnlockState</c>), keyed by net ID. The game fills them from each player's
    /// profile through the lobby, keeps them in the run save, and offers cards from the owning player's unlocks, so
    /// they can differ from the run's merged <c>RunState.UnlockState</c>. Every machine has every player's.
    /// </summary>
    public static Dictionary<ulong, PlayerUnlockInfo> PlayerUnlocks(RunState state)
    {
        var result = new Dictionary<ulong, PlayerUnlockInfo>();
        foreach (var player in state.Players)
        {
            try
            {
                var unlocks = player.UnlockState.ToSerializable();
                result[player.NetId] = new PlayerUnlockInfo
                {
                    UnlockedEpochs = unlocks.UnlockedEpochs.ToList(),
                    EncountersSeen = unlocks.EncountersSeen.Select(id => id.ToString()).ToList(),
                    NumberOfRuns = unlocks.NumberOfRuns,
                };
            }
            catch (Exception ex)
            {
                ModEntry.LogError($"Could not read a player's unlock state (left out): {ex.Message}");
            }
        }
        return result;
    }

    /// <summary>
    /// The content-ID vocabulary as text: comment lines with bit widths, then one <c>id : name</c> line per
    /// category, entry and epoch. Model IDs in action and choice payloads are these net IDs.
    /// </summary>
    public static string NetIdTableText()
    {
        var sb = new StringBuilder(1 << 16);
        sb.Append("# ").Append(Recorder.Name).Append(' ').Append(Recorder.Version).Append(" net-id table\n");
        sb.Append("# game_version=").Append(GameVersion).Append('\n');
        sb.Append("# hash=0x").Append(ModelIdSerializationCache.Hash.ToString("X8")).Append('\n');
        sb.Append("# entry_id_bits=").Append(ModelIdSerializationCache.EntryIdBitSize)
            .Append(" max_entry_id=").Append(ModelIdSerializationCache.MaxEntryId).Append('\n');
        sb.Append("# category_id_bits=").Append(ModelIdSerializationCache.CategoryIdBitSize)
            .Append(" max_category_id=").Append(ModelIdSerializationCache.MaxCategoryId).Append('\n');
        sb.Append("# epoch_id_bits=").Append(ModelIdSerializationCache.EpochIdBitSize)
            .Append(" max_epoch_id=").Append(ModelIdSerializationCache.MaxEpochId).Append('\n');
        Section(sb, "CATEGORIES", ModelIdSerializationCache.MaxCategoryId, ModelIdSerializationCache.GetCategoryForNetId);
        Section(sb, "ENTRIES", ModelIdSerializationCache.MaxEntryId, ModelIdSerializationCache.GetEntryForNetId);
        Section(sb, "EPOCHS", ModelIdSerializationCache.MaxEpochId, ModelIdSerializationCache.GetEpochIdForNetId);
        return sb.ToString();
    }

    private static void Section(StringBuilder sb, string title, int maxId, Func<int, string> name)
    {
        sb.Append('\n').Append(title).Append('\n');
        for (int i = 0; i <= maxId; i++) sb.Append(i).Append(" : ").Append(name(i)).Append('\n');
    }

    public static Dictionary<int, long> RunRng(RunState state) =>
        state.Rng.ToSerializable().Rngs.ToDictionary(kv => (int)kv.Key, kv => (long)kv.Value.counter);

    public static Dictionary<ulong, IReadOnlyDictionary<int, long>> PlayerRng(RunState state) =>
        state.Players.ToDictionary(p => p.NetId,
            p => (IReadOnlyDictionary<int, long>)p.PlayerRng.ToSerializable().Rngs.ToDictionary(kv => (int)kv.Key, kv => (long)kv.Value.counter));

    public static CMap StateAnchor(Player player, bool includeRelics)
    {
        var relics = player.Relics;
        return TapeRecords.StateAnchor(
            player.Creature.CurrentHp,
            player.Creature.MaxHp,
            player.Gold,
            DeckChecksum(player),
            player.Potions.Where(p => p != null).Select(p => p.Id.ToString()).ToList(),
            relics.Count,
            includeRelics ? relics.Select(r => r.Id.ToString()).ToList() : null);
    }

    /// <summary>
    /// A state anchor for every player, keyed by net ID (boundary key 12). Null for single-player runs, whose
    /// boundary key 9 already is the only player's anchor.
    /// </summary>
    public static Dictionary<ulong, CMap>? PlayerStates(RunState state, bool includeRelics)
    {
        if (state.Players.Count < 2) return null;
        var map = new Dictionary<ulong, CMap>();
        foreach (var player in state.Players) map[player.NetId] = StateAnchor(player, includeRelics);
        return map;
    }

    /// <summary>CRC-32C of the sorted deck lines <c>ID:upgrade:enchantment:amount</c> (see <see cref="DeckCrc"/>).</summary>
    public static uint DeckChecksum(Player player) => DeckCrc.Compute(player.Deck.Cards.Select(c =>
        new DeckCrc.DeckCard(c.Id.ToString(), c.CurrentUpgradeLevel, c.Enchantment?.Id.ToString(), c.Enchantment?.Amount ?? 0)));

    public static string RoomName(RunState state) => state.CurrentRoom?.GetType().Name ?? "";

    public static string? CurrentEventId(RunState state)
    {
        try { return state.CurrentRoom is EventRoom room ? room.CanonicalEvent.Id.ToString() : null; }
        catch { return null; }
    }

    public static List<string>? CurrentRestOptions(RunState state)
    {
        try
        {
            if (state.CurrentRoom is not RestSiteRoom room || room.Options is not { Count: > 0 } options) return null;
            return options.Select(o => o.OptionId).ToList();
        }
        catch { return null; }
    }

    /// <summary>The localization key of the event page on screen, written with choices made inside events.</summary>
    public static string? CurrentEventPage(RunState state)
    {
        try
        {
            if (state.CurrentRoom is not EventRoom) return null;
            return RunManager.Instance.EventSynchronizer.GetLocalEvent()?.Description?.LocEntryKey;
        }
        catch { return null; }
    }
}
