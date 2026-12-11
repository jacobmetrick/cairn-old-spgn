using System.Text.Json.Nodes;
using CairnPlayback;
using Xunit;

namespace CairnPlayback.Tests;

/// <summary>
/// The combat loader's v0.111 fixes (docs/UNDO-VIA-SIMULATOR.md §8.27) that need no game objects: clones and their
/// floor, downgraded cards, DampenPower's old levels, appliers and saved properties. The loader sweeps
/// (tools/sweeps, loader-v0111 and its trials) check them against the game.
/// </summary>
public class CombatLoadRulesTests
{
    private static JsonObject Card(int? generated) => generated is int g
        ? new JsonObject { ["combat_vars"] = new JsonObject { ["generated_in_combat"] = g } }
        : new JsonObject { ["combat_vars"] = new JsonObject() };

    [Fact]
    public void OnlyACloneIsAClone()
    {
        Assert.True(CombatLoadRules.IsClone(Card(2)));
        // As the engine's dump arrives: parsed JSON.
        Assert.True(CombatLoadRules.IsClone(JsonNode.Parse("""{"combat_vars": {"generated_in_combat": 2}}""")!.AsObject()));
        // Generated fresh (a Punch of Joy, a Shiv): keeps the floor it was made on (0VSKKWZQY9D2 f46).
        Assert.False(CombatLoadRules.IsClone(Card(1)));
        Assert.False(CombatLoadRules.IsClone(Card(null)));
        Assert.False(CombatLoadRules.IsClone(new JsonObject()));
    }

    [Fact]
    public void ACloneTakesTheFloorTheDeckAgreesOn()
    {
        // Anger's copy in the Armaments room (P8XD0G5B7FMD f31): the deck's Anger came on floor 3.
        Assert.Equal((true, (int?)3, false), CombatLoadRules.CloneFloor(new int?[] { 3 }));
        Assert.Equal((true, (int?)3, false), CombatLoadRules.CloneFloor(new int?[] { 3, 3 }));
        // Deck cards with no floor (a starting deck's): the clone has none either.
        Assert.Equal((true, (int?)null, false), CombatLoadRules.CloneFloor(new int?[] { null }));
        Assert.Equal((false, (int?)null, true), CombatLoadRules.CloneFloor(new int?[] { 3, 9 }));
        Assert.Equal((false, (int?)null, true), CombatLoadRules.CloneFloor(new int?[] { null, 9 }));
        // A copy of a card that is not in the deck (a generated card's clone): nothing to go on, no gap.
        Assert.Equal((false, (int?)null, false), CombatLoadRules.CloneFloor(Array.Empty<int?>()));
    }

    [Fact]
    public void ALowerLevelDowngradesFirst()
    {
        Assert.Equal((false, true), CombatLoadRules.UpgradePlan(0, 1));
        Assert.Equal((false, false), CombatLoadRules.UpgradePlan(1, 1));
        // DampenPower downgraded an upgraded card (ST60VAQ1W5RV f45): down to 0, nothing to finalize.
        Assert.Equal((true, false), CombatLoadRules.UpgradePlan(1, 0));
        // A card upgraded twice that is at 1 now: down to 0, up to 1, finalized.
        Assert.Equal((true, true), CombatLoadRules.UpgradePlan(2, 1));
    }

    [Fact]
    public void DampenKeepsTheDeckLevelOfAnUnupgradedCard()
    {
        Assert.Equal(1, CombatLoadRules.DampenedLevel(upgraded: false, deckLevel: 1));
        Assert.Null(CombatLoadRules.DampenedLevel(upgraded: true, deckLevel: 1));
        Assert.Null(CombatLoadRules.DampenedLevel(upgraded: false, deckLevel: 0));
        // Made in the fight, no deck card: not known.
        Assert.Null(CombatLoadRules.DampenedLevel(upgraded: false, deckLevel: null));
    }

    [Fact]
    public void AnApplierIsThePlayerOrAMonster()
    {
        Assert.Equal((true, (int?)null), CombatLoadRules.Applier(JsonValue.Create("player")));
        // Hex's applier, the monster whose death ends it.
        Assert.Equal((false, (int?)4), CombatLoadRules.Applier(JsonValue.Create(4)));
        Assert.Equal((false, (int?)null), CombatLoadRules.Applier(JsonValue.Create("osty")));
        Assert.Equal((false, (int?)null), CombatLoadRules.Applier(null));
    }

    private sealed class Props
    {
        public int CurrentBlock { get; set; } = 1;
        private int IncreasedBlock { get; set; }
        public int Total => CurrentBlock + IncreasedBlock;
        public string Name { get; set; } = "";
    }

    [Fact]
    public void SavedPropsAreSetByName()
    {
        // Genetic Algorithm grown to 4 block (ST60VAQ1W5RV f45): its CurrentBlock and private IncreasedBlock.
        var p = new Props();
        var ints = JsonNode.Parse("""
            [{"name": "CurrentBlock", "value": 4}, {"name": "IncreasedBlock", "value": 3},
             {"name": "Total", "value": 1}, {"name": "Name", "value": 2}, {"name": "Missing", "value": 5}]
            """)!.AsArray();
        var missing = CombatLoadRules.SetIntProps(p, ints);
        Assert.Equal(4, p.CurrentBlock);
        Assert.Equal(7, p.Total);
        // No setter, not an int, no such property: each one a gap.
        Assert.Equal(new[] { "Total", "Name", "Missing" }, missing);
    }

    [Fact]
    public void AMonsterPairsByCombatIdBeforeItsPlace()
    {
        // L865GRZWSP5A floor 4 (§8.39): two Corpse Slugs, uids 2 and 3 (combat IDs 1 and 2); the first was killed and
        // already taken out by an earlier load. The survivor, combat ID 2, is the engine's uid 3, not the dead uid 2.
        var engine = new List<(string, int)> { ("CORPSESLUG", 2), ("CORPSESLUG", 3) };
        Assert.Equal(new int?[] { 1 }, CombatLoadRules.PairMonsters(new List<(string, uint?)> { ("CORPSESLUG", 2) }, engine));
        // Both still live (a first load past the kill): each its own, the dead one to be taken out.
        Assert.Equal(new int?[] { 0, 1 },
            CombatLoadRules.PairMonsters(new List<(string, uint?)> { ("CORPSESLUG", 1), ("CORPSESLUG", 2) }, engine));
    }

    [Fact]
    public void AMonsterWithoutAMatchingCombatIdPairsInOrder()
    {
        var engine = new List<(string, int)> { ("A", 2), ("B", 3), ("A", 4) };
        // No combat ID, or one that names no engine monster of its kind: the next unpaired one of its kind.
        Assert.Equal(new int?[] { 0, 1, 2 },
            CombatLoadRules.PairMonsters(new List<(string, uint?)> { ("A", null), ("B", 9), ("A", 7) }, engine));
        // One paired by combat ID is skipped by the others; a kind the engine lacks (spawned after the target) is null.
        Assert.Equal(new int?[] { 2, 0, null },
            CombatLoadRules.PairMonsters(new List<(string, uint?)> { ("A", 3), ("A", null), ("C", 4) }, engine));
        // The kind must match too.
        Assert.Equal(new int?[] { 1 }, CombatLoadRules.PairMonsters(new List<(string, uint?)> { ("B", 1) }, engine));
    }
}
