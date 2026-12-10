using Spgn;

namespace SpgnWriter;

/// <summary>Loaded mod as written to the preamble and header: <c>[id, version]</c>.</summary>
public readonly record struct ModEntryInfo(string Id, string Version);

/// <summary>Run parameters (header key 5, preamble key 5).</summary>
public sealed class RunParamsInfo
{
    public List<string> Characters { get; init; } = new();
    public int Ascension { get; init; }
    /// <summary>The running build's <c>GameMode</c> value.</summary>
    public int GameMode { get; init; }
    public List<string> Modifiers { get; init; } = new();
    public bool Daily { get; init; }
    public int PlayerCount { get; init; } = 1;
    /// <summary>
    /// The game's custom-run flag. Written as key 7, an extension of this recorder: v0.113 keeps the custom flag
    /// apart from <c>GameMode</c>, so <c>GameMode</c> alone no longer says whether a run was custom.
    /// </summary>
    public bool? IsCustom { get; init; }
    /// <summary>
    /// Each modifier's saved settings, same order as <see cref="Modifiers"/>, null where it has none. Written as key 8,
    /// an extension of this recorder (spgn-spec E10), only when at least one modifier has settings: a custom run's
    /// "character cards" modifier cannot be set up without the character it names.
    /// </summary>
    public List<ModifierPropsInfo?> ModifierProps { get; init; } = new();
    /// <summary>
    /// The run's start time in Unix seconds, as the game keeps it (<c>RunManager._startTime</c>, the run save's and the
    /// run-history file's <c>start_time</c>; the history file is named <c>&lt;start_time&gt;.run</c>). A continued save
    /// keeps the original run's value. Written as key 9, an extension of this recorder (spgn-spec E16); null when it
    /// cannot be read.
    /// </summary>
    public long? StartTime { get; init; }
    /// <summary>
    /// The run's act model IDs in act order (<c>RunState.Acts</c>). Written as key 10, an extension of this recorder
    /// (spgn-spec E19); null when they cannot be read. The game draws the acts from the profile, every player's unlocks
    /// and whatever mods change the draw, so the seed alone does not fix them.
    /// </summary>
    public List<string>? Acts { get; init; }

    public CMap ToCbor()
    {
        var map = new CMap
        {
            { 1, Characters },
            { 2, Ascension },
            { 3, GameMode },
            { 4, Modifiers },
            { 5, Daily },
            { 6, PlayerCount },
        };
        map.AddIf(7, IsCustom);
        if (ModifierProps.Any(p => p is { IsEmpty: false }))
            map.Add(8, Modifiers.Select((_, i) => i < ModifierProps.Count && ModifierProps[i] is { IsEmpty: false } p ? p.ToCbor() : null).ToList());
        map.AddIf(9, StartTime);
        if (Acts is { Count: > 0 }) map.Add(10, Acts);
        return map;
    }

    public static RunParamsInfo FromCbor(CborMap? raw) => raw == null
        ? new RunParamsInfo()
        : new RunParamsInfo
        {
            Characters = raw.Strings(1),
            Ascension = raw.Int(2) ?? 0,
            GameMode = raw.Int(3) ?? 0,
            Modifiers = raw.Strings(4),
            Daily = raw.Bool(5) ?? false,
            PlayerCount = raw.Int(6) ?? 1,
            IsCustom = raw.Bool(7),
            ModifierProps = TapeModifierProps.ReadList(raw.List(8), raw.Strings(4).Count)
                .Select(p => p == null ? null : ModifierPropsInfo.From(p)).ToList(),
            StartTime = raw.Long(9),
            Acts = raw.List(10) == null ? null : raw.Strings(10),
        };
}

/// <summary>
/// A modifier's saved settings (run params key 8 entry, spgn-spec E10): the game's <c>SavedProperties</c> grouped by
/// type, each group a map from the game's property name to its value. Card and card-array properties are not
/// recorded; their names go in key 6.
/// </summary>
public sealed class ModifierPropsInfo
{
    public SortedDictionary<string, int> Ints { get; } = new(StringComparer.Ordinal);
    public SortedDictionary<string, bool> Bools { get; } = new(StringComparer.Ordinal);
    public SortedDictionary<string, string> Strings { get; } = new(StringComparer.Ordinal);
    public SortedDictionary<string, List<int>> IntArrays { get; } = new(StringComparer.Ordinal);
    /// <summary>Model IDs as <c>CATEGORY.ENTRY</c>.</summary>
    public SortedDictionary<string, string> ModelIds { get; } = new(StringComparer.Ordinal);
    public List<string> Omitted { get; } = new();

