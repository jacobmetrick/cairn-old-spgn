using System.Text;

namespace Spgn;

/// <summary>
/// A decoded Spirebird <c>.spgn</c> tape: container header plus every body record in order.
/// Format 0.2, as written by spirebird-recorder 0.8.0. The layout is documented in docs/FORMAT.md.
/// </summary>
public sealed class SpgnTape
{
    private SpgnTape(TapeHeader header, IReadOnlyList<TapeRecord> records, bool crcValid, byte formatMajor, byte formatMinor)
    {
        Header = header;
        Records = records;
        CrcValid = crcValid;
        FormatMajor = formatMajor;
        FormatMinor = formatMinor;
        NetIds = records.OfType<NetIdTableRecord>().FirstOrDefault()?.Table;
        (PlayerIds, LocalPlayerId) = FindPlayers(records);
    }

    /// <summary>
    /// A tape translated in memory from a Spire Codex co-op journal (<see cref="Codex.CodexCoopTape"/>): its records
    /// carry no payloads; each action, choice and message is decoded from the journal line it was made from.
    /// </summary>
    internal SpgnTape(TapeHeader header, IReadOnlyList<TapeRecord> records, IReadOnlyList<ulong> playerIds, ulong localPlayerId,
        Codex.CodexJournal journal, IReadOnlyDictionary<int, Codex.CodexLine> journalLines)
    {
        Header = header;
        Records = records;
        CrcValid = true;
        PlayerIds = playerIds;
        LocalPlayerId = localPlayerId;
        Journal = journal;
        JournalLines = journalLines;
    }

    /// <summary>The Spire Codex journal this tape was translated from, or null for a tape read from a file.</summary>
    public Codex.CodexJournal? Journal { get; }

    /// <summary>For a translated journal: the journal line each action, choice and message record was made from, by record index.</summary>
    public IReadOnlyDictionary<int, Codex.CodexLine>? JournalLines { get; }

    /// <summary>
    /// The run's players by net ID, in the order the first boundary lists them: the per-player states (key 12, co-op
    /// tapes from spgn-recorder) or else the per-player RNG counters (key 4). Empty when the tape has neither.
    /// </summary>
    public IReadOnlyList<ulong> PlayerIds { get; }

    /// <summary>
    /// The player whose machine recorded the tape: the one whose key-12 state equals the local anchor (key 9) at every
    /// boundary that has both. On a single-player tape, the only player. Null when that cannot be told.
    /// </summary>
    public ulong? LocalPlayerId { get; }

    /// <summary>The player's position in <see cref="PlayerIds"/> (its slot, inferred from the order), or -1.</summary>
    public int SlotOf(ulong? netId) => netId is { } id ? PlayerIds.ToList().IndexOf(id) : -1;

    private static (IReadOnlyList<ulong>, ulong?) FindPlayers(IReadOnlyList<TapeRecord> records)
    {
        var boundaries = records.OfType<BoundaryRecord>().ToList();
        var ids = boundaries.FirstOrDefault(b => b.PlayerStates is { Count: > 0 })?.PlayerStates!.Keys.ToList()
            ?? boundaries.FirstOrDefault(b => b.PlayerRng is { Count: > 0 })?.PlayerRng!.Keys.ToList()
            ?? new List<ulong>();
        if (ids.Count == 1) return (ids, ids[0]);
        var candidates = new HashSet<ulong>(ids);
        bool compared = false;
        foreach (var b in boundaries)
        {
            if (b.State is not { } local || b.PlayerStates is not { Count: > 1 } states) continue;
            compared = true;
            candidates.RemoveWhere(id => !states.TryGetValue(id, out var s) || !SameAnchor(s, local));
        }
        return (ids, compared && candidates.Count == 1 ? candidates.First() : null);
    }

    private static bool SameAnchor(StateAnchor a, StateAnchor b) =>
        a.Hp == b.Hp && a.MaxHp == b.MaxHp && a.Gold == b.Gold && a.DeckCrc == b.DeckCrc && a.RelicCount == b.RelicCount;

