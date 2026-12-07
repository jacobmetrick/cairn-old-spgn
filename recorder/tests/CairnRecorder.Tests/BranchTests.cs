using Spgn;
using SpgnWriter;
using Xunit;

/// <summary>
/// A replay's hand-off (Cairn Recorder extension): the handed-over run's journal starts with the replayed tape's
/// records up to the hand-off, the preamble carries key 21 and the header key 121, and recording goes on from there.
/// </summary>
public class BranchTests
{
    private const ulong Me = 76561190000000001;
    private static readonly Dictionary<int, long> Rng = new() { { 0, 1 } };
    private static readonly Dictionary<ulong, IReadOnlyDictionary<int, long>> Players = new() { { Me, Rng } };

    private static CMap Enter(long anchor, int floor) =>
        TapeRecords.Boundary(anchor, BoundaryType.RoomEnter, Rng, Players, floor, 0, "CombatRoom");

    private static CMap Exit(long anchor, int floor) =>
        TapeRecords.Boundary(anchor, BoundaryType.RoomExit, Rng, Players, floor, 0, "");

    private static CMap Play(long anchor) => TapeRecords.Action(anchor, 5, Me, new byte[] { (byte)anchor }, "NetPlayCardAction");

    private static CMap Preamble(string seed = "BRANCH") => TapeRecords.Preamble(new PreambleInfo
    {
        Seed = seed,
        StartUnix = 1_700_000_000,
        PlayerUnlocks = new() { { Me, new PlayerUnlockInfo { UnlockedEpochs = new() { "EPOCH_A" }, NumberOfRuns = 3 } } },
    });

    private static readonly PreambleInfo Fallback = new() { Seed = "FALLBACK" };

    private static JournalReader.Result Journal(IEnumerable<byte[]> records) => JournalReader.Read(records.SelectMany(r => r).ToArray());

    private static JournalReader.Result Journal(params CMap[] records) => Journal(records.Select(r => CborEncoder.Encode(r)));

    private static byte[] FinalTape(params CMap[] records) =>
        TapeBuilder.FromJournal(Journal(records), _ => new FinalizeInfo { Result = TapeResult.Defeat }).Bytes;

    /// <summary>A run of two rooms; the hand-off comes after the first play in room 2 (record #7).</summary>
    private static readonly CMap[] Run =
    {
        Preamble(),
        TapeRecords.NetIdTable(1, "# table"),
        TapeRecords.Boundary(2, BoundaryType.RunStart, Rng, Players, 0, 0, ""),
        Enter(3, 1),
        Play(4),
        Exit(5, 1),
        Enter(6, 2),
        Play(7),
        Play(8),
        TapeRecords.Boundary(9, BoundaryType.RunEnd, Rng, Players, 2, 0, ""),
    };

    [Fact]
    public void TheBranchStartsWithThePerformedRecordsAndGoesOn()
    {
        byte[] source = FinalTape(Run);
        byte[] untouched = source.ToArray();
        var sourceTape = SpgnTape.Parse(source);

        var prefix = TapeBranch.FromTape(source, "BRANCH_20261201T000000Z_defeat.spgn", 7, "the player took over", 1_800_000_000, Fallback);

        Assert.Equal(untouched, source);
        Assert.Equal(8, prefix.Records.Count);
        Assert.True(prefix.HasSourcePreamble);
        Assert.False(prefix.SourceIncomplete);
        Assert.Equal(0, prefix.DroppedTail);
        Assert.Equal(7, prefix.LastAnchor);
        // Every record but the preamble is copied byte for byte.
        var copied = Journal(prefix.Records);
        for (int i = 1; i < prefix.Records.Count; i++)
            Assert.Equal(CborEncoder.Encode(sourceTape.Records[i].Raw.Raw), copied.Records[i]);

        // The player's own play follows, with anchors after the prefix, as the recording session writes it.
        long next = prefix.LastAnchor;
        var journal = Journal(prefix.Records.Concat(new[] { Play(++next), Exit(++next, 2), Enter(++next, 3) }.Select(r => CborEncoder.Encode(r))));
        var (bytes, tape) = TapeBuilder.InProgressFromJournal(journal, prefix.SourceIncomplete);

        Assert.True(SpgnTape.Parse(bytes).CrcValid);
        Assert.Equal(11, tape.Records.Count);
        Assert.Equal(10, tape.Header.ResumeAnchor);
        Assert.Equal("BRANCH", tape.Header.Seed);
        // The original run's start and unlocks are kept.
        Assert.Equal(3, tape.Header.PlayerUnlocks[Me].NumberOfRuns);
        var branch = BranchInfo.FromCbor(tape.Header.Raw.Map(121))!;
        Assert.Equal("BRANCH_20261201T000000Z_defeat.spgn", branch.SourceName);
        Assert.Equal(BitConverter.ToUInt32(source, source.Length - 4), branch.SourceCrc);
        Assert.Equal(7, branch.LastCopiedIndex);
        Assert.Equal(7, branch.LastPerformedIndex);
        Assert.Equal("the player took over", branch.Reason);
        Assert.Equal(1_800_000_000, branch.BranchedUnix);
        Assert.Equal(1_700_000_000, TapeRecords.ReadPreamble(tape.Records[0].Raw).StartUnix);
        // A replayer sees one run: nothing is discarded before the resume point.
        Assert.DoesNotContain(ReplayScript.Build(tape).Steps, s => s.Role == StepRole.Discarded);
        Assert.Equal(3, ReplayScript.Build(tape).DecisionCount);
    }