    public bool IsEmpty => Ints.Count == 0 && Bools.Count == 0 && Strings.Count == 0 && IntArrays.Count == 0 && ModelIds.Count == 0 && Omitted.Count == 0;

    public CMap ToCbor()
    {
        var map = new CMap();
        if (Ints.Count > 0) map.Add(1, Ints);
        if (Bools.Count > 0) map.Add(2, Bools);
        if (Strings.Count > 0) map.Add(3, Strings);
        if (IntArrays.Count > 0) map.Add(4, IntArrays);
        if (ModelIds.Count > 0) map.Add(5, ModelIds);
        if (Omitted.Count > 0) map.Add(6, Omitted);
        return map;
    }

    /// <summary>
    /// Largest CBOR encoding of one property value that is recorded (spgn-spec E10, the same cap as E13's entries).
    /// Mods keep whole configurations or generated card pools in a modifier's string properties; a larger value is left
    /// out and its name goes in key 6.
    /// </summary>
    public const int MaxPropertyBytes = 4096;

    /// <summary>
    /// Settings from the game's <c>SavedProperties</c> lists (name, value), one argument per list; null lists are
    /// empty. <paramref name="omitted"/> names the card and card-array properties, which are not recorded. String and
    /// int-array values over <see cref="MaxPropertyBytes"/> are left out and named in <see cref="Omitted"/> too
    /// (<paramref name="tooLarge"/> is told their name and size). Null when nothing is left.
    /// </summary>
    public static ModifierPropsInfo? FromGroups(
        IEnumerable<(string Name, int Value)>? ints, IEnumerable<(string Name, bool Value)>? bools,
        IEnumerable<(string Name, string? Value)>? strings, IEnumerable<(string Name, int[]? Value)>? intArrays,
        IEnumerable<(string Name, string? Value)>? modelIds, IEnumerable<string>? omitted,
        Action<string, int>? tooLarge = null)
    {
        var info = new ModifierPropsInfo();
        bool Fits(string name, object value)
        {
            int size = CborEncoder.Encode(value).Length;
            if (size <= MaxPropertyBytes) return true;
            info.Omitted.Add(name);
            tooLarge?.Invoke(name, size);
            return false;
        }
        foreach (var (n, v) in ints ?? []) info.Ints[n] = v;
        foreach (var (n, v) in bools ?? []) info.Bools[n] = v;
        foreach (var (n, v) in strings ?? []) if (v != null && Fits(n, v)) info.Strings[n] = v;
        foreach (var (n, v) in intArrays ?? []) if (v != null && Fits(n, v)) info.IntArrays[n] = v.ToList();
        foreach (var (n, v) in modelIds ?? []) if (v != null) info.ModelIds[n] = v;
        info.Omitted.AddRange(omitted ?? []);
        return info.IsEmpty ? null : info;
    }

    public static ModifierPropsInfo From(TapeModifierProps p)
    {
        var info = new ModifierPropsInfo();
        foreach (var (k, v) in p.Ints) info.Ints[k] = v;
        foreach (var (k, v) in p.Bools) info.Bools[k] = v;
        foreach (var (k, v) in p.Strings) info.Strings[k] = v;
        foreach (var (k, v) in p.IntArrays) info.IntArrays[k] = v.ToList();
        foreach (var (k, v) in p.ModelIds) info.ModelIds[k] = v;
        info.Omitted.AddRange(p.Omitted);
        return info;
    }
}