    public TapeHeader Header { get; }

    public IReadOnlyList<TapeRecord> Records { get; }

    /// <summary>True when the trailing CRC-32C matches the file contents.</summary>
    public bool CrcValid { get; }

    public byte FormatMajor { get; }

    public byte FormatMinor { get; }

    /// <summary>The content-ID vocabulary the tape was recorded with, or null if the tape has none.</summary>
    public NetIdTable? NetIds { get; }

    public static SpgnTape Load(string path) => Parse(File.ReadAllBytes(path));

    public static SpgnTape Parse(byte[] bytes)
    {
        // A file that starts like a tape (or is empty) but ends before its CRC was not written to the end: a copy made
        // while the recorder was writing it, or a file cut off. Each section's length is checked before it is read, so
        // a cut anywhere is refused with this message, never replayed from the part that could be read.
        string magic = Encoding.ASCII.GetString(bytes, 0, Math.Min(4, bytes.Length));
        if (!"SPGN".StartsWith(magic, StringComparison.Ordinal))
            throw new FormatException("Not an .spgn file (missing SPGN magic).");
        if (bytes.Length < 10) throw CutShort(bytes.Length, "the header");
        byte major = bytes[4];
        byte minor = bytes[5];
        if (major != 0)
            throw new FormatException($"Unsupported .spgn format {major}.{minor}; this reader handles 0.x.");

        int pos = 6;
        long headerLength = BitConverter.ToUInt32(bytes, pos);
        pos += 4;
        if (pos + headerLength + 5 > bytes.Length) throw CutShort(bytes.Length, "the end of the header");
        var headerReader = new CborReader(bytes, pos);
        if (headerReader.Read() is not Dictionary<object, object?> headerMap)
            throw new FormatException("Tape header is not a CBOR map.");
        pos += (int)headerLength;

        char profile = (char)bytes[pos++];
        if (profile != 'V')
            throw new FormatException($"Unsupported body profile '{profile}'; only 'V' (CBOR) is supported.");
        long bodyLength = BitConverter.ToUInt32(bytes, pos);
        pos += 4;
        if (pos + bodyLength + 4 > bytes.Length) throw CutShort(bytes.Length, "the end of its records and CRC");
        int bodyEnd = pos + (int)bodyLength;

        uint storedCrc = BitConverter.ToUInt32(bytes, bytes.Length - 4);
        bool crcValid = Crc32C.Compute(bytes.AsSpan(0, bytes.Length - 4)) == storedCrc;

        var reader = new CborReader(bytes, pos);
        var (arrayMajor, count, _) = reader.ReadHead();
        if (arrayMajor != 4)
            throw new FormatException("Tape body does not start with a CBOR array.");

        // The producer comes first: it decides how the numbers in every record are read.
        var header = new TapeHeader(new CborMap(headerMap));
        var records = new List<TapeRecord>((int)Math.Min(count, 1_000_000));
        for (int i = 0; i < count && reader.Position < bodyEnd; i++)
        {
            int offset = reader.Position;
            if (reader.Read() is not Dictionary<object, object?> map)
                throw new FormatException($"Record {i} at offset {offset} is not a CBOR map.");
            records.Add(TapeRecord.Create(i, offset, new CborMap(map), header.Producer));
        }

        ConsoleResultRecord.Link(records);
        return new SpgnTape(header, records, crcValid, major, minor);
    }

    private static FormatException CutShort(int length, string missing) => new(
        $"The tape is cut short: the file ends after {length} bytes, before {missing}. It was not written to the end "
        + "(copied while it was still being recorded, or cut off).");
}

