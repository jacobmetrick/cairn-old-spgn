using Spgn;
using SpgnWriter;
using Xunit;

/// <summary>
/// In-progress tapes (Cairn Recorder extension): result 3, every record so far, and integrity key 8 = the anchor of
/// the last room-entry boundary, where the game would resume the run.
/// </summary>
public class InProgressTests
{
    private const ulong Me = 76561190000000001;
    private static readonly Dictionary<int, long> Rng = new() { { 0, 1 } };
    private static readonly Dictionary<ulong, IReadOnlyDictionary<int, long>> Players = new() { { Me, Rng } };

    private static CMap Enter(long anchor, int floor, string room) =>
        TapeRecords.Boundary(anchor, BoundaryType.RoomEnter, Rng, Players, floor, 0, room);

    private static CMap Play(long anchor) => TapeRecords.Action(anchor, 5, Me, new byte[] { 1 }, "NetPlayCardAction");

    private static JournalReader.Result Journal(params CMap[] records) =>
        JournalReader.Read(records.SelectMany(r => CborEncoder.Encode(r)).ToArray());

    private static CMap Preamble() => TapeRecords.Preamble(new PreambleInfo { Seed = "INPROG" });

    [Fact]
    public void SnapshotKeepsEveryRecordAndMarksTheLastRoomEntry()
    {
        var journal = Journal(
            Preamble(),
            TapeRecords.Boundary(1, BoundaryType.RunStart, Rng, Players, 0, 0, ""),
            Enter(2, 1, "CombatRoom"),
            Play(3),
            TapeRecords.Boundary(4, BoundaryType.RoomExit, Rng, Players, 1, 0, ""),
            Enter(5, 2, "CombatRoom"),
            Play(6),
            Play(7));
        var (bytes, tape) = TapeBuilder.InProgressFromJournal(journal, incomplete: false);

        Assert.True(SpgnTape.Parse(bytes).CrcValid);
        Assert.Equal(TapeResult.InProgress, tape.Header.Result);
        Assert.Equal(5, tape.Header.ResumeAnchor);
        Assert.Equal((2, 0), (tape.Header.ClaimedFloor!.Value, tape.Header.ClaimedAct!.Value));
        Assert.False(tape.Header.Incomplete);
        Assert.Equal(journal.Records.Count, tape.Records.Count);

        // A replayer stops at the resume point: the two plays after it would be undone by resuming.
        var steps = ReplayScript.Build(tape).Steps;
        Assert.All(steps.Where(s => s.Record.Anchor > 5), s => Assert.Equal(StepRole.Discarded, s.Role));
        Assert.Equal(1, ReplayScript.Build(tape).DecisionCount);
    }

    [Fact]
    public void AfterAResumeTheEchoedRoomEntryIsTheResumePoint()
    {
        var journal = Journal(
            Preamble(),
            Enter(1, 1, "EventRoom"),
            Play(2), // undone by the save and quit
            TapeRecords.Session(3, 1, Rng, Players),
            TapeRecords.Boundary(4, BoundaryType.RunStart, Rng, Players, 1, 0, "EventRoom"),
            Enter(5, 1, "EventRoom"),
            Play(6));
        var (_, tape) = TapeBuilder.InProgressFromJournal(journal, incomplete: false);
        Assert.Equal(5, tape.Header.ResumeAnchor);
        Assert.Equal(2, tape.Header.Sessions);
        var roles = ReplayScript.Build(tape).Steps.ToDictionary(s => s.Record.Anchor, s => s.Role);
        Assert.Equal(StepRole.Discarded, roles[2]);
        Assert.Equal(StepRole.ResumeEcho, roles[5]);
        Assert.Equal(StepRole.Discarded, roles[6]);
    }

    [Fact]
    public void AHalfWrittenLastRecordIsLeftOutWithoutMarkingTheTapeIncomplete()
    {
        byte[] whole = new[] { Preamble(), Enter(1, 1, "EventRoom"), Play(2) }.SelectMany(r => CborEncoder.Encode(r)).ToArray();
        var journal = JournalReader.Read(whole[..^2]); // the writer was still appending the last record
        var (_, tape) = TapeBuilder.InProgressFromJournal(journal, incomplete: false);
        Assert.Equal(2, tape.Records.Count);
        Assert.False(tape.Header.Incomplete);
        Assert.True(TapeBuilder.InProgressFromJournal(journal, incomplete: true).Tape.Header.Incomplete);
    }

    [Fact]
    public void FinalTapesAndRunsWithoutARoomEntryHaveNoResumeAnchor()
    {
        var early = TapeBuilder.InProgressFromJournal(Journal(Preamble(), Play(1)), incomplete: false).Tape;
        Assert.Null(early.Header.ResumeAnchor);
        Assert.False(early.Header.Raw.Map(9)!.Has(8));
        // Without an anchor the replay script discards nothing.
        Assert.Equal(1, ReplayScript.Build(early).DecisionCount);

        var final = TapeBuilder.FromJournal(Journal(Preamble(), Enter(1, 1, "EventRoom"), Play(2)),
            _ => new FinalizeInfo { Result = TapeResult.Abandoned }).Tape;
        Assert.False(final.Header.Raw.Map(9)!.Has(8));
        Assert.Equal(1, ReplayScript.Build(final).DecisionCount);
    }

    /// <summary>
    /// Real journals of unfinished runs in tapes/ (and the records of every real tape, as if its run had not ended)
    /// make valid in-progress tapes whose resume anchor is the last room entry. Skips when there are none.
    /// </summary>
    [Fact]
    public void RealJournalsAndTapesMakeValidSnapshots()
    {
        var journals = TestTapes.Journals().Select(p => (Path.GetFileName(p), JournalReader.Read(p)))
            .Concat(TestTapes.All().Select(p => (Path.GetFileName(p),
                JournalReader.Read(SpgnTape.Load(p).Records.SelectMany(r => CborEncoder.Encode(r.Raw.Raw)).ToArray()))));
        foreach (var (name, journal) in journals)
        {
            var (bytes, tape) = TapeBuilder.InProgressFromJournal(journal, incomplete: false);
            Assert.True(SpgnTape.Parse(bytes).CrcValid, name);
            Assert.Equal((int)TapeResult.InProgress, tape.Header.ResultValue);
            // The header takes key 6 from the source's preamble. A Spirebird tape's records keep Spirebird's name, and the
            // reader reads result 3 and the resume anchor only on this recorder's tapes (spgn-spec core 9.3).
            if (tape.Header.Producer != TapeProducer.Ours) continue;
            Assert.Equal(TapeResult.InProgress, tape.Header.Result);
            var lastEnter = tape.Records.OfType<BoundaryRecord>().Last(b => b.Type == BoundaryType.RoomEnter);
            Assert.Equal(lastEnter.Anchor, tape.Header.ResumeAnchor);
            Assert.Equal(lastEnter.TotalFloor, tape.Header.ClaimedFloor);
            var script = ReplayScript.Build(tape);
            Assert.All(script.Steps.Where(s => s.Record.Index > lastEnter.Index), s => Assert.Equal(StepRole.Discarded, s.Role));
        }
    }

    [Fact]
    public void FileNameFollowsTheJournal()
    {
        Assert.Equal("ABC123_IRONCLAD_Standard_0_v0_114_0_inprogress.spgn",
            TapeBuilder.InProgressFileName(Path.Combine("journals", "ABC123_IRONCLAD_Standard_0_v0_114_0.journal")));
    }
}