/// <summary>Everything the preamble record (kind 0) stores about a run when recording starts.</summary>
public sealed class PreambleInfo
{
    public string Seed { get; init; } = "";
    public string GameVersion { get; init; } = "UNKNOWN";
    public string GitCommit { get; init; } = "UNKNOWN";
    public List<ModEntryInfo> Mods { get; init; } = new();
    public RunParamsInfo RunParams { get; init; } = new();
    public string RecorderName { get; init; } = Recorder.Name;
    public string RecorderVersion { get; init; } = Recorder.Version;
    public uint ModelIdHash { get; init; }
    public long StartUnix { get; init; }
    public bool Resumed { get; init; }
    public bool Multiplayer { get; init; }
    /// <summary>True when the game build is not in <see cref="Recorder.AuditedGameVersions"/>.</summary>
    public bool UnauditedVersion { get; init; }
    public List<string> LockedEpochs { get; init; } = new();
    public List<string> UnseenEncounters { get; init; } = new();
    public bool FirstRunProfile { get; init; }
    /// <summary>
    /// Each player's own unlocks, keyed by net ID (preamble key 20, header key 120; an extension). Keys 12–14 hold
    /// only the run's merged unlock state, which in co-op is the union of every player's.
    /// </summary>
    public Dictionary<ulong, PlayerUnlockInfo> PlayerUnlocks { get; init; } = new();
    /// <summary>
    /// Set on a branched tape: the replayed tape its first records were copied from (preamble key 21, header key 121;
    /// an extension). See <see cref="TapeBranch"/>.
    /// </summary>
    public BranchInfo? BranchedFrom { get; init; }
    /// <summary>
    /// Each loaded mod's build, in the order of <see cref="Mods"/> (preamble key 30; spgn-spec E13).
    /// Empty when unknown.
    /// </summary>
    public List<ModBuildInfo> ModInventory { get; init; } = new();
    /// <summary>Harmony patches that belong to no loaded mod, by owner ID (preamble key 31; E13).</summary>
    public List<UnattributedPatches> UnattributedPatches { get; init; } = new();
    /// <summary>
    /// The console setting and the game's own debug flag when recording started (preamble key 32; an extension, E14).
    /// Null when they could not be read.
    /// </summary>
    public ConsoleStateInfo? Console { get; init; }
    /// <summary>
    /// The platform the game ran on and its build's main_assembly_hash (preamble key 36, header key 122; an extension,
    /// E20). Null when neither could be read. For information only: never compared when replaying.
    /// </summary>
    public GameBuildInfo? Build { get; init; }
}

/// <summary>
/// E14, preamble and session key 32: the game's full-console setting (<c>SettingsSave.FullConsole</c>) and the run's
/// own "used a debug command" flag (<c>RunState.ExtraFields.UsedDebugCommand</c>, kept in the run save).
/// </summary>
public sealed class ConsoleStateInfo
{
    public bool? FullConsole { get; init; }
    public bool? UsedDebugCommand { get; init; }

    public CMap ToCbor() => new CMap().AddIf(1, FullConsole).AddIf(2, UsedDebugCommand);

    public static ConsoleStateInfo? FromCbor(CborMap? raw) =>
        raw == null ? null : new ConsoleStateInfo { FullConsole = raw.Bool(1), UsedDebugCommand = raw.Bool(2) };
}

/// <summary>
/// E20 (preamble key 36, header key 122): the platform the game ran on (Godot's <c>OS.GetName()</c>) and the build's
/// <c>main_assembly_hash</c> from <c>release_info.json</c>. The hash differs between the platforms' builds of one release
/// (v0.114.0: -1918903744 on Windows, -18123171 on Linux), so which game version a tape is from is the game version
/// (header key 2) alone, and neither value is ever compared.
/// </summary>
public sealed class GameBuildInfo
{
    public string? Platform { get; init; }
    public int? MainAssemblyHash { get; init; }

    public CMap ToCbor() => new CMap().AddIf(1, Platform).AddIf(2, MainAssemblyHash);

    public static GameBuildInfo? FromCbor(CborMap? raw) =>
        raw == null ? null : new GameBuildInfo { Platform = raw.String(1), MainAssemblyHash = raw.Int(2) };
}

/// <summary>
/// E14, header key 132: the console facts of the whole tape. <see cref="DebugFlag"/> is true when the game's debug flag
/// was set at the start or at any resume, or a debug-only command was recorded.
/// </summary>
public sealed class ConsoleTally
{
    public bool? FullConsole { get; init; }
    public bool DebugFlag { get; init; }
    public int Commands { get; init; }
    public int RunChanging { get; init; }

    public CMap ToCbor() => new CMap().AddIf(1, FullConsole).AddIf(2, DebugFlag).AddIf(3, Commands).AddIf(4, RunChanging);
}

