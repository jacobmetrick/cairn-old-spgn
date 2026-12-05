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

    /// <summary>
    /// Spirebird tapes record no <c>action_resumed</c>: each choice made in combat resumes its action under a new ID,
    /// and a choice the game settles itself leaves a gap in the choice IDs (choice 9 of 29DK4U7SKR7L, in the floor-11
    /// fight). From the game's dumps of a full replay of 29DK4U7SKR7L (v0.114.0): before record 781, the floor-20 map
    /// move, the next action ID was 254 (248 actions, 5 recorded choices in combat and the settled one) and the next
    /// choice ID 24. Counting without the resumes gave 248, and every checksum after a floor-20 start differed.
    /// </summary>
    [TapeFact("29DK4U7SKR7L")]
    public void ChoicesInCombatTakeActionIds()
    {
        var c = RunCounters.Before(SpgnTape.Load(TestTapes.Path("29DK4U7SKR7L")), 781);
        Assert.Equal(254u, c.NextActionId);
        Assert.Equal(24u, Assert.Single(c.NextChoiceIds).Value);
    }

    /// <summary>
    /// ER0ZY92QYFGU was saved and resumed at record 1021; the resumed game counted every ID from 0 again (its choice
    /// IDs restart on the tape). A start from the floor-20 save at record 1228 counts from the resume: choices 0-12,
    /// so 13, where counting the whole tape gave 74 (the first session's).
    /// </summary>
    [TapeFact("ER0ZY92QYFGU")]
    public void CountersStartAgainAtAResume()
    {
        var c = RunCounters.Before(SpgnTape.Load(TestTapes.Path("ER0ZY92QYFGU")), 1228);
        Assert.Equal(13u, Assert.Single(c.NextChoiceIds).Value);
        Assert.Equal(81u, c.NextActionId);
    }
}