    [Fact]
    public void AnInProgressTapesUndoneTailIsLeftOut()
    {
        // In-progress tape: the run would resume at the room entry (anchor 6); the two plays after it are undone.
        var (source, _) = TapeBuilder.InProgressFromJournal(Journal(Run[..9]), incomplete: false);
        // At the end of the tape the replayer reports its last record as performed.
        var prefix = TapeBranch.FromTape(source, "x_inprogress.spgn", 8, "the in-progress tape ended at its resume point", 0, Fallback);

        Assert.Equal(7, prefix.Records.Count);
        Assert.Equal(2, prefix.DroppedTail);
        Assert.Equal(6, prefix.Branch.LastCopiedIndex);
        Assert.Equal(8, prefix.Branch.LastPerformedIndex);
        Assert.Equal(6, prefix.LastAnchor);
        Assert.Equal(RecordKind.Boundary, SpgnTape.Parse(TapeBuilder.Build(new CMap { { 1, "" } }, prefix.Records)).Records[^1].Kind);
    }

    [Fact]
    public void AnchorsContinueFromTheLastSession()
    {
        // Anchors restart at a session record; the next record follows the highest anchor since it.
        byte[] source = FinalTape(
            Preamble(),
            Enter(1, 1),
            Play(2),
            Play(30),
            TapeRecords.Session(1, 1, Rng, Players),
            TapeRecords.Boundary(2, BoundaryType.RunStart, Rng, Players, 1, 0, "CombatRoom"),
            Enter(3, 1),
            Play(4));
        var prefix = TapeBranch.FromTape(source, "s.spgn", 7, "the player took over", 0, Fallback);
        Assert.Equal(8, prefix.Records.Count);
        Assert.Equal(4, prefix.LastAnchor);
    }

    [Fact]
    public void APurchaseSummaryWithoutItsBuyIsLeftOut()
    {
        // As in the game (Take over in a shop): the replay stepped past the summary of the next purchase (#5, Info)
        // and stopped before its ShopBuy (#6, the Input that buys), so the game never made that purchase.
        byte[] source = FinalTape(
            Preamble(),
            Enter(1, 4),
            TapeRecords.Aux(2, AuxRecord.ShopPurchase, Me, "CARD.A", "card", gold: 50),
            TapeRecords.ShopBuy(3, ShopEntryKind.CharacterCard, 1, "CARD.A", 50, false, null, Me),
            TapeRecords.Aux(4, AuxRecord.ShopPurchase, Me, "CARD.B", "card", gold: 52),
            TapeRecords.ShopBuy(5, ShopEntryKind.CharacterCard, 2, "CARD.B", 52, false, null, Me));
        var prefix = TapeBranch.FromTape(source, "shop.spgn", 4, "the player took over", 0, Fallback);
        Assert.Equal(4, prefix.Records.Count);
        Assert.Equal(3, prefix.Branch.LastCopiedIndex);
        Assert.Equal(4, prefix.Branch.LastPerformedIndex);
        Assert.Equal(1, prefix.DroppedTail);
        Assert.Equal(3, prefix.LastAnchor);
        // A completed purchase (summary and ShopBuy both performed) is kept whole.
        Assert.Equal(4, TapeBranch.FromTape(source, "shop.spgn", 3, "r", 0, Fallback).Records.Count);
    }