/// <summary>
/// The unlocks a player entered the run with: the game's <c>Player.UnlockState</c>, in the shape of its
/// <c>SerializableUnlockState</c>. Card offers use the owning player's own unlocks, so a replayer needs each player's.
/// </summary>
public sealed class PlayerUnlockInfo
{
    public List<string> UnlockedEpochs { get; init; } = new();
    public List<string> EncountersSeen { get; init; } = new();
    public int NumberOfRuns { get; init; }

    public CMap ToCbor() => new() { { 1, UnlockedEpochs }, { 2, EncountersSeen }, { 3, NumberOfRuns } };

    public static PlayerUnlockInfo FromCbor(CborMap raw) => new()
    {
        UnlockedEpochs = raw.Strings(1),
        EncountersSeen = raw.Strings(2),
        NumberOfRuns = raw.Int(3) ?? 0,
    };

    /// <summary>A net-ID-keyed map of unlock states, as written in preamble key 20, header key 120 and session key 20.</summary>
    public static CMap MapToCbor(IReadOnlyDictionary<ulong, PlayerUnlockInfo> players)
    {
        var map = new CMap();
        foreach (var (id, unlocks) in players.OrderBy(kv => kv.Key)) map.Add(checked((long)id), unlocks.ToCbor());
        return map;
    }

    public static Dictionary<ulong, PlayerUnlockInfo> MapFromCbor(CborMap? raw)
    {
        var result = new Dictionary<ulong, PlayerUnlockInfo>();
        if (raw == null) return result;
        foreach (var (k, v) in raw.Raw)
            if (k is long id && id >= 0 && v is Dictionary<object, object?> d) result[(ulong)id] = FromCbor(new CborMap(d));
        return result;
    }
}

/// <summary>Recorder identity written to the preamble and header key 6.</summary>
public static class Recorder
{
    public const string Name = "cairn-recorder";

    /// <summary>Names this recorder wrote in key 6 before: tapes written up to commit c617d78 say "spgn-recorder".</summary>
    public static readonly IReadOnlyList<string> FormerNames = new[] { "spgn-recorder" };

    /// <summary>True when a key-6 name is this recorder's, current or former.</summary>
    public static bool IsOwnName(string? name) => name is not null && (name == Name || FormerNames.Contains(name, StringComparer.Ordinal));

    /// <summary>
    /// The version written in key 6. Must equal the package version (`CairnRecorder.csproj` and
    /// `content/CairnRecorder/CairnRecorder.json`; `RecorderVersionTests` checks it): 0.5.10 shipped from e93405f1 with
    /// this still at "0.5.9", so tapes written from then until this fix say 0.5.9 but have 0.5.10's behaviour.
    /// </summary>
    public const string Version = "0.5.10";

    /// <summary>
    /// Game builds this recorder is built and checked against (one build per entry, see build.ps1 -GameTarget).
    /// Tapes from any other build get the "unaudited version" flag (preamble key 11, header 9.7).
    /// </summary>
    public static readonly IReadOnlyList<string> AuditedGameVersions = new[] { "v0.111.0", "v0.113.0", "v0.113.1", "v0.114.0" };

    /// <summary>Exact match on the game's release version string, such as <c>v0.113.0</c>.</summary>
    public static bool IsAudited(string gameVersion) => AuditedGameVersions.Contains(gameVersion, StringComparer.Ordinal);
}

/// <summary>
/// Builds body records. Each record is a CBOR map with key 0 = kind and key 1 = anchor, followed by the
/// kind's own keys, as described in docs/FORMAT.md. Optional keys are left out when they have no value.
/// </summary>
public static class TapeRecords
{
    private static CMap Start(RecordKind kind, long anchor) => new() { { 0, (int)kind }, { 1, anchor } };

