using Spgn;
using SpgnDiff;
using SpgnWriter;
using Xunit;

/// <summary>
/// Decision timing (spgn-spec E12): per-record times, think time, pauses, input lag, game speed, and how the times read
/// back through clock segments, resumes and branched tapes.
/// </summary>
public class TimingTests
{
    private const ulong Me = 76561190000000001;
    private static readonly Dictionary<int, long> Rng = new() { { 0, 1 } };
    private static readonly Dictionary<ulong, IReadOnlyDictionary<int, long>> Players = new() { { Me, Rng } };

    /// <summary>A clock the test moves by hand.</summary>
    private sealed class FakeTime
    {
        public long Now;
        public long Unix = 1_800_000_000_000;
        public TapeClock Clock() => new(() => Now, () => Unix + Now);
    }

    private static CMap Play(long anchor) => TapeRecords.Action(anchor, 5, Me, new byte[] { 1 }, "NetPlayCardAction");
    private static CMap Turn(long anchor) => TapeRecords.Boundary(anchor, BoundaryType.TurnStart, null, null, 1, 0, "CombatRoom");
    private static CMap Preamble() => TapeRecords.Preamble(new PreambleInfo { Seed = "TIMING" });

    private static byte[] Final(IEnumerable<CMap> records) =>
        TapeBuilder.FromJournal(JournalReader.Read(records.SelectMany(r => CborEncoder.Encode(r)).ToArray()),
            _ => new FinalizeInfo { Result = TapeResult.Defeat }).Bytes;

    [Fact]
    public void RecordsCarryTheTimeSinceTheRecordBeforeAndTheSegmentStart()
    {
        var t = new FakeTime { Now = 500 };
        var clock = t.Clock();
        var records = new List<CMap>();
        CMap Stamp(CMap r, TapeClock.Input? input = null) { clock.Stamp(r, input); records.Add(r); return r; }

        Assert.DoesNotContain(Stamp(Play(0)), kv => kv.Key >= 22); // nothing before a segment starts
        records.Clear();
        clock.StartSegment();
        t.Now = 503;
        var preamble = Stamp(Preamble());
        t.Now = 520;
        Stamp(Turn(1));
        clock.MarkReady();
        t.Now = 2520;
        var play = Stamp(Play(2), clock.TakeInput());

        Assert.Equal(3L, preamble.Single(kv => kv.Key == 23).Value);
        Assert.Equal(1_800_000_000_500L, preamble.Single(kv => kv.Key == 24).Value);
        // Keys go in ascending order after the record's own keys, so a decision's think time (22) comes first.
        Assert.Equal(new long[] { 0, 1, 2, 3, 4, 5, 22, 23 }, play.Select(kv => kv.Key).ToArray());
        Assert.Equal(2000L, play.Single(kv => kv.Key == 22).Value);
        Assert.Equal(2000L, play.Single(kv => kv.Key == 23).Value);

        var tape = SpgnTape.Parse(Final(records));
        Assert.True(tape.CrcValid);
        var times = TapeTiming.Times(tape);
        Assert.Equal(new long?[] { 3, 20, 2020 }, times.Select(x => x?.Ms).ToArray());
        Assert.Equal(1_800_000_000_500L + 2020, times[2]!.Value.UnixMs);
        Assert.Equal(2000L, times[2]!.Value.ThinkMs);
        Assert.Null(times[1]!.Value.ThinkMs);
    }

    [Fact]
    public void PausedAndUnfocusedTimeIsReportedPerGapAndLeftOutOfThinkTime()
    {
        var t = new FakeTime();
        var clock = t.Clock();
        clock.StartSegment();
        clock.Stamp(Preamble());
        clock.MarkReady();                 // 0: the game waits on the player
        t.Now = 1000; clock.SetPaused(true);
        t.Now = 31_000; clock.SetUnfocused(true); // alt-tab from the pause menu: still paused
        t.Now = 41_000; clock.SetPaused(false);   // back in the game's menu, window still unfocused
        t.Now = 46_000; clock.SetUnfocused(false);
        t.Now = 50_000;
        var play = Play(1);
        clock.Stamp(play, clock.TakeInput());

        var keys = play.ToDictionary(kv => kv.Key, kv => kv.Value);
        Assert.Equal(50_000L, keys[23]);
        Assert.Equal(40_000L, keys[25]);   // paused, including the unfocused time while paused
        Assert.Equal(5_000L, keys[26]);    // unfocused while not paused
        Assert.Equal(5_000L, keys[22]);    // 50 s since ready, minus 45 s away
        Assert.False(keys.ContainsKey(27));

        t.Now = 50_100;
        var next = Play(2);
        clock.Stamp(next, clock.TakeInput());
        Assert.DoesNotContain(next, kv => kv.Key is 25 or 26);
        Assert.Equal(100L, next.Single(kv => kv.Key == 22).Value); // the previous input is the ready moment
    }

