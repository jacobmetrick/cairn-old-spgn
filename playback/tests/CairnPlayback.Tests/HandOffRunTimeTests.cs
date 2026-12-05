using CairnPlayback;
using Spgn;
using Xunit;

/// <summary>The run time a hand-off gives the game's timer, from the spgn-spec vector cairn-timing (E12).</summary>
public class HandOffRunTimeTests
{
    private static SpgnTape Vector() =>
        SpgnTape.Load(Path.Combine(AppContext.BaseDirectory, "Vectors", "cairn-timing.spgn"));

    [Fact]
    public void SumsKey23WithinSegmentsLessPausedTime()
    {
        var tape = Vector();
        int last = tape.Records[^1].Index;
        long expected = 0;
        var times = TapeTiming.Times(tape.Records);
        for (int i = 0; i < tape.Records.Count; i++)
            if (times[i] is { } t) expected += tape.Records[i].DeltaMs()!.Value - t.PausedMs;
        var (ms, timed, _) = HandOffRunTime.PlayedMs(tape.Records, last);
        Assert.Equal(expected, ms);
        Assert.True(timed > 0);
        // The vector's 38.1 s gap holds 30 s of pause, which the game's own timer leaves out.
        Assert.Contains(times, t => t is { PausedMs: 30000 });
        long withPause = tape.Records.Select((r, i) => times[i] != null ? r.DeltaMs()!.Value : 0).Sum();
        Assert.Equal(withPause - 30000, ms);
    }

    [Fact]
    public void StopsAtTheLastPerformedRecord()
    {
        var tape = Vector();
        Assert.Equal(0, HandOffRunTime.PlayedMs(tape.Records, -1).Ms);
        long all = HandOffRunTime.PlayedMs(tape.Records, tape.Records[^1].Index).Ms;
        long upTo = HandOffRunTime.PlayedMs(tape.Records, tape.Records[^2].Index).Ms;
        Assert.Equal(all - (tape.Records[^1].DeltaMs() ?? 0), upTo);
    }

    [Fact]
    public void ReportsTheValuesForTheVector()
    {
        var tape = Vector();
        var r = HandOffRunTime.PlayedMs(tape.Records, tape.Records[^1].Index);
        // Second segment (a resume) starts an hour later; the gap between segments is not play time.
        Assert.InRange(r.Ms, 1, 3_600_000 - 1);
    }
}