    public static CMap Preamble(PreambleInfo p)
    {
        // The preamble carries no anchor in key 1: key 1 is the seed (format 0.2).
        var map = new CMap
        {
            { 0, (int)RecordKind.Preamble },
            { 1, p.Seed },
            { 2, p.GameVersion },
            { 3, p.GitCommit },
            { 4, p.Mods.Select(m => new object[] { m.Id, m.Version }).ToList() },
            { 5, p.RunParams.ToCbor() },
            { 6, new object[] { p.RecorderName, p.RecorderVersion } },
            { 7, p.ModelIdHash },
            { 8, p.StartUnix },
            { 9, p.Resumed },
            { 10, p.Multiplayer },
            { 11, p.UnauditedVersion },
        };
        if (p.LockedEpochs.Count > 0) map.Add(12, p.LockedEpochs);
        if (p.UnseenEncounters.Count > 0) map.Add(13, p.UnseenEncounters);
        if (p.FirstRunProfile) map.Add(14, true);
        // Key 20, an extension: each player's own unlocks, keyed by net ID.
        if (p.PlayerUnlocks.Count > 0) map.Add(20, PlayerUnlockInfo.MapToCbor(p.PlayerUnlocks));
        // Key 21, an extension: the tape this one branched from.
        if (p.BranchedFrom != null) map.Add(21, p.BranchedFrom.ToCbor());
        // Key 32, an extension (E14): the console setting and the game's debug flag.
        if (p.Console != null) map.Add(32, p.Console.ToCbor());
        // Key 36, an extension (E20): the platform and the build's main_assembly_hash.
        if (p.Build != null) map.Add(36, p.Build.ToCbor());
        // Keys 30 and 31, an extension (spgn-spec E13): each mod's build, and patches no loaded mod owns.
        if (p.ModInventory.Count > 0) map.Add(30, ModBuildInfo.ListToCbor(p.ModInventory));
        if (p.UnattributedPatches.Count > 0) map.Add(31, p.UnattributedPatches.Select(u => (object?)u.ToCbor()).ToList());
        return map;
    }

    public static PreambleInfo ReadPreamble(CborMap raw) => new()
    {
        Seed = raw.String(1) ?? "",
        GameVersion = raw.String(2) ?? "UNKNOWN",
        GitCommit = raw.String(3) ?? "UNKNOWN",
        Mods = (raw.List(4) ?? new List<object?>()).OfType<List<object?>>()
            .Select(m => new ModEntryInfo(m.ElementAtOrDefault(0) as string ?? "", m.ElementAtOrDefault(1) as string ?? ""))
            .ToList(),
        RunParams = RunParamsInfo.FromCbor(raw.Map(5)),
        RecorderName = raw.List(6)?.ElementAtOrDefault(0) as string ?? Recorder.Name,
        RecorderVersion = raw.List(6)?.ElementAtOrDefault(1) as string ?? Recorder.Version,
        ModelIdHash = (uint)(raw.Long(7) ?? 0),
        StartUnix = raw.Long(8) ?? 0,
        Resumed = raw.Bool(9) ?? false,
        Multiplayer = raw.Bool(10) ?? false,
        UnauditedVersion = raw.Bool(11) ?? false,
        LockedEpochs = raw.Strings(12),
        UnseenEncounters = raw.Strings(13),
        FirstRunProfile = raw.Bool(14) ?? false,
        PlayerUnlocks = PlayerUnlockInfo.MapFromCbor(raw.Map(20)),
        BranchedFrom = BranchInfo.FromCbor(raw.Map(21)),
        Console = ConsoleStateInfo.FromCbor(raw.Map(32)),
        Build = GameBuildInfo.FromCbor(raw.Map(36)),
        ModInventory = ModBuildInfo.ListFromCbor(raw.List(30)) ?? new List<ModBuildInfo>(),
        UnattributedPatches = SpgnWriter.UnattributedPatches.ListFromCbor(raw.List(31)),
    };

    public static CMap NetIdTable(long anchor, string text) => new() { { 0, (int)RecordKind.NetIdTable }, { 1, anchor }, { 2, text } };

    /// <summary>
    /// An action. <paramref name="gameActionId"/> (key 6, an extension) is the game's <c>GameAction.Id</c>, the ID
    /// that <c>action_resumed</c> aux records and the game's own combat replay events refer to.
    /// </summary>
    public static CMap Action(long anchor, int typeId, ulong owner, byte[] payload, string typeName, uint? gameActionId = null)
    {
        var map = new CMap
        {
            { 0, (int)RecordKind.Action }, { 1, anchor }, { 2, typeId }, { 3, owner }, { 4, payload }, { 5, typeName },
        };
        return map.AddIf(6, gameActionId);
    }

    public static CMap Choice(long anchor, uint choiceId, ulong owner, byte[] payload, int choiceType, string? eventPage)
    {
        var map = Start(RecordKind.Choice, anchor);
        map.Add(2, choiceId);
        map.Add(3, owner);
        map.Add(4, payload);
        map.Add(5, choiceType);
        return map.AddIf(6, eventPage);
    }

