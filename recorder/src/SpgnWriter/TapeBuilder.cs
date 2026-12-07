using System.Text;
using Spgn;

namespace SpgnWriter;

/// <summary>How a run ended, plus integrity facts, known only when the tape is finalized.</summary>
public sealed class FinalizeInfo
{
    public TapeResult Result { get; init; } = TapeResult.Abandoned;
    public int Floor { get; init; }
    public int Score { get; init; }
    public int Act { get; init; }
    public int Sessions { get; init; } = 1;
    /// <summary>
    /// Resumes that went back in time: a session record whose run RNG counters are below the highest counters
    /// recorded at earlier boundaries (see <see cref="JournalSummary.Rollbacks"/>).
    /// </summary>
    public int Rollbacks { get; init; }
    /// <summary>Player decisions undone by a save and reload (see <see cref="JournalSummary.DiscardedDecisions"/>).</summary>
    public int DiscardedDecisions { get; init; }
    public int Faults { get; init; }
    public bool Incomplete { get; init; }
    public bool? Autoslay { get; init; }
    /// <summary>In-progress tapes only (integrity key 8): the anchor of the room entry the game would resume from.</summary>
    public long? ResumeAnchor { get; init; }
    /// <summary>
    /// E14, header key 132: console use over the whole tape. <see cref="TapeBuilder.FromJournal"/> counts it from the
    /// journal when left null.
    /// </summary>
    public ConsoleTally? Console { get; init; }
}

/// <summary>Assembles a finished tape (format 0.2 container) from a preamble and journal records.</summary>
public static class TapeBuilder
{
    public const byte FormatMajor = 0;
    public const byte FormatMinor = 2;

    /// <summary>The header map. Keys follow the format description; see docs/FORMAT.md.</summary>
    public static CMap Header(PreambleInfo p, FinalizeInfo f)
    {
        var integrity = new CMap
        {
            { 1, f.Sessions },
            { 2, f.Rollbacks },
            { 3, f.DiscardedDecisions },
            { 4, p.Multiplayer || p.RunParams.PlayerCount > 1 },
            { 5, f.Faults },
            { 6, f.Incomplete },
            { 7, p.UnauditedVersion },
        };
        integrity.AddIf(8, f.ResumeAnchor);
        var map = new CMap
        {
            { 1, p.Seed },
            { 2, p.GameVersion },
            { 3, p.Mods.Select(m => new object[] { m.Id, m.Version }).ToList() },
            { 4, 0 },
            { 5, p.RunParams.ToCbor() },
            { 6, new object[] { p.RecorderName, p.RecorderVersion } },
            { 7, new CMap { { 1, (int)f.Result }, { 2, f.Floor }, { 3, f.Score }, { 4, f.Act } } },
            { 9, integrity },
            { 100, p.ModelIdHash },
            { 101, p.GitCommit },
            { 102, 0 },
            { 103, "net:" + p.GameVersion },
        };
        if (p.LockedEpochs.Count > 0) map.Add(104, p.LockedEpochs);
        if (p.UnseenEncounters.Count > 0) map.Add(105, p.UnseenEncounters);
        if (p.FirstRunProfile) map.Add(106, true);
        map.AddIf(107, f.Autoslay);
        // Key 120, an extension: each player's own unlocks, keyed by net ID (preamble key 20).
        if (p.PlayerUnlocks.Count > 0) map.Add(120, PlayerUnlockInfo.MapToCbor(p.PlayerUnlocks));
        // Key 121, an extension: the replayed tape this one branched from (preamble key 21).
        if (p.BranchedFrom != null) map.Add(121, p.BranchedFrom.ToCbor());
        // Key 132, an extension (E14): console use, written by recorders that write preamble key 32 or saw a command.
        if (f.Console != null) map.Add(132, f.Console.ToCbor());
        // Key 122, an extension (E20): the platform and the build's main_assembly_hash (preamble key 36). For
        // information only: the same game version (key 2) on another platform has another hash.
        if (p.Build != null) map.Add(122, p.Build.ToCbor());
        // No copies of preamble keys 30 and 31 (spgn-spec E13): header key 3 already lists the mods, and 0.4.1 and
        // earlier wrote copies as keys 130 and 131 that no reader used.
        return map;
    }

