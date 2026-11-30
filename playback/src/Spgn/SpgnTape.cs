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
        if (bytes.Length < 19 || Encoding.ASCII.GetString(bytes, 0, 4) != "SPGN")
            throw new FormatException("Not an .spgn file (missing SPGN magic).");
        byte major = bytes[4];
        byte minor = bytes[5];
        if (major != 0)
            throw new FormatException($"Unsupported .spgn format {major}.{minor}; this reader handles 0.x.");

        int pos = 6;
        int headerLength = checked((int)BitConverter.ToUInt32(bytes, pos));
        pos += 4;
        var headerReader = new CborReader(bytes, pos);
        if (headerReader.Read() is not Dictionary<object, object?> headerMap)
            throw new FormatException("Tape header is not a CBOR map.");
        pos += headerLength;

        char profile = (char)bytes[pos++];
        if (profile != 'V')
            throw new FormatException($"Unsupported body profile '{profile}'; only 'V' (CBOR) is supported.");
        int bodyLength = checked((int)BitConverter.ToUInt32(bytes, pos));
        pos += 4;
        int bodyEnd = pos + bodyLength;
        if (bodyEnd + 4 > bytes.Length)
            throw new FormatException("Tape body runs past the end of the file.");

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

        return new SpgnTape(header, records, crcValid, major, minor);
    }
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
        RunParams = new RunParams(raw.Map(5) ?? new CborMap(new Dictionary<object, object?>()));
        var recorder = raw.List(6);
        RecorderName = recorder?.ElementAtOrDefault(0) as string;
        RecorderVersion = recorder?.ElementAtOrDefault(1) as string;
        Producer = TapeProducers.FromName(RecorderName);
        bool ours = Producer == TapeProducer.Ours;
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
    public static readonly IReadOnlyList<string> OurNames = new[] { "spgn-recorder", "cairn-recorder" };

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
    public RunParams(CborMap raw)
    {
        Characters = raw.Strings(1);
        Ascension = raw.Int(2) ?? 0;
        GameMode = raw.Int(3) ?? 0;
        Modifiers = raw.Strings(4);
        Daily = raw.Bool(5) ?? false;
        PlayerCount = raw.Int(6) ?? 1;
    }

    /// <summary>Character model IDs such as <c>CHARACTER.DEFECT</c>.</summary>
    public IReadOnlyList<string> Characters { get; }
    public int Ascension { get; }
    /// <summary>The game's <c>GameMode</c> enum value as recorded.</summary>
    public int GameMode { get; }
    /// <summary>Modifier model IDs such as <c>MODIFIER.SEALED_DECK</c>.</summary>
    public IReadOnlyList<string> Modifiers { get; }
    public bool Daily { get; }
    public int PlayerCount { get; }
}