    [Fact]
    public void AQueuedInputKeepsItsOwnMomentAndThinkTime()
    {
        var t = new FakeTime();
        var clock = t.Clock();
        clock.StartSegment();
        clock.MarkReady();
        t.Now = 1200;
        var input = clock.TakeInput();  // the player clicks while an earlier card still resolves
        t.Now = 1900; clock.MarkReady(); // the earlier card finishes
        t.Now = 1950;
        var play = Play(1);
        clock.Stamp(play, input);
        Assert.Equal(1200L, play.Single(kv => kv.Key == 22).Value);
        Assert.Equal(750L, play.Single(kv => kv.Key == 27).Value);

        // A teammate's action carries only the lag from when it reached the local queue.
        t.Now = 2000;
        long arrived = clock.NowMs;
        t.Now = 2300;
        var theirs = TapeRecords.Action(2, 5, 42, new byte[] { 1 }, "NetPlayCardAction");
        clock.Stamp(theirs, inputAtMs: arrived);
        Assert.DoesNotContain(theirs, kv => kv.Key == 22);
        Assert.Equal(300L, theirs.Single(kv => kv.Key == 27).Value);
    }

    [Fact]
    public void GameSpeedIsWrittenAtTheSegmentStartAndWhenItChanges()
    {
        var t = new FakeTime();
        var clock = t.Clock();
        clock.StartSegment();
        var records = new List<CMap>();
        void Write(CMap r, string mode, long scale) { clock.SetSpeed(mode, scale); clock.Stamp(r); records.Add(r); }
        Write(Preamble(), "Normal", 1000);
        Write(Turn(1), "Normal", 1000);
        Write(Play(2), "Fast", 1000);
        Write(Play(3), "Fast", 1000);
        Assert.Equal(new[] { true, false, true, false }, records.Select(r => r.Any(kv => kv.Key == 28)).ToArray());

        clock.StartSegment(); // a resume writes the speed again
        Write(TapeRecords.Session(4, 1, Rng, Players), "Fast", 1000);
        Assert.Contains(records[^1], kv => kv.Key == 28);

        var times = TapeTiming.Times(SpgnTape.Parse(Final(records)));
        Assert.Equal(new[] { "Normal", "Normal", "Fast", "Fast", "Fast" }, times.Select(x => x?.FastMode).ToArray());
        Assert.All(times, x => Assert.Equal(1000L, x?.TimeScaleMilli));
        Assert.Equal(new[] { 0, 0, 0, 0, 1 }, times.Select(x => x!.Value.Segment).ToArray());
    }

    [Fact]
    public void AnUntimedRecordEndsTheSegmentAndAResumeStartsANewOne()
    {
        var t = new FakeTime();
        var clock = t.Clock();
        var records = new List<CMap>();
        void Write(CMap r) { t.Now += 10; clock.Stamp(r); records.Add(r); }
        clock.StartSegment();
        Write(Preamble());
        Write(Play(1));
        records.Add(TapeRecords.Session(1, 1, Rng, Players)); // resumed by a recorder without E12
        records.Add(Play(2));
        t.Now += 3_600_000; // an hour away from the game
        clock.StartSegment();
        Write(TapeRecords.Session(1, 2, Rng, Players));
        Write(Play(2));

        var times = TapeTiming.Times(SpgnTape.Parse(Final(records)));
        Assert.Equal(new long?[] { 10, 20, null, null, 10, 20 }, times.Select(x => x?.Ms).ToArray());
        Assert.Equal(1, times[5]!.Value.Segment);
        // The hour between the segments is not a gap between records; only the wall clocks say how long it was.
        Assert.Equal(3_600_020L, times[4]!.Value.SegmentStartUnixMs - times[0]!.Value.SegmentStartUnixMs);
    }