    /// <summary>
    /// Builds the container: magic, version, u32 header length, CBOR header, body profile 'V', u32 body length,
    /// body (a CBOR array of the records), and a trailing CRC-32C of every preceding byte. Integers are little-endian.
    /// </summary>
    public static byte[] Build(CMap header, IReadOnlyList<byte[]> records)
    {
        byte[] headerBytes = CborEncoder.Encode(header);
        var body = new CborEncoder();
        body.WriteArrayHead(records.Count);
        foreach (byte[] record in records) body.WriteRaw(record);
        byte[] bodyBytes = body.ToArray();

        using var output = new MemoryStream(headerBytes.Length + bodyBytes.Length + 32);
        output.Write(Encoding.ASCII.GetBytes("SPGN"));
        output.WriteByte(FormatMajor);
        output.WriteByte(FormatMinor);
        output.Write(BitConverter.GetBytes((uint)headerBytes.Length));
        output.Write(headerBytes);
        output.WriteByte((byte)'V');
        output.Write(BitConverter.GetBytes((uint)bodyBytes.Length));
        output.Write(bodyBytes);
        uint crc = Crc32C.Compute(output.GetBuffer().AsSpan(0, (int)output.Length));
        output.Write(BitConverter.GetBytes(crc));
        return output.ToArray();
    }

    /// <summary>Tape file name: <c>SEED_yyyyMMddTHHmmssZ_result.spgn</c>.</summary>
    public static string FileName(string seed, DateTime utc, TapeResult result)
    {
        string safeSeed = new string((seed.Length > 0 ? seed : "NOSEED").Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray());
        return $"{safeSeed}_{utc:yyyyMMdd'T'HHmmss'Z'}_{result.ToString().ToLowerInvariant()}.spgn";
    }

    /// <summary>
    /// In-progress tape file name: the journal's file name with <c>_inprogress.spgn</c> in place of <c>.journal</c>,
    /// for example <c>SEED_CHARACTER_Standard_0_v0_114_0_inprogress.spgn</c>. It stays the same for the whole run.
    /// </summary>
    public static string InProgressFileName(string journalPath) =>
        Path.GetFileNameWithoutExtension(journalPath) + "_inprogress.spgn";

    /// <summary>
    /// Builds a snapshot of a run that has not ended: every record so far, result <see cref="TapeResult.InProgress"/>,
    /// and the resume anchor (integrity key 8) at the last room-entry boundary, the game's save point. Floor and act
    /// are those of that room entry. A half-written last record (the journal is still being written) is left out
    /// without marking the tape incomplete.
    /// </summary>
    public static (byte[] Bytes, SpgnTape Tape) InProgressFromJournal(JournalReader.Result journal, bool incomplete) =>
        FromJournal(journal, summary => new FinalizeInfo
        {
            Result = TapeResult.InProgress,
            Floor = summary.ResumeFloor ?? summary.LastFloor,
            Act = summary.ResumeAct ?? summary.LastAct,
            Sessions = summary.Sessions,
            Rollbacks = summary.Rollbacks,
            DiscardedDecisions = summary.DiscardedDecisions,
            Faults = summary.Faults,
            Incomplete = incomplete || summary.Faults > 0,
            ResumeAnchor = summary.ResumeAnchor,
        });

    /// <summary>
    /// Turns a journal into a tape. The journal's first record must be the preamble; finalize info that the
    /// journal itself can tell (sessions, last floor and act, faults) fills in values the caller leaves unset.
    /// The result is parsed back with <see cref="SpgnTape.Parse"/> before it is returned.
    /// </summary>
    public static (byte[] Bytes, SpgnTape Tape) FromJournal(JournalReader.Result journal, Func<JournalSummary, FinalizeInfo> finalize)
    {
        if (journal.Maps.Count == 0 || journal.Maps[0].Int(0) != (int)RecordKind.Preamble)
            throw new InvalidDataException("Journal does not start with a preamble record.");
        var preamble = TapeRecords.ReadPreamble(journal.Maps[0]);
        var summary = JournalSummary.Of(journal);
        var info = finalize(summary);
        var header = Header(preamble, info);
        if (info.Console == null && summary.Console != null) header.Add(132, summary.Console.ToCbor());
        byte[] bytes = Build(header, journal.Records);
        var tape = SpgnTape.Parse(bytes);
        if (!tape.CrcValid) throw new InvalidDataException("Self-check failed: CRC mismatch on the built tape.");
        if (tape.Records.Count != journal.Records.Count)
            throw new InvalidDataException($"Self-check failed: wrote {journal.Records.Count} records, read back {tape.Records.Count}.");
        return (bytes, tape);
    }
}

/// <summary>Facts read from a journal's records, used to finalize journals whose run never ended cleanly.</summary>
public sealed class JournalSummary
{
    public required PreambleInfo Preamble { get; init; }
    public int Sessions { get; init; }
    public int Faults { get; init; }
    public int LastFloor { get; init; }
    public int LastAct { get; init; }
    public bool HasRunEnd { get; init; }
    public int DroppedTailBytes { get; init; }