/// <summary>Header map fields. Keys follow Spirebird format 0.2.</summary>
public sealed class TapeHeader
{
    public TapeHeader(CborMap raw)
    {
        Raw = raw;
        Seed = raw.String(1) ?? "";
        GameVersion = raw.String(2) ?? "";
        Mods = (raw.List(3) ?? new List<object?>())
            .OfType<List<object?>>()
            .Select(m => new TapeMod(m.ElementAtOrDefault(0) as string ?? "", m.ElementAtOrDefault(1) as string ?? ""))
            .ToList();
        var recorder = raw.List(6);
        RecorderName = recorder?.ElementAtOrDefault(0) as string;
        RecorderVersion = recorder?.ElementAtOrDefault(1) as string;
        Producer = TapeProducers.FromName(RecorderName);
        bool ours = Producer == TapeProducer.Ours;
        RunParams = new RunParams(raw.Map(5) ?? new CborMap(new Dictionary<object, object?>()), ours);
        var claims = raw.Map(7);
        ResultValue = claims?.Int(1);
        Result = ResultValue switch
        {
            0 or 1 or 2 => (TapeResult)ResultValue,
            (int)TapeResult.InProgress when ours => TapeResult.InProgress,
            _ => null,
        };
        ClaimedFloor = claims?.Int(2);
        ClaimedScore = claims?.Int(3);
        ClaimedAct = claims?.Int(4);
        var integrity = raw.Map(9);
        Sessions = integrity?.Int(1) ?? 1;
        Rollbacks = integrity?.Int(2) ?? 0;
        Multiplayer = integrity?.Bool(4) ?? false;
        Faults = integrity?.Int(5) ?? 0;
        Incomplete = integrity?.Bool(6) ?? false;
        ResumeAnchor = ours ? integrity?.Long(8) : null;
        ModelIdHash = (uint)(raw.Long(100) ?? 0);
        GitCommit = raw.String(101) ?? "";
        LockedEpochs = raw.Strings(104);
        UnseenEncounters = raw.Strings(105);
        FirstRunProfile = raw.Bool(106) ?? false;
        PlayerUnlocks = ours ? TapePlayerUnlocks.ReadMap(raw.Map(120)) : new Dictionary<ulong, TapePlayerUnlocks>();
        var build = ours ? raw.Map(122) : null;
        Platform = build?.String(1);
        MainAssemblyHash = build?.Int(2);
    }

    public CborMap Raw { get; }
    public string Seed { get; }
    public string GameVersion { get; }
    public IReadOnlyList<TapeMod> Mods { get; }
    public RunParams RunParams { get; }
    /// <summary>The recorder's name from header key 6 (<c>[name, version]</c>), e.g. <c>spgn-recorder</c>.</summary>
    public string? RecorderName { get; }
    public string? RecorderVersion { get; }
    /// <summary>Whose format the tape's numbers follow, from <see cref="RecorderName"/>.</summary>
    public TapeProducer Producer { get; }
    /// <summary>The result as recorded (claims key 1).</summary>
    public int? ResultValue { get; }
    /// <summary>
    /// The result, or null when <see cref="ResultValue"/> is absent or not defined for the producer (3 is ours only).
    /// </summary>
    public TapeResult? Result { get; }
    public int? ClaimedFloor { get; }
    public int? ClaimedScore { get; }
    public int? ClaimedAct { get; }
    public int Sessions { get; }
    public int Rollbacks { get; }
    public bool Multiplayer { get; }
    public int Faults { get; }
    public bool Incomplete { get; }
    /// <summary>
    /// spgn-recorder extension (integrity key 8), on <see cref="TapeResult.InProgress"/> tapes: the anchor of the
    /// room-entry boundary the game would resume the run from. Records after it would be undone by a resume.
    /// Anchors are not unique on a tape; the resume point is the last RoomEnter boundary with this anchor.
    /// </summary>
    public long? ResumeAnchor { get; }
    public uint ModelIdHash { get; }
    public string GitCommit { get; }
    /// <summary>
    /// Cairn extension E20 (header key 122, key 1): the platform the game ran on, Godot's <c>OS.GetName()</c> (e.g.
    /// <c>Windows</c>, <c>Linux</c>). Null on tapes without it. For information only: tapes with the same
    /// <see cref="GameVersion"/> are from the same game version on any platform.
    /// </summary>
    public string? Platform { get; }
    /// <summary>
    /// Cairn extension E20 (header key 122, key 2): the build's <c>main_assembly_hash</c> from <c>release_info.json</c>.
    /// It differs between the platforms' builds of one release, so it is never compared. Null on tapes without it.
    /// </summary>
    public int? MainAssemblyHash { get; }
    /// <summary>
    /// Key 104: epochs not in the run's merged unlock state (core 4.5). In single player that is the player's own
    /// state; in co-op the union of every player's. Present only when non-empty.
    /// </summary>
    public IReadOnlyList<string> LockedEpochs { get; }
    /// <summary>Key 105: encounters not seen in the run's merged unlock state, as key 104.</summary>
    public IReadOnlyList<string> UnseenEncounters { get; }
    /// <summary>Key 106: the merged unlock state's number of runs is 0.</summary>
    public bool FirstRunProfile { get; }
    /// <summary>
    /// Cairn extension E9 (header key 120): each player's own unlocks, keyed by net ID. Empty on tapes without it.
    /// Ported by hand from Cairn Recorder branch claude/player-unlocks.
    /// </summary>
    public IReadOnlyDictionary<ulong, TapePlayerUnlocks> PlayerUnlocks { get; }
}

