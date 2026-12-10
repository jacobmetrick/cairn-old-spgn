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
        var tape = SpgnTape.Load(TestTapes.Path("29DK4U7SKR7L"));
        var c = RunCounters.Before(tape, 781);
        Assert.Equal(254u, c.NextActionId);
        Assert.Equal(24u, Assert.Single(c.NextChoiceIds).Value);
        Assert.Equal(14, c.NextRewardIds.Values.Sum());
        // Floor 40's fight settles choice 46 itself; at its map move (record 1635) it has not been made yet.
        c = RunCounters.Before(tape, 1635);
        Assert.Equal(554u, c.NextActionId);
        Assert.Equal(46u, Assert.Single(c.NextChoiceIds).Value);
        Assert.Equal(27, c.NextRewardIds.Values.Sum());
    }

    /// <summary>
    /// A choice the game settled by itself between recorded choices in two fights may have been made in either:
    /// L865GRZWSP5A records choice 6 at #242 (floor 6's fight) and 8 at #304 (floor 7's), and the game's dump at #275,
    /// after a start from its save at floor 7's start (#273), had next choice ID 7: the settled pick came in floor 7's
    /// fight. The placement counts 8; the range gives both, for the first recorded checksum to settle.
    /// </summary>
    [TapeFact("L865GRZWSP5A")]
    public void AChoiceSettledBetweenTwoFightsLeavesTheCountOpen()
    {
        var tape = SpgnTape.Load(TestTapes.Path("L865GRZWSP5A"));
        var c = RunCounters.Before(tape, 273);
        Assert.Equal(8u, Assert.Single(c.NextChoiceIds).Value);
        Assert.Equal((7u, 8u), Assert.Single(c.ChoiceIdRange).Value);
        // At floor 6's recorded choice the count is known; after floor 7's (#304) the next gap is open: ID 9, before
        // #352 on the far side of floor 7's end.
        Assert.Empty(RunCounters.Before(tape, 242).ChoiceIdRange);
        Assert.Equal((9u, 10u), Assert.Single(RunCounters.Before(tape, 305).ChoiceIdRange).Value);
    }

    /// <summary>
    /// An <c>action_resumed</c> names the resumed action's old ID, but the resume takes a new one
    /// (<c>ActionQueueSet.ResumeActionWithoutSynchronizing</c>, v0.114.0). L865GRZWSP5A's Prepared play at #815 has ID
    /// 215 and its resume at #817 took 216, so the Grand Finale play at #823 has 217: counting one past the highest
    /// named ID gave 216, and a combat load from #805 to #823 left the play's <c>lastExecutedActionId</c> one low.
    /// </summary>
    [TapeFact("L865GRZWSP5A")]
    public void AResumeTakesANewActionId()
    {
        var tape = SpgnTape.Load(TestTapes.Path("L865GRZWSP5A"));
        Assert.Equal(213u, RunCounters.Before(tape, 805).NextActionId);
        Assert.Equal(217u, RunCounters.Before(tape, 823).NextActionId);
        Assert.Equal(218u, RunCounters.Before(tape, 824).NextActionId);
    }

    /// <summary>
    /// A rest-site heal offers a reward set even when no relic adds a reward (<c>HealRestSiteOption</c>,
    /// <c>RewardsSet.Offer</c>): 29DK4U7SKR7L healed on floor 32, and before floor 33's map move (record 1337) the
    /// game's next reward set ID was 24, not 23.
    /// </summary>
    [TapeFact("29DK4U7SKR7L")]
    public void ARestSiteHealTakesARewardSetId()
    {
        var c = RunCounters.Before(SpgnTape.Load(TestTapes.Path("29DK4U7SKR7L")), 1337);
        Assert.Equal(24, c.NextRewardIds.Values.Sum());
        Assert.Equal(448u, c.NextActionId);
        Assert.Equal(42u, Assert.Single(c.NextChoiceIds).Value);
    }

    /// <summary>
    /// A Blitz chest has two pick rounds, so the tape has two <c>treasure_relic</c> records for it, but the game offers
    /// one reward set per player and chest (<c>TreasureRoom.DoExtraRewardsIfNeeded</c>). From the game's dumps of a
    /// full replay of BHZSEBQ0SHYG (v0.114.0), the next reward set ID at the room exits after the chests of floors 6, 14
    /// and 22, and at Tanx's: counting each pick gave 6, 14, 15 and 24.
    /// </summary>
    [TapeFact("BHZSEBQ0SHYG")]
    public void ABlitzChestTakesOneRewardSetIdForBothRounds()
    {
        var tape = SpgnTape.Load(TestTapes.Path("BHZSEBQ0SHYG"));
        Assert.Equal(5, RunCounters.Before(tape, 160).NextRewardIds.Values.Sum());
        Assert.Equal(12, RunCounters.Before(tape, 444).NextRewardIds.Values.Sum());
        Assert.Equal(13, RunCounters.Before(tape, 581).NextRewardIds.Values.Sum());
        Assert.Equal(21, RunCounters.Before(tape, 717).NextRewardIds.Values.Sum());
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