    [Fact]
    public void ATapeWithoutAPreambleGetsTheFallback()
    {
        byte[] source = TapeBuilder.Build(new CMap { { 1, "NOPRE" } }, Run[1..5].Select(r => CborEncoder.Encode(r)).ToList());
        var prefix = TapeBranch.FromTape(source, "spirebird.spgn", 3, "the player took over", 0, Fallback);
        Assert.False(prefix.HasSourcePreamble);
        Assert.Equal(5, prefix.Records.Count);
        var preamble = TapeRecords.ReadPreamble(Journal(prefix.Records).Maps[0]);
        Assert.Equal("FALLBACK", preamble.Seed);
        Assert.Equal("spirebird.spgn", preamble.BranchedFrom!.SourceName);
        Assert.Equal(4, prefix.LastAnchor);
    }

    [Fact]
    public void ABranchOfABranchNamesTheLatestSource()
    {
        var first = TapeBranch.FromTape(FinalTape(Run), "first.spgn", 7, "the player took over", 1, Fallback);
        byte[] firstTape = TapeBuilder.FromJournal(Journal(first.Records), _ => new FinalizeInfo()).Bytes;
        var second = TapeBranch.FromTape(firstTape, "second.spgn", 4, "the player took over", 2, Fallback);
        var map = Journal(second.Records).Maps[0];
        Assert.Equal("second.spgn", TapeRecords.ReadPreamble(map).BranchedFrom!.SourceName);
        Assert.Single(map.Raw.Keys, k => k is long key && key == 21);
    }

    [Fact]
    public void ANonTapeSourceStartsEmptyAndIncomplete()
    {
        var prefix = TapeBranch.Empty("run.jsonl", 41, "the player took over", 5, Fallback);
        Assert.Single(prefix.Records);
        Assert.True(prefix.SourceIncomplete);
        Assert.Equal(0, prefix.LastAnchor);
        Assert.Equal(41, TapeRecords.ReadPreamble(Journal(prefix.Records).Maps[0]).BranchedFrom!.LastPerformedIndex);
    }

    [Fact]
    public void AnIncompleteSourceMakesAnIncompleteBranch()
    {
        byte[] source = TapeBuilder.FromJournal(Journal(Run), _ => new FinalizeInfo { Incomplete = true }).Bytes;
        Assert.True(TapeBranch.FromTape(source, "i.spgn", 4, "r", 0, Fallback).SourceIncomplete);
    }

    /// <summary>Every real tape in tapes/ branches at several points into a tape that parses. Skips when there are none.</summary>
    [Fact]
    public void RealTapesBranchIntoValidTapes()
    {
        foreach (string path in TestTapes.All())
        {
            byte[] source = File.ReadAllBytes(path);
            int count = SpgnTape.Parse(source).Records.Count;
            foreach (int last in new[] { 0, count / 3, count / 2, count - 1 })
            {
                var prefix = TapeBranch.FromTape(source, Path.GetFileName(path), last, "test", 0, Fallback);
                var (bytes, tape) = TapeBuilder.InProgressFromJournal(Journal(prefix.Records), prefix.SourceIncomplete);
                Assert.True(SpgnTape.Parse(bytes).CrcValid, path);
                Assert.Equal(Path.GetFileName(path), BranchInfo.FromCbor(tape.Header.Raw.Map(121))!.SourceName);
                Assert.True(prefix.Records.Count <= last + 2);
            }
        }
    }
}