/// <summary>A player's unlocks at the start of the run, in the shape of the game's <c>SerializableUnlockState</c>.</summary>
public sealed record TapePlayerUnlocks(IReadOnlyList<string> UnlockedEpochs, IReadOnlyList<string> EncountersSeen, int NumberOfRuns)
{
    public static IReadOnlyDictionary<ulong, TapePlayerUnlocks> ReadMap(CborMap? raw)
    {
        var result = new Dictionary<ulong, TapePlayerUnlocks>();
        if (raw == null) return result;
        foreach (var (k, v) in raw.Raw)
        {
            ulong? id = k switch { long l when l >= 0 => (ulong)l, ulong u => u, _ => null };
            if (id == null || v is not Dictionary<object, object?> d) continue;
            var m = new CborMap(d);
            result[id.Value] = new TapePlayerUnlocks(m.Strings(1), m.Strings(2), m.Int(3) ?? 0);
        }
        return result;
    }
}

/// <summary>
/// One entry of a tape's mods list (header key 3, preamble key 4). Most entries are loaded mods, but a producer can
/// also put run metadata here: Spirebird Stats 1.3.0 adds <c>["spirebird-reset-policy", "v1:&lt;runId&gt;:…"]</c> to header
/// key 3 when its floor-reset rules are active.
/// </summary>
public readonly record struct TapeMod(string Id, string Version)
{
    /// <summary>The id Spirebird Stats 1.3.0 uses for its floor-reset rules entry.</summary>
    public const string SpirebirdResetPolicyId = "spirebird-reset-policy";

    /// <summary>True when this entry is run metadata a producer wrote, not a mod that was loaded.</summary>
    public bool IsRunMetadata => string.Equals(Id, SpirebirdResetPolicyId, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Spirebird's floor-reset rules for a run, from its <c>spirebird-reset-policy</c> mods entry:
/// <c>v1:&lt;runId&gt;:allowed|no_resets:clean|loss</c>. "No resets" is what spirebird.com calls NSQ.
/// </summary>
public readonly record struct SpirebirdResetPolicy(string RunId, bool ResetsAllowed, bool Violated)
{
    /// <summary>Reads the policy from a tape's mods list, or null when the tape has none or it is not version 1.</summary>
    public static SpirebirdResetPolicy? From(IEnumerable<TapeMod> mods)
    {
        foreach (var mod in mods)
        {
            if (!string.Equals(mod.Id, TapeMod.SpirebirdResetPolicyId, StringComparison.OrdinalIgnoreCase)) continue;
            return Parse(mod.Version);
        }
        return null;
    }

    /// <summary>Parses <c>v1:&lt;runId&gt;:allowed|no_resets:clean|loss</c>; null for anything else.</summary>
    public static SpirebirdResetPolicy? Parse(string value)
    {
        // The run id comes from Spirebird and is not known to be free of colons, so read the two flags from the end.
        var parts = value.Split(':');
        if (parts.Length < 4 || parts[0] != "v1") return null;
        string resets = parts[^2], outcome = parts[^1];
        if (resets is not ("allowed" or "no_resets") || outcome is not ("clean" or "loss")) return null;
        string runId = string.Join(':', parts[1..^2]);
        return new SpirebirdResetPolicy(runId, resets == "allowed", outcome == "loss");
    }

    /// <summary>A one-line description for the replay notes.</summary>
    public string Describe() =>
        (ResetsAllowed ? "Spirebird reset rules: floor resets allowed" : "Spirebird reset rules: no resets (NSQ)") +
        (Violated ? "; the run broke them." : "; the run kept to them.");
}

/// <summary>Who wrote a tape, which decides how the numbers it adds to Spirebird's format are read.</summary>
public enum TapeProducer
{
    /// <summary>No or an unrecognised recorder name: only Spirebird's core format 0.2 is read.</summary>
    Unknown = 0,
    /// <summary>
    /// Spirebird's recorder. Numbers beyond its format 0.2 are Spirebird's own, which this reader does not know, so they
    /// read as unknown (never as ours).
    /// </summary>
    Spirebird = 1,
    /// <summary>Our recorder (SpgnRecorder, being renamed Cairn Recorder): core format plus its extensions.</summary>
    Ours = 2,
}

public static class TapeProducers
{
    public const string SpirebirdName = "spirebird-recorder";

    /// <summary>
    /// The names our recorder writes in header key 6: <c>spgn-recorder</c> on every tape before the rename to Cairn
    /// Recorder, <c>cairn-recorder</c> from recorder commit 915dbc8 on.
    /// </summary>
    public static readonly IReadOnlyList<string> OurNames = new[] { "spgn-recorder", "cairn-recorder", CodexJournalName };

    /// <summary>The recorder name of a tape translated in memory from a Spire Codex co-op journal; it uses our extension keys.</summary>
    public const string CodexJournalName = "spire-codex-journal";

    public static TapeProducer FromName(string? name) =>
        name == null ? TapeProducer.Unknown
        : OurNames.Contains(name, StringComparer.Ordinal) ? TapeProducer.Ours
        : name == SpirebirdName ? TapeProducer.Spirebird
        : TapeProducer.Unknown;
}

public enum TapeResult
{
    Victory = 0,
    Defeat = 1,
    Abandoned = 2,
    /// <summary>
    /// spgn-recorder extension: a snapshot of a run that has not ended. <see cref="TapeHeader.ResumeAnchor"/> marks
    /// where the game would resume it; Spirebird never writes this value.
    /// </summary>
    InProgress = 3,
}

public sealed class RunParams
{
    /// <param name="ours">The tape is Cairn Recorder's, so key 8 (E10) means modifier settings.</param>
    public RunParams(CborMap raw, bool ours = false)
    {
        Characters = raw.Strings(1);
        Ascension = raw.Int(2) ?? 0;
        GameMode = raw.Int(3) ?? 0;
        Modifiers = raw.Strings(4);
        Daily = raw.Bool(5) ?? false;
        PlayerCount = raw.Int(6) ?? 1;
        ModifierProps = ours ? TapeModifierProps.ReadList(raw.List(8), Modifiers.Count) : Modifiers.Select(_ => (TapeModifierProps?)null).ToList();
        StartTime = ours && raw.Long(9) is long t && t > 0 ? t : null;
        Acts = ours && raw.List(10) != null ? raw.Strings(10) : null;
        IsCustom = ours ? raw.Bool(7) : null;
    }

    /// <summary>
    /// Cairn extension (run params key 7): the game's custom-run flag (<c>RunState.IsCustomGame</c>; v0.111:
    /// <c>GameMode.Custom</c>). A standard-mode run with modifiers from the custom-run screen is custom. Null when the
    /// tape does not say.
    /// </summary>
    public bool? IsCustom { get; }

    /// <summary>Character model IDs such as <c>CHARACTER.DEFECT</c>.</summary>
    public IReadOnlyList<string> Characters { get; }
    public int Ascension { get; }
    /// <summary>The game's <c>GameMode</c> enum value as recorded.</summary>
    public int GameMode { get; }
    /// <summary>Modifier model IDs such as <c>MODIFIER.SEALED_DECK</c>.</summary>
    public IReadOnlyList<string> Modifiers { get; }
    public bool Daily { get; }
    public int PlayerCount { get; }
    /// <summary>
    /// Cairn extension E10 (run params key 8): the saved settings of each modifier in <see cref="Modifiers"/>, same
    /// order and length; null where the modifier has none or the tape does not say.
    /// </summary>
    public IReadOnlyList<TapeModifierProps?> ModifierProps { get; }
    /// <summary>
    /// Cairn extension E16 (run params key 9): the run's start time in Unix seconds, the game's <c>start_time</c>, which
    /// names the run-history file <c>&lt;start_time&gt;.run</c>. A continued save keeps the original run's. Null when
    /// the tape does not say.
    /// </summary>
    public long? StartTime { get; }
    /// <summary>
    /// Cairn extension E19 (run params key 10): the run's act model IDs in act order, such as <c>ACT.OVERGROWTH</c>, as
    /// the game held them when recording started. Null when the tape does not say.
    /// </summary>
    public IReadOnlyList<string>? Acts { get; }
}

/// <summary>
/// A modifier's saved settings (Cairn extension E10): the game's <c>SavedProperties</c>, grouped by type as the game and
/// the run-history file's <c>modifiers[].props</c> group them. Keys are the game's property names.
/// </summary>
public sealed class TapeModifierProps
{
    public IReadOnlyDictionary<string, int> Ints { get; init; } = new Dictionary<string, int>();
    public IReadOnlyDictionary<string, bool> Bools { get; init; } = new Dictionary<string, bool>();
    public IReadOnlyDictionary<string, string> Strings { get; init; } = new Dictionary<string, string>();
    public IReadOnlyDictionary<string, IReadOnlyList<int>> IntArrays { get; init; } = new Dictionary<string, IReadOnlyList<int>>();
    /// <summary>Model-ID properties as <c>CATEGORY.ENTRY</c>, e.g. <c>CharacterModel</c> = <c>CHARACTER.REGENT</c>.</summary>
    public IReadOnlyDictionary<string, string> ModelIds { get; init; } = new Dictionary<string, string>();
    /// <summary>Properties the producer left out (types it does not record, such as cards).</summary>
    public IReadOnlyList<string> Omitted { get; init; } = Array.Empty<string>();

    public bool IsEmpty => Ints.Count == 0 && Bools.Count == 0 && Strings.Count == 0 && IntArrays.Count == 0 && ModelIds.Count == 0 && Omitted.Count == 0;

    /// <summary>Reads run params key 8, padded or cut to <paramref name="count"/> entries (one per modifier).</summary>
    public static IReadOnlyList<TapeModifierProps?> ReadList(List<object?>? raw, int count)
    {
        var result = new List<TapeModifierProps?>();
        for (int i = 0; i < count; i++)
            result.Add(raw != null && i < raw.Count && raw[i] is Dictionary<object, object?> d ? Read(new CborMap(d)) : null);
        return result;
    }


    /// <summary>
    /// Reads a modifier's <c>props</c> in the game's JSON shape (the run-history file's <c>modifiers[].props</c>, and
    /// Spire Codex's <c>modifier_props</c>): <c>{"model_ids": [{"name": "CharacterModel", "value": "CHARACTER.REGENT"}], ...}</c>.
    /// Null when it holds no property.
    /// </summary>
    public static TapeModifierProps? FromJson(System.Text.Json.JsonElement props)
    {
        if (props.ValueKind != System.Text.Json.JsonValueKind.Object) return null;
        Dictionary<string, T> Group<T>(string name, Func<System.Text.Json.JsonElement, T?> value) where T : class
        {
            var result = new Dictionary<string, T>(StringComparer.Ordinal);
            if (!props.TryGetProperty(name, out var list) || list.ValueKind != System.Text.Json.JsonValueKind.Array) return result;
            foreach (var entry in list.EnumerateArray())
                if (entry.ValueKind == System.Text.Json.JsonValueKind.Object && entry.TryGetProperty("name", out var n) && n.GetString() is { } key
                    && entry.TryGetProperty("value", out var v) && value(v) is { } x)
                    result[key] = x;
            return result;
        }
        static object? Int(System.Text.Json.JsonElement v) => v.ValueKind == System.Text.Json.JsonValueKind.Number && v.TryGetInt32(out int i) ? i : null;
        var props2 = new TapeModifierProps
        {
            Ints = Group<object>("ints", Int).ToDictionary(kv => kv.Key, kv => (int)kv.Value),
            Bools = Group<object>("bools", v => v.ValueKind is System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False ? v.GetBoolean() : null)
                .ToDictionary(kv => kv.Key, kv => (bool)kv.Value),
            Strings = Group("strings", v => v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() : null),
            IntArrays = Group<IReadOnlyList<int>>("int_arrays", v => v.ValueKind == System.Text.Json.JsonValueKind.Array
                ? v.EnumerateArray().Where(e => e.ValueKind == System.Text.Json.JsonValueKind.Number).Select(e => e.GetInt32()).ToList() : null),
            ModelIds = Group("model_ids", v => v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() : null),
            Omitted = new[] { "cards", "card_arrays" }
                .Where(g => props.TryGetProperty(g, out var l) && l.ValueKind == System.Text.Json.JsonValueKind.Array)
                .SelectMany(g => props.GetProperty(g).EnumerateArray())
                .Select(e => e.ValueKind == System.Text.Json.JsonValueKind.Object && e.TryGetProperty("name", out var n) ? n.GetString() : null)
                .OfType<string>().ToList(),
        };
        return props2.IsEmpty ? null : props2;
    }

    /// <summary>Short text for logs, e.g. <c>CharacterModel = CHARACTER.REGENT</c>.</summary>
    public string Describe() => string.Join(", ",
        Ints.Select(kv => $"{kv.Key} = {kv.Value}")
            .Concat(Bools.Select(kv => $"{kv.Key} = {kv.Value}"))
            .Concat(Strings.Select(kv => $"{kv.Key} = \"{kv.Value}\""))
            .Concat(IntArrays.Select(kv => $"{kv.Key} = [{string.Join(", ", kv.Value)}]"))
            .Concat(ModelIds.Select(kv => $"{kv.Key} = {kv.Value}")));

    public static TapeModifierProps Read(CborMap m) => new()
    {
        Ints = Group(m.Get(1), v => v is long l ? (int)l : (int?)null),
        Bools = Group(m.Get(2), v => v as bool?),
        Strings = Group(m.Get(3), v => v as string),
        IntArrays = Group<IReadOnlyList<int>>(m.Get(4), v => v is List<object?> list ? list.OfType<long>().Select(l => (int)l).ToList() : null),
        ModelIds = Group(m.Get(5), v => v as string),
        Omitted = m.Strings(6),
    };

    private static Dictionary<string, T> Group<T>(object? raw, Func<object?, T?> value) where T : class
    {
        var result = new Dictionary<string, T>(StringComparer.Ordinal);
        if (raw is Dictionary<object, object?> d)
            foreach (var (k, v) in d)
                if (k is string name && value(v) is { } x) result[name] = x;
        return result;
    }

    private static Dictionary<string, T> Group<T>(object? raw, Func<object?, T?> value) where T : struct
    {
        var result = new Dictionary<string, T>(StringComparer.Ordinal);
        if (raw is Dictionary<object, object?> d)
            foreach (var (k, v) in d)
                if (k is string name && value(v) is { } x) result[name] = x;
        return result;
    }
}