    /// <summary>A boundary. RNG maps are null for boundaries recorded without RNG (room exit, turn start).</summary>
    public static CMap Boundary(long anchor, BoundaryType type, IReadOnlyDictionary<int, long>? runRng,
        IReadOnlyDictionary<ulong, IReadOnlyDictionary<int, long>>? playerRng, int totalFloor, int actIndex, string room,
        string? data = null, CMap? state = null, string? eventId = null, IReadOnlyList<string>? restOptions = null,
        IReadOnlyDictionary<ulong, CMap>? playerStates = null, uint? modStateDigest = null)
    {
        var map = Start(RecordKind.Boundary, anchor);
        map.Add(2, (int)type);
        if (runRng != null) map.Add(3, RngMap(runRng));
        if (playerRng != null) map.Add(4, PlayerRngMap(playerRng));
        map.Add(5, totalFloor);
        map.Add(6, actIndex);
        map.Add(7, room);
        map.AddIf(8, data);
        map.AddIf(9, state);
        map.AddIf(10, eventId);
        if (restOptions != null) map.Add(11, restOptions.ToList());
        // Key 12, an extension: a state anchor per player, keyed by net ID (multiplayer runs only).
        if (playerStates is { Count: > 0 }) map.Add(12, PlayerMap(playerStates));
        // Key 30, an extension (spgn-spec E13): the mod state digest, on room entries after a save with mod state.
        return map.AddIf(30, modStateDigest);
    }

    /// <summary>The state anchor (boundary key 9). Relic IDs are included only at the run end.</summary>
    public static CMap StateAnchor(int hp, int maxHp, int gold, uint deckCrc, IReadOnlyList<string> potions, int relicCount,
        IReadOnlyList<string>? relics = null)
    {
        var map = new CMap
        {
            { 1, hp }, { 2, maxHp }, { 3, gold }, { 4, deckCrc }, { 5, potions.ToList() }, { 6, relicCount },
        };
        if (relics != null) map.Add(7, relics.ToList());
        return map;
    }

    /// <summary>
    /// A session record (resume). Key 20 (<paramref name="playerUnlocks"/>, an extension) is each player's unlocks as
    /// the resumed save holds them, keyed by net ID. Key 30 (<paramref name="modInventory"/>, spgn-spec E13) is the
    /// resumed game's mod inventory, given only when it differs from the preamble's. Key 10 (<paramref name="acts"/>, E19)
    /// is the resumed run's act IDs.
    /// </summary>
    public static CMap Session(long anchor, long resumedAtUnix, IReadOnlyDictionary<int, long> runRng,
        IReadOnlyDictionary<ulong, IReadOnlyDictionary<int, long>> playerRng,
        IReadOnlyDictionary<ulong, PlayerUnlockInfo>? playerUnlocks = null, ConsoleStateInfo? console = null, IReadOnlyList<ModBuildInfo>? modInventory = null, IReadOnlyList<string>? acts = null)
    {
        var map = new CMap
        {
            { 0, (int)RecordKind.Session }, { 1, anchor }, { 2, resumedAtUnix }, { 3, RngMap(runRng) }, { 4, PlayerRngMap(playerRng) },
        };
        if (playerUnlocks is { Count: > 0 }) map.Add(20, PlayerUnlockInfo.MapToCbor(playerUnlocks));
        // Key 32, an extension (E14): the console setting and the game's debug flag in the resumed run.
        if (console != null) map.Add(32, console.ToCbor());
        if (modInventory is { Count: > 0 }) map.Add(30, ModBuildInfo.ListToCbor(modInventory));
        // Key 10, an extension (E19): the resumed run's act IDs.
        if (acts is { Count: > 0 }) map.Add(10, acts.ToList());
        return map;
    }

    /// <summary>
    /// An aux record. Keys 8–10 are extensions: the game action ID (<c>hook_action</c>, <c>action_resumed</c>), the
    /// hook ID and the game action type name (<c>hook_action</c>).
    /// </summary>
    public static CMap Aux(long anchor, string auxType, ulong owner, string? data = null, string? data2 = null, int? index = null, int? gold = null,
        uint? gameActionId = null, uint? hookId = null, string? actionType = null)
    {
        var map = Start(RecordKind.Aux, anchor);
        map.Add(2, auxType);
        map.Add(3, owner);
        map.AddIf(4, data);
        map.AddIf(6, data2);
        map.AddIf(5, index);
        map.AddIf(7, gold);
        map.AddIf(8, gameActionId);
        map.AddIf(9, hookId);
        return map.AddIf(10, actionType);
    }

