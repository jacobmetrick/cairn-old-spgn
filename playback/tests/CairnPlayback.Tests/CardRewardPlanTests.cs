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
    public void NoFitGivesNull()
    {
        var a = new CardRewardOffer(new[] { "CARD.X", "CARD.Y", "CARD.Z" }, SkipOnly);
        Assert.Null(CardRewardPlan.RewardToOpen(new[] { a, a }, new[] { CardRewardEvent.Choice(7) }));
    }
}
