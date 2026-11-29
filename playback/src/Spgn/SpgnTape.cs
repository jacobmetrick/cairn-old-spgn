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

        var records = new List<TapeRecord>((int)Math.Min(count, 1_000_000));
        for (int i = 0; i < count && reader.Position < bodyEnd; i++)
        {
            int offset = reader.Position;
            if (reader.Read() is not Dictionary<object, object?> map)
                throw new FormatException($"Record {i} at offset {offset} is not a CBOR map.");
            records.Add(TapeRecord.Create(i, offset, new CborMap(map)));
        }

        return new SpgnTape(new TapeHeader(new CborMap(headerMap)), records, crcValid, major, minor);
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
        var claims = raw.Map(7);
        Result = (TapeResult?)claims?.Int(1);
        ClaimedFloor = claims?.Int(2);
        ClaimedScore = claims?.Int(3);
        ClaimedAct = claims?.Int(4);
        var integrity = raw.Map(9);
        Sessions = integrity?.Int(1) ?? 1;
        Rollbacks = integrity?.Int(2) ?? 0;
        Multiplayer = integrity?.Bool(4) ?? false;
        Faults = integrity?.Int(5) ?? 0;
        Incomplete = integrity?.Bool(6) ?? false;
        ResumeAnchor = integrity?.Long(8);
        ModelIdHash = (uint)(raw.Long(100) ?? 0);
        GitCommit = raw.String(101) ?? "";
        LockedEpochs = raw.Strings(104);
        UnseenEncounters = raw.Strings(105);
    }

    public CborMap Raw { get; }
    public string Seed { get; }
    public string GameVersion { get; }
    public IReadOnlyList<TapeMod> Mods { get; }
    public RunParams RunParams { get; }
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
    public IReadOnlyList<string> LockedEpochs { get; }
    public IReadOnlyList<string> UnseenEncounters { get; }
}

public readonly record struct TapeMod(string Id, string Version);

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