    /// <summary>
    /// Kind 13, an extension: a network message from another player, written when the game hands it to its
    /// handlers. <paramref name="payload"/> is the message's own <c>PacketWriter</c> serialization (without the
    /// message bus header); <paramref name="typeId"/> is the recording build's message type ID.
    /// <paramref name="deferred"/> is true when the game had held the message until the player reached its location.
    /// <paramref name="mod"/> (key 7) is the owning mod's manifest ID for a type a mod declares (<c>""</c> when no
    /// loaded mod owns it), null for the game's own; <paramref name="beforeRun"/> (key 8) is true when the game handed
    /// the message to its handlers before the run started.
    /// </summary>
    public static CMap NetMessage(long anchor, ulong sender, string typeName, byte[] payload, int typeId, bool deferred,
        string? mod = null, bool beforeRun = false)
    {
        var map = Start(RecordKind.NetMessage, anchor);
        map.Add(2, sender);
        map.Add(3, typeName);
        map.Add(4, payload);
        map.Add(5, typeId);
        if (deferred) map.Add(6, true);
        if (mod != null) map.Add(7, mod);
        if (beforeRun) map.Add(8, true);
        return map;
    }

    /// <summary>
    /// Kind 15, an extension (E14): a dev console command as the game ran it, before its effects. Key 4 is the issuing
    /// player, key 5 the game action ID of the <c>ConsoleCmdGameAction</c> that ran it (co-op), keys 6 and 7 the
    /// command's <c>IsNetworked</c> and <c>DebugOnly</c> (absent when the game has no command of that name).
    /// </summary>
    public static CMap ConsoleCommand(long anchor, string command, IReadOnlyList<string> args, ulong? issuer,
        uint? gameActionId, bool? networked, bool? debugOnly)
    {
        var map = Start(RecordKind.ConsoleCommand, anchor);
        map.Add(2, command);
        if (args.Count > 0) map.Add(3, args.ToList());
        map.AddIf(4, issuer);
        map.AddIf(5, gameActionId);
        map.AddIf(6, networked);
        map.AddIf(7, debugOnly);
        return map;
    }

    /// <summary>The longest message kept in a kind-17 record (E14 part B, key 3), in characters.</summary>
    public const int ConsoleMessageLimit = 200;

    /// <summary>
    /// Kind 17, an extension (E14 part B): the game's answer to the console command before it. Key 2 is
    /// <c>CmdResult.success</c> (absent when the command threw), key 3 its message (trimmed, cut to
    /// <see cref="ConsoleMessageLimit"/> characters, absent when empty), key 4 the seed the command gave an encounter's
    /// RNG, key 5 the full type name of the exception it threw.
    /// </summary>
    public static CMap ConsoleResult(long anchor, bool? success, string? message, ulong? encounterSeed, string? threw)
    {
        var map = Start(RecordKind.ConsoleResult, anchor);
        map.AddIf(2, success);
        message = message?.Trim();
        if (message is { Length: > ConsoleMessageLimit }) message = message[..ConsoleMessageLimit];
        if (!string.IsNullOrEmpty(message)) map.Add(3, message);
        map.AddIf(4, encounterSeed);
        map.AddIf(5, threw);
        return map;
    }

    /// <summary>
    /// Kind 16, Cairn E13 part E: the result of a screen a mod showed itself (spgn-spec <c>cairn.md</c>). Key 6 (the
    /// field) only when the screen has more than one task; key 8 (the result) only when it completed; key 10 (the
    /// outcome) only when it did not; keys 9 and 11 only the RNG streams that moved while the screen was open; key 4
    /// (the call site) only under a debug option.
    /// </summary>
    public static CMap ModChoice(long anchor, ulong owner, string screen, string? field, CMap? result, int? outcome,
        IReadOnlyDictionary<int, long>? runRng, IReadOnlyDictionary<ulong, IReadOnlyDictionary<int, long>>? playerRng,
        string? callSite = null)
    {
        var map = Start(RecordKind.ModChoice, anchor);
        map.Add(2, owner);
        map.AddIf(4, callSite);
        map.Add(5, screen);
        map.AddIf(6, field);
        map.AddIf(8, result);
        if (runRng is { Count: > 0 }) map.Add(9, RngMap(runRng));
        map.AddIf(10, outcome);
        if (playerRng is { Count: > 0 }) map.Add(11, PlayerRngMap(playerRng));
        return map;
    }