    [Fact]
    public void TimingIsReadOnlyFromOurRecorder()
    {
        var t = new FakeTime();
        var clock = t.Clock();
        clock.StartSegment();
        var play = Play(1);
        clock.Stamp(play);
        var tape = SpgnTape.Parse(TapeBuilder.Build(new CMap { { 1, "S" }, { 6, new object[] { "spirebird-recorder", "0.8.0" } } },
            new[] { CborEncoder.Encode(play) }));
        Assert.False(TapeTiming.HasTiming(tape));
        Assert.Null(TapeTiming.Times(tape)[0]);
    }

    [Fact]
    public void ABranchKeepsTheCopiedTimesAndTheNewPlayIsASegmentOfItsOwn()
    {
        var t = new FakeTime();
        var clock = t.Clock();
        var records = new List<CMap>();
        void Write(CMap r) { t.Now += 100; clock.Stamp(r); records.Add(r); }
        clock.StartSegment();
        Write(Preamble());
        Write(TapeRecords.NetIdTable(1, "# table"));
        Write(TapeRecords.Boundary(2, BoundaryType.RunStart, Rng, Players, 0, 0, ""));
        Write(TapeRecords.Boundary(3, BoundaryType.RoomEnter, Rng, Players, 1, 0, "CombatRoom"));
        Write(Play(4));
        Write(Play(5));
        byte[] source = Final(records);
        var sourceTimes = TapeTiming.Times(SpgnTape.Parse(source));

        var prefix = TapeBranch.FromTape(source, "source.spgn", 4, "the player took over", 1_800_000_100, new PreambleInfo());
        var branchClock = new FakeTime { Now = 0, Unix = 1_900_000_000_000 }.Clock();
        branchClock.StartSegment();
        var mine = Play(prefix.LastAnchor + 1);
        branchClock.Stamp(mine);
        var branched = SpgnTape.Parse(TapeBuilder.Build(new CMap { { 1, "TIMING" }, { 6, new object[] { Recorder.Name, Recorder.Version } } },
            prefix.Records.Append(CborEncoder.Encode(mine)).ToList()));

        Assert.True(branched.CrcValid);
        var times = TapeTiming.Times(branched);
        Assert.Equal(sourceTimes.Take(5).Select(x => x?.Ms), times.Take(5).Select(x => x?.Ms));
        Assert.Equal(0, times[4]!.Value.Segment);
        Assert.Equal(1, times[5]!.Value.Segment);
        Assert.Equal(1_900_000_000_000L, times[5]!.Value.SegmentStartUnixMs);
    }

    [Fact]
    public void InProgressTapesKeepEveryRecordsTime()
    {
        var t = new FakeTime();
        var clock = t.Clock();
        var records = new List<CMap>();
        void Write(CMap r) { t.Now += 50; clock.Stamp(r); records.Add(r); }
        clock.StartSegment();
        Write(Preamble());
        Write(TapeRecords.Boundary(1, BoundaryType.RoomEnter, Rng, Players, 1, 0, "CombatRoom"));
        Write(Play(2));
        var (bytes, tape) = TapeBuilder.InProgressFromJournal(JournalReader.Read(records.SelectMany(r => CborEncoder.Encode(r)).ToArray()), false);
        Assert.True(SpgnTape.Parse(bytes).CrcValid);
        Assert.Equal(new long?[] { 50, 100, 150 }, TapeTiming.Times(tape).Select(x => x?.Ms).ToArray());
    }

    [Fact]
    public void TheDiffToolTreatsTimingAsExpected()
    {
        CMap Timed(long delta, long think)
        {
            var r = Play(1);
            r.Add(22, think);
            r.Add(23, delta);
            r.Add(28, new CMap { { 1, "Normal" }, { 2, 1000 } });
            return r;
        }
        SpgnTape Tape(CMap r) => SpgnTape.Parse(TapeBuilder.Build(
            new CMap { { 1, "S" }, { 6, new object[] { Recorder.Name, Recorder.Version } } }, new[] { CborEncoder.Encode(r) }));

        var result = TapeComparer.Compare(Tape(Play(1)), Tape(Timed(40, 900)));
        Assert.Equal(0, result.Unexpected);
        Assert.Contains(result.Differences, d => d.Reason?.Contains("E12") == true);
        Assert.Equal(0, TapeComparer.Compare(Tape(Timed(40, 900)), Tape(Timed(70, 20))).Unexpected);
    }
}
