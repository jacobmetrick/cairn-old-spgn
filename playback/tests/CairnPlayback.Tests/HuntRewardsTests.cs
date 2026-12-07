using CairnPlayback;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves.Runs;
using Xunit;

namespace CairnPlayback.Tests;

/// <summary>
/// The combat loader's writer for The Hunt's card rewards (docs/UNDO-VIA-SIMULATOR.md §8.23): which of the room's
/// extra rewards are The Hunt's, and how the room gets to the engine's count.
/// </summary>
public class HuntRewardsTests
{
    private static SerializableReward Card(string pool = "SILENT_CARD_POOL", int count = 3,
        CardRarityOddsType odds = CardRarityOddsType.RegularEncounter, CardCreationSource source = CardCreationSource.Encounter) =>
        new()
        {
            RewardType = RewardType.Card, Source = source, RarityOdds = odds, OptionCount = count,
            CardPoolIds = new List<ModelId> { new("CARD_POOL", pool) },
        };

    [Fact]
    public void AHuntRewardMatchesOnlyTheSameOptions()
    {
        Assert.True(CombatLoadRoomState.SameCardReward(Card(), Card()));
        Assert.False(CombatLoadRoomState.SameCardReward(Card(count: 4), Card()));
        Assert.False(CombatLoadRoomState.SameCardReward(Card(odds: CardRarityOddsType.EliteEncounter), Card()));
        Assert.False(CombatLoadRoomState.SameCardReward(Card(pool: "COLORLESS_CARD_POOL"), Card()));
        Assert.False(CombatLoadRoomState.SameCardReward(Card(source: CardCreationSource.Other), Card()));
        var gold = new SerializableReward { RewardType = RewardType.Gold, GoldAmount = 25 };
        Assert.False(CombatLoadRoomState.SameCardReward(gold, Card()));
    }

    [Fact]
    public void MissingHuntRewardsAreAdded()
    {
        // An event fight's relic reward and Heist's gold, no Hunt reward yet: a load past two Fatal kills adds two.
        var (remove, add) = CombatLoadRoomState.HuntPlan(new[] { false, false }, 2);
        Assert.Empty(remove);
        Assert.Equal(2, add);
        // One already there (the live fight played the first kill): one more.
        (remove, add) = CombatLoadRoomState.HuntPlan(new[] { true, false }, 2);
        Assert.Empty(remove);
        Assert.Equal(1, add);
    }

    [Fact]
    public void ARewindTakesTheLastHuntRewardsOut()
    {
        // Two Hunt rewards and gold between them; the engine's state is from before the second kill.
        var (remove, add) = CombatLoadRoomState.HuntPlan(new[] { true, false, true }, 1);
        Assert.Equal(new[] { 2 }, remove);
        Assert.Equal(0, add);
        (remove, add) = CombatLoadRoomState.HuntPlan(new[] { true, false, true }, 0);
        Assert.Equal(new[] { 0, 2 }, remove);
        Assert.Equal(0, add);
    }

    [Fact]
    public void TheRightCountChangesNothing()
    {
        var (remove, add) = CombatLoadRoomState.HuntPlan(new[] { false, true }, 1);
        Assert.Empty(remove);
        Assert.Equal(0, add);
        (remove, add) = CombatLoadRoomState.HuntPlan(Array.Empty<bool>(), 0);
        Assert.Empty(remove);
        Assert.Equal(0, add);
    }
}