    /// <summary>A ModChoice result (key 8): value type in key 1, the value in key 2, for type 99 its text in key 3.</summary>
    public static CMap ModChoiceResult(int valueType, object? value = null, string? text = null) =>
        new CMap { { 1, valueType } }.AddIf(2, value).AddIf(3, text);

    public static CMap Fault(long anchor, string message) => new() { { 0, (int)RecordKind.Fault }, { 1, anchor }, { 2, message } };

    public static CMap Checksum(long anchor, uint checksumId, uint value, string context, string? stateBase64 = null, string? stateText = null)
    {
        var map = Start(RecordKind.Checksum, anchor);
        map.Add(2, checksumId);
        map.Add(3, value);
        map.Add(4, context);
        map.AddIf(5, stateBase64);
        return map.AddIf(6, stateText);
    }

    /// <summary>
    /// Reward type 7, card upgrade: an extension of this recorder for v0.113's <c>CardUpgradeReward</c>, which the
    /// format's reward types (1–6) do not cover. Like card removal, the claim carries the picked deck indices.
    /// </summary>
    public const RewardType CardUpgradeRewardType = (RewardType)7;

    public static CMap RewardClaim(long anchor, int setIndex, RewardType type, string? model = null, bool? upgraded = null,
        bool skipped = false, int? gold = null, IReadOnlyList<int>? deckIndices = null, ulong? owner = null)
    {
        var map = Start(RecordKind.RewardClaim, anchor);
        map.Add(2, setIndex);
        map.Add(3, (int)type);
        map.AddIf(4, model);
        map.AddIf(5, upgraded);
        if (skipped) map.Add(6, true);
        map.AddIf(7, gold);
        if (deckIndices is { Count: > 0 }) map.Add(8, deckIndices.ToList());
        // Key 9, an extension: the reward owner's net ID.
        return map.AddIf(9, owner);
    }

    /// <summary>A shop purchase. Key 8 (<paramref name="owner"/>, an extension) is the buyer's net ID.</summary>
    public static CMap ShopBuy(long anchor, ShopEntryKind kind, int slot, string? model, int price, bool? upgraded,
        IReadOnlyList<int>? deckIndices, ulong? owner = null)
    {
        var map = Start(RecordKind.ShopBuy, anchor);
        map.Add(2, (int)kind);
        map.Add(3, slot);
        map.AddIf(4, model);
        map.Add(5, price);
        map.AddIf(6, upgraded);
        if (deckIndices is { Count: > 0 }) map.Add(7, deckIndices.ToList());
        return map.AddIf(8, owner);
    }

    /// <summary>A rest-site option. Key 5 (<paramref name="owner"/>, an extension) is the player's net ID.</summary>
    public static CMap RestOption(long anchor, string option, IReadOnlyList<int>? deckIndices, bool success, ulong? owner = null)
    {
        var map = Start(RecordKind.RestOption, anchor);
        map.Add(2, option);
        if (success && deckIndices is { Count: > 0 }) map.Add(3, deckIndices.ToList());
        map.Add(4, success);
        return map.AddIf(5, owner);
    }

    public static CMap PlayResolved(long anchor, int cardIndex, string model) => new()
    {
        { 0, (int)RecordKind.PlayResolved }, { 1, anchor }, { 2, cardIndex }, { 3, model },
    };

    private static CMap PlayerMap(IReadOnlyDictionary<ulong, CMap> players)
    {
        var map = new CMap();
        foreach (var (id, state) in players) map.Add(checked((long)id), state);
        return map;
    }

    private static Dictionary<long, long> RngMap(IReadOnlyDictionary<int, long> counters) =>
        counters.OrderBy(kv => kv.Key).ToDictionary(kv => (long)kv.Key, kv => kv.Value);

    private static CMap PlayerRngMap(IReadOnlyDictionary<ulong, IReadOnlyDictionary<int, long>> players)
    {
        // Player net IDs are unsigned; CMap keys are signed, which covers every net ID the game assigns in practice.
        var map = new CMap();
        foreach (var (id, counters) in players) map.Add(checked((long)id), RngMap(counters));
        return map;
    }
}