/// <summary>Whether a run is recorded, and the reflection link to Cairn Playback's status.</summary>
public class ReplayAwarenessTests
{
    [Theory]
    [InlineData(true, null, true, false, RecordDecision.Record)]
    [InlineData(true, false, true, false, RecordDecision.Record)]
    [InlineData(true, true, true, false, RecordDecision.Replay)]
    // record_unsaved_runs does not bring replays back: a replay is never recorded.
    [InlineData(true, true, false, true, RecordDecision.Replay)]
    [InlineData(true, null, false, true, RecordDecision.Record)]
    [InlineData(true, null, false, false, RecordDecision.Unsaved)]
    [InlineData(false, true, true, true, RecordDecision.Disabled)]
    public void DecidesWhetherARunIsRecorded(bool enabled, bool? replaying, bool shouldSave, bool recordUnsaved, RecordDecision expected) =>
        Assert.Equal(expected, RecordingPolicy.OnRunStarted(enabled, replaying, shouldSave, recordUnsaved));

    [Theory]
    // record_replays (a test option, off by default) records a replay into a journal of its own; nothing else changes.
    [InlineData(true, true, false, false, RecordDecision.ReRecord)]
    [InlineData(true, true, true, true, RecordDecision.ReRecord)]
    [InlineData(false, true, false, true, RecordDecision.Disabled)]
    [InlineData(true, null, false, false, RecordDecision.Unsaved)]
    [InlineData(true, false, true, false, RecordDecision.Record)]
    public void RecordReplaysReRecordsOnlyReplays(bool enabled, bool? replaying, bool shouldSave, bool recordUnsaved, RecordDecision expected) =>
        Assert.Equal(expected, RecordingPolicy.OnRunStarted(enabled, replaying, shouldSave, recordUnsaved, recordReplays: true));

    [Theory]
    [InlineData(true, true, false, true)]
    [InlineData(false, true, false, false)]
    [InlineData(true, false, false, false)]
    [InlineData(true, true, true, false)]
    public void BranchesOnlyFromAReplayItSawStart(bool enabled, bool sawStart, bool sessionOpen, bool expected) =>
        Assert.Equal(expected, RecordingPolicy.BranchOnHandOff(enabled, sawStart, sessionOpen));

    [Fact]
    public void ReadsTheStatusAndHearsTheHandOff()
    {
        var link = PlaybackLink.For(typeof(CairnPlayback.PlaybackStatus))!;
        Assert.True(link.CanHandOff);
        CairnPlayback.PlaybackStatus.IsReplaying = true;
        Assert.True(link.IsReplaying);
        CairnPlayback.PlaybackStatus.IsReplaying = false;
        Assert.False(link.IsReplaying);

        (string, int, string)? heard = null;
        Action<string, int, string> handler = (p, i, r) => heard = (p, i, r);
        Assert.True(link.Subscribe(handler));
        CairnPlayback.PlaybackStatus.RaiseHandedOff("tape.spgn", 42, "the player took over");
        Assert.Equal(("tape.spgn", 42, "the player took over"), heard);
        link.Unsubscribe(handler);
        heard = null;
        CairnPlayback.PlaybackStatus.RaiseHandedOff("tape.spgn", 43, "again");
        Assert.Null(heard);
    }

    [Fact]
    public void OlderOrForeignTypesAreHandledQuietly()
    {
        Assert.Null(PlaybackLink.For(null));
        Assert.Null(PlaybackLink.For(typeof(string)));
        var old = PlaybackLink.For(typeof(OldPlaybackStatus))!;
        Assert.False(old.CanHandOff);
        Assert.False(old.Subscribe((_, _, _) => { }));
        // Cairn Playback is not loaded into the test run.
        Assert.Null(PlaybackLink.Locate());
    }

    private static class OldPlaybackStatus
    {
        public static bool IsReplaying => false;
        public static event Action<string>? HandedOff;
        public static void Touch() => HandedOff?.Invoke("");
    }
}

namespace CairnPlayback
{
    /// <summary>Stand-in for Cairn Playback 0.9.10's <c>PlaybackStatus</c>, with the same public shape.</summary>
    public static class PlaybackStatus
    {
        public static bool IsReplaying { get; set; }

        public static event Action<string, int, string>? HandedOff;

        public static void RaiseHandedOff(string path, int index, string reason) => HandedOff?.Invoke(path, index, reason);
    }
}
