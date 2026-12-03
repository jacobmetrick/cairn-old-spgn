using Spgn;
using Xunit;

/// <summary>
/// The ID counters a save doesn't hold, counted from the tape (<see cref="RunCounters"/>). The expected values are the
/// game's own, from the state checksum dumps of a full in-game replay of N5WQALPVD6BR (v0.114.0): at its floor-2
/// start (record 11) the recording had run 2 actions and offered no reward set; by record 64, after the first combat,
/// one; by record 310, after an event's potion and a treasure room, 7.
/// </summary>
public class RunCountersTests
{
    private const string Solo = "N5WQALPVD6BR";

    [TapeFact(Solo)]
    public void CountersMatchTheGamesDumps()
    {
        var tape = SpgnTape.Load(TestTapes.Path(Solo));
        var start = RunCounters.Before(tape, 11);
        Assert.Equal(2u, start.NextActionId);
        Assert.Equal(0u, start.NextHookId);
        Assert.Empty(start.NextRewardIds);
        Assert.Equal(1, RunCounters.Before(tape, 64).NextRewardIds.Values.Sum());
        Assert.Equal(7, RunCounters.Before(tape, 310).NextRewardIds.Values.Sum());
        Assert.Equal(10, RunCounters.Before(tape, 541).NextRewardIds.Values.Sum());
        // Action IDs: the dump after record 16's card play has lastExecutedActionId 2, the third action.
        Assert.Equal(3u, RunCounters.Before(tape, 16).NextActionId);
    }
}