    /// <summary>The anchor of the last room-entry boundary: where the game would resume the run.</summary>
    public long? ResumeAnchor { get; init; }
    public int? ResumeFloor { get; init; }
    public int? ResumeAct { get; init; }

    /// <summary>
    /// Resumes that went back in time, counted the way Spirebird tapes count them: keep the highest run RNG counter
    /// seen per stream at boundaries; a session record with any counter below that is a rollback. The game reloads a
    /// saved run from the room's entry save, so this happens when a save and quit came after RNG was used in the room.
    /// </summary>
    public int Rollbacks { get; init; }

    /// <summary>
    /// Player decisions (inputs and choices) recorded in a room that was then left by save and quit, so the reload
    /// undid them. Counted with the replayer's own rules (<see cref="ReplayScript"/>: records between the last
    /// room-entry boundary and a session record).
    /// </summary>
    public int DiscardedDecisions { get; init; }

    /// <summary>
    /// E14: console use counted from the journal. Null when the preamble has no key 32 and no command was recorded
    /// (a journal from a recorder before console recording).
    /// </summary>
    public ConsoleTally? Console { get; init; }

    public static JournalSummary Of(JournalReader.Result journal)
    {
        int sessions = 1, faults = 0, floor = 0, act = 0, rollbacks = 0;
        bool runEnd = false;
        long? resumeAnchor = null;
        int? resumeFloor = null, resumeAct = null;
        var highest = new Dictionary<int, long>();
        var preamble = TapeRecords.ReadPreamble(journal.Maps[0]);
        int consoleCommands = 0, runChanging = 0;
        bool debugFlag = preamble.Console?.UsedDebugCommand == true;
        foreach (var map in journal.Maps)
        {
            switch ((RecordKind?)map.Int(0))
            {
                case RecordKind.ConsoleCommand:
                    consoleCommands++;
                    if (map.Bool(6) == true) runChanging++;
                    if (map.Bool(7) == true) debugFlag = true;
                    break;
                case RecordKind.Session:
                    if (map.Map(32)?.Bool(2) == true) debugFlag = true;
                    sessions++;
                    var resumed = map.LongMap(3);
                    if (resumed.Any(kv => highest.TryGetValue(kv.Key, out long max) && kv.Value < max)) rollbacks++;
                    // Counting restarts from the reloaded state.
                    foreach (var (k, v) in resumed) highest[k] = v;
                    break;
                case RecordKind.Fault: faults++; break;
                case RecordKind.Boundary:
                    floor = map.Int(5) ?? floor;
                    act = map.Int(6) ?? act;
                    if (map.Int(2) == (int)BoundaryType.RunEnd) runEnd = true;
                    if (map.Int(2) == (int)BoundaryType.RoomEnter)
                        (resumeAnchor, resumeFloor, resumeAct) = (map.Long(1), map.Int(5), map.Int(6));
                    foreach (var (k, v) in map.LongMap(3))
                        if (!highest.TryGetValue(k, out long max) || v > max) highest[k] = v;
                    break;
            }
        }
        return new JournalSummary
        {
            Preamble = preamble,
            Console = preamble.Console == null && consoleCommands == 0 ? null : new ConsoleTally
            {
                FullConsole = preamble.Console?.FullConsole,
                DebugFlag = debugFlag,
                Commands = consoleCommands,
                RunChanging = runChanging,
            },
            Sessions = sessions,
            Faults = faults,
            LastFloor = floor,
            LastAct = act,
            HasRunEnd = runEnd,
            DroppedTailBytes = journal.DroppedTailBytes,
            ResumeAnchor = resumeAnchor,
            ResumeFloor = resumeFloor,
            ResumeAct = resumeAct,
            Rollbacks = rollbacks,
            DiscardedDecisions = CountDiscardedDecisions(journal),
        };
    }

    private static int CountDiscardedDecisions(JournalReader.Result journal)
    {
        if (!journal.Maps.Any(m => m.Int(0) == (int)RecordKind.Session)) return 0;
        // Parse the records the way a reader will, with a placeholder header, and let the replay script classify them.
        var tape = SpgnTape.Parse(TapeBuilder.Build(new CMap { { 1, "" } }, journal.Records));
        var steps = ReplayScript.Build(tape).Steps;
        return steps.Count(s => s.Role == StepRole.Discarded && ReplayScript.Classify(s.Record) is StepRole.Input or StepRole.Choice);
    }
}
