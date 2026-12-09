using CairnPlayback;
using Xunit;

namespace CairnPlayback.Tests;

public class CardRewardPlanTests
{
    private static readonly CardRewardAltKind[] SkipOnly = { CardRewardAltKind.Close };

    // Q2KTXBGM3L8N floor 46: choices 77 [4], 78 [3], 79 [2], claim CLOAK_OF_STARS, choice 80 [2], claim BLACK_HOLE.
    // Cards are illustrative: one reward has four cards (Lasting Candy), the other three.
    private static readonly CardRewardEvent[] Q2kt =
    {
        CardRewardEvent.Choice(4), CardRewardEvent.Choice(3), CardRewardEvent.Choice(2),
        CardRewardEvent.Claim("CARD.CLOAK_OF_STARS"), CardRewardEvent.Choice(2), CardRewardEvent.Claim("CARD.BLACK_HOLE"),
    };

    [Fact]
    public void SkippedRewardsBeforeAClaimAreAssignedByCardCount()
    {
        var four = new CardRewardOffer(new[] { "CARD.A", "CARD.B", "CARD.CLOAK_OF_STARS", "CARD.BLACK_HOLE" }, SkipOnly);
        var three = new CardRewardOffer(new[] { "CARD.C", "CARD.D", "CARD.BLACK_HOLE" }, SkipOnly);
        var offers = new[] { four, three };
        // 77 [4] can only be the four-card reward's Skip.
        Assert.Equal(0, CardRewardPlan.RewardToOpen(offers, Q2kt));
        // 78 [3] then is the three-card reward's Skip, not the four-card reward's BLACK_HOLE.
        Assert.Equal(1, CardRewardPlan.RewardToOpen(offers, Q2kt[1..]));
        Assert.Equal(0, CardRewardPlan.RewardToOpen(offers, Q2kt[2..]));
        Assert.Equal(1, CardRewardPlan.RewardToOpen(offers, new[] { Q2kt[4], Q2kt[5] }));
    }

    [Fact]
    public void ClaimedCardComesFirstWhenBothFit()
    {
        var a = new CardRewardOffer(new[] { "CARD.X", "CARD.Y", "CARD.Z" }, SkipOnly);
        var b = new CardRewardOffer(new[] { "CARD.P", "CARD.Q", "CARD.R" }, SkipOnly);
        var events = new[] { CardRewardEvent.Choice(1), CardRewardEvent.Claim("CARD.Q") };
        Assert.Equal(1, CardRewardPlan.RewardToOpen(new[] { a, b }, events));
    }

    [Fact]
    public void RerollLeavesTheScreenUpWithUnknownCards()
    {
        var alts = new[] { CardRewardAltKind.Close, CardRewardAltKind.Stay };
        var a = new CardRewardOffer(new[] { "CARD.X", "CARD.Y", "CARD.Z" }, alts);
        var b = new CardRewardOffer(new[] { "CARD.P", "CARD.Q", "CARD.R", "CARD.S" }, SkipOnly);
        // [4] is a's Reroll (b's Skip would also fit, but then [0] would have to take CARD.P from a or b).
        var events = new[] { CardRewardEvent.Choice(4), CardRewardEvent.Choice(0), CardRewardEvent.Claim("CARD.NEW") };
        Assert.Equal(0, CardRewardPlan.RewardToOpen(new[] { a, b }, events));
    }

    [Fact]
    public void SacrificeCompletesTheRewardWithoutAClaim()
    {
        // 04_10_2026_1P floor 19 (v0.111.0, Pael's Wing): choice 34 [4], choice 35 [2], claim SIDESTEP. [4] is
        // reward 1's Sacrifice (Skip, then Sacrifice), which writes no claim; SIDESTEP comes from reward 2. The replay
        // opened reward 2 for [4] (it holds the claimed card) and then took SNAKEBITE from reward 1.
        var alts = new[] { CardRewardAltKind.Close, CardRewardAltKind.Complete };
        var a = new CardRewardOffer(new[] { "CARD.X", "CARD.Y", "CARD.SNAKEBITE" }, alts);
        var b = new CardRewardOffer(new[] { "CARD.P", "CARD.Q", "CARD.SIDESTEP" }, alts);
        var events = new[] { CardRewardEvent.Choice(4), CardRewardEvent.Choice(2), CardRewardEvent.Claim("CARD.SIDESTEP") };
        Assert.Equal(0, CardRewardPlan.RewardToOpen(new[] { a, b }, events));
        Assert.Equal(1, CardRewardPlan.RewardToOpen(new[] { a, b }, events[1..]));
        // A claim written for the Sacrifice is accepted too.
        var claimed = new[] { CardRewardEvent.Choice(4), CardRewardEvent.Claim(null), CardRewardEvent.Choice(2), CardRewardEvent.Claim("CARD.SIDESTEP") };
        Assert.Equal(0, CardRewardPlan.RewardToOpen(new[] { a, b }, claimed));
    }

    [Fact]
    public void RewardsLeftOpenAtTheExitDecideBetweenSkipAndSacrifice()
    {
        // 04_10_2026_1P floor 35 (v0.111.0, Pael's Wing): a four-card reward (Skip [4], Sacrifice [5]) and two
        // three-card rewards (Skip [3], Sacrifice [4]); choices [4] [3] [4] [3] [5] [4], no card claim and no skipped
        // claim after the map vote, so all three rewards were sacrificed.
        var alts = new[] { CardRewardAltKind.Close, CardRewardAltKind.Complete };
        var four = new CardRewardOffer(new[] { "CARD.A", "CARD.B", "CARD.C", "CARD.D" }, alts);
        var three = new CardRewardOffer(new[] { "CARD.E", "CARD.F", "CARD.G" }, alts);
        var other = new CardRewardOffer(new[] { "CARD.H", "CARD.I", "CARD.J" }, alts);
        var offers = new[] { four, three, other };
        CardRewardEvent C(int i) => CardRewardEvent.Choice(i);
        // The replay's third choice ([4]), after Skips of the four-card reward and a three-card one.
        var rest = new[] { C(4), C(3), C(5), C(4) };
        // Without the count, [4] as the four-card reward's Skip fits first; the last [4] then sacrifices one
        // three-card reward and the other stays open (two sacrifices, where the recording had three).
        Assert.Equal(0, CardRewardPlan.RewardToOpen(offers, rest));
        // With none left open, this [4] must sacrifice a three-card reward, and the last [4] the other one.
        Assert.Equal(1, CardRewardPlan.RewardToOpen(offers, rest, leftOpen: 0));
        Assert.Equal(0, CardRewardPlan.RewardToOpen(offers, new[] { C(4), C(3), C(4), C(3), C(5), C(4) }, leftOpen: 0));
        // A count no assignment meets falls back on any fit.
        Assert.Equal(0, CardRewardPlan.RewardToOpen(offers, rest, leftOpen: 3));
    }

    [Fact]
    public void NoFitGivesNull()
    {
        var a = new CardRewardOffer(new[] { "CARD.X", "CARD.Y", "CARD.Z" }, SkipOnly);
        Assert.Null(CardRewardPlan.RewardToOpen(new[] { a, a }, new[] { CardRewardEvent.Choice(7) }));
    }
}
