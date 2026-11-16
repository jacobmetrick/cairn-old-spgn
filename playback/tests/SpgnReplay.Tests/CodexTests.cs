using Spgn;
using Spgn.Codex;
using Xunit;

/// <summary>
/// The Spire Codex importer, checked against the .spgn tape of the same run (YZG7Z1T6S8HN: The Fool, A5,
/// v0.113.1, 28 floors, one save and quit on the floor-13 rewards screen). Both recorders ran side by side, so
/// every decision should appear in both, in the same order.
/// </summary>
public class CodexTests
{
    private const string Seed = "YZG7Z1T6S8HN";

    private static ReplayScript Codex() => CodexScript.Build(CodexJournal.Load(TestTapes.CodexPath(Seed)));

    private static ReplayScript Spgn() => ReplayScript.Build(SpgnTape.Load(TestTapes.Path(Seed)));

    private static List<CodexRecord> Live(ReplayScript script, params CodexOp[] ops) =>
        script.Steps.Where(s => s.Role is not (StepRole.Discarded or StepRole.ResumeEcho))
            .Select(s => s.Record).OfType<CodexRecord>().Where(r => ops.Contains(r.Op)).ToList();

    private static List<T> LiveSpgn<T>(ReplayScript script, Func<T, bool>? filter = null) where T : TapeRecord =>
        script.Steps.Where(s => s.Role is not (StepRole.Discarded or StepRole.ResumeEcho or StepRole.Info))
            .Select(s => s.Record).OfType<T>().Where(r => filter?.Invoke(r) ?? true).ToList();

    [CodexFact(Seed)]
    public void HeaderDescribesTheRun()
    {
        var source = Codex().Source;
        Assert.Equal("codex", source.Format);
        Assert.Equal(Seed, source.Seed);
        Assert.Equal("v0.113.1", source.GameVersion);
        Assert.Equal("d09d48e5", source.GitCommit);
        Assert.Equal(new[] { "CHARACTER.FOOL" }, source.Characters);
        Assert.Equal(5, source.Ascension);
        Assert.Equal("standard", source.GameModeName);
        Assert.Empty(source.Modifiers);
        Assert.Equal("death", source.Result);
    }

    [CodexFact(Seed)]
    public void InputCountsMatchTheSpgnTape()
    {
        var codex = Codex();
        var spgn = Spgn();
        int Actions(string type) => LiveSpgn<ActionRecord>(spgn, a => a.TypeName == type).Count;
        Assert.Equal(Actions("NetVoteForMapCoordAction"), Live(codex, CodexOp.MapVote).Count);
        Assert.Equal(Actions("NetPlayCardAction"), Live(codex, CodexOp.PlayCard).Count);
        Assert.Equal(Actions("NetEndPlayerTurnAction"), Live(codex, CodexOp.EndTurn).Count);
        Assert.Equal(Actions("NetUsePotionAction"), Live(codex, CodexOp.UsePotion).Count);
        Assert.Equal(Actions("NetPickRelicAction"), Live(codex, CodexOp.TreasurePick).Count);
        Assert.Equal(Actions("NetVoteToMoveToNextActAction"), Live(codex, CodexOp.NextAct).Count);
        Assert.Equal(240, Live(codex, CodexOp.PlayCard).Count);
        Assert.Empty(Live(codex, CodexOp.Unsupported));
    }

    [CodexFact(Seed)]
    public void CheckpointCountsMatchTheSpgnTape()
    {
        var codex = Codex();
        var spgn = Spgn();
        int Boundaries(BoundaryType type) => LiveSpgn<BoundaryRecord>(spgn, b => b.Type == type).Count;
        Assert.Equal(Boundaries(BoundaryType.RoomEnter), Live(codex, CodexOp.RoomEnter).Count);
        Assert.Equal(Boundaries(BoundaryType.CombatStart), Live(codex, CodexOp.CombatStart).Count);
        Assert.Equal(Boundaries(BoundaryType.TurnStart), Live(codex, CodexOp.TurnStart).Count);
        Assert.Equal(Boundaries(BoundaryType.CombatEnd), Live(codex, CodexOp.CombatEnd).Count);
    }

    [CodexFact(Seed)]
    public void EventAndRestOptionsMatchInOrder()
    {
        var codex = Codex();
        var spgn = Spgn();
        Assert.Equal(
            LiveSpgn<AuxRecord>(spgn, a => a.AuxType == AuxRecord.EventOption).Select(a => a.Data2Text!.Split('|')[0]),
            Live(codex, CodexOp.EventOption).Select(r => r.Text));
        Assert.Equal(
            LiveSpgn<AuxRecord>(spgn, a => a.AuxType == AuxRecord.RestOption).Select(a => a.DataText),
            Live(codex, CodexOp.RestOption).Select(r => r.Text));
    }

    [CodexFact(Seed)]
    public void RewardClaimsMatchInOrder()
    {
        var codex = Codex();
        var spgn = Spgn();
        var expected = LiveSpgn<RewardClaimRecord>(spgn, c => c.Type != RewardType.Card && !c.Skipped)
            .Select(c => $"{c.Type} {(c.Type == RewardType.SpecialCard ? null : c.Model)}");
        Assert.Equal(expected, Live(codex, CodexOp.ClaimReward).Select(r => $"{r.Text} {r.Model}"));
    }

    [CodexFact(Seed)]
    public void CardRewardIndexesMatchTheSpgnChoices()
    {
        var codex = Codex();
        var spgn = Spgn();
        var steps = spgn.Steps.ToList();
        // Card reward choices on the tape are index choices followed by the card claim, or by a skip after the map vote.
        var spgnPicks = steps.Select((s, i) => (s, i))
            .Where(x => x.s.Role == StepRole.Choice && x.s.Record is ChoiceRecord { Indexes: { } }
                && steps.Skip(x.i + 1).Take(4).Any(n => n.Record is RewardClaimRecord { Type: RewardType.Card }))
            .Select(x => ((ChoiceRecord)x.s.Record).Indexes![0]).ToList();
        var codexPicks = Live(codex, CodexOp.CardReward).Select(r => r.Indexes![0]).ToList();
        Assert.Equal(new[] { 2, 1, 2, 2, 1, 0, 3, 0, 1, 2, 3, 2, 3 }, codexPicks);
        Assert.Equal(spgnPicks, codexPicks);
    }

    [CodexFact(Seed)]
    public void DeckChecksumAtEachCombatStartMatchesTheSpgnTape()
    {
        var codex = Live(Codex(), CodexOp.CombatStart);
        var spgn = LiveSpgn<BoundaryRecord>(Spgn(), b => b.Type == BoundaryType.CombatStart);
        Assert.Equal(spgn.Count, codex.Count);
        Assert.Equal(2373785916u, codex[^1].DeckCrc);
        int compared = 0;
        for (int i = 0; i < codex.Count; i++)
        {
            Assert.Equal(spgn[i].Data, codex[i].Model);
            if (spgn[i].State?.DeckCrc is { } crc) { Assert.Equal(crc, codex[i].DeckCrc); compared++; }
        }
        Assert.Equal(codex.Count, compared);
    }

    // RunRngType and PlayerRngType in v0.113 order, in Spire Codex's snake-case names.
    private static readonly string[] RunRng = { "up_front", "shuffle", "unknown_map_point", "combat_card_generation", "combat_potion_generation",
        "combat_card_selection", "combat_energy_costs", "combat_targets", "monster_ai", "niche", "combat_orbs", "treasure_room_relics" };
    private static readonly string[] PlayerRng = { "player_rewards", "player_shops", "player_transformations", "player_non_combat_generation" };

    /// <summary>
    /// The two recorders capture combat-start RNG counters at slightly different moments. They agree at 13 of 14
    /// combats; at the floor-27 Exoskeletons the journal's monster_ai counter is one higher. The in-game check
    /// compares the journal with the game's combat-set-up event (where the .spgn tape captures), so it will report
    /// that one as a divergence even when the replay is faithful.
    /// </summary>
    [CodexFact(Seed)]
    public void CombatStartRngMatchesTheSpgnTapeExceptOneCaptureTimingDifference()
    {
        var codex = Live(Codex(), CodexOp.CombatStart);
        var spgn = LiveSpgn<BoundaryRecord>(Spgn(), b => b.Type == BoundaryType.CombatStart);
        var diffs = new List<string>();
        for (int i = 0; i < codex.Count; i++)
        {
            var rng = codex[i].Rng!;
            foreach (var (key, value) in spgn[i].RunRng!)
                if (rng[RunRng[key]] != value) diffs.Add($"{codex[i].Model} {RunRng[key]} codex {rng[RunRng[key]]} spgn {value}");
            foreach (var (key, value) in spgn[i].PlayerRng!.Values.Single())
                if (rng[PlayerRng[key]] != value) diffs.Add($"{codex[i].Model} {PlayerRng[key]} codex {rng[PlayerRng[key]]} spgn {value}");
        }
        Assert.Equal(new[] { "ENCOUNTER.EXOSKELETONS_NORMAL monster_ai codex 7 spgn 6" }, diffs);
    }

    [CodexFact(Seed)]
    public void SaveAndQuitOnTheRewardsScreenUndoesOnlyTheClaims()
    {
        var steps = Codex().Steps.ToList();
        var discarded = steps.Where(s => s.Role == StepRole.Discarded).Select(s => ((CodexRecord)s.Record).Line).ToList();
        // The two claims before quitting (gold and Eternal Feather) and their decisions; the combat itself stays.
        Assert.Equal(new[] { "decision", "resolve", "decision", "resolve", "end" }, discarded.Select(l => l.Type));
        Assert.True(discarded.All(l => l.Number > 733 && l.Number <= 742));
        var floor13 = steps.Where(s => s.Role != StepRole.Discarded && s.Record is CodexRecord { Floor: 13 }).Select(s => (CodexRecord)s.Record).ToList();
        Assert.Contains(floor13, r => r.Op == CodexOp.PlayCard);
        Assert.Equal(new[] { "Gold ", "Relic RELIC.ETERNAL_FEATHER" }, floor13.Where(r => r.Op == CodexOp.ClaimReward).Select(r => $"{r.Text} {r.Model}"));
    }

    /// <summary>
    /// The same save and quit on the .spgn tape: the game saves when a combat ends, so only the records after the
    /// floor-13 combat end were undone. Before 0.4.0 the whole combat was marked discarded.
    /// </summary>
    [CodexFact(Seed)]
    public void SpgnSaveAndQuitAfterCombatEndKeepsTheCombat()
    {
        var steps = Spgn().Steps.ToList();
        int session = steps.FindIndex(s => s.Record is SessionRecord);
        int combatEnd = steps.FindLastIndex(session, s => s.Record is BoundaryRecord { Type: BoundaryType.CombatEnd });
        Assert.True(combatEnd > 0);
        Assert.All(steps.Skip(combatEnd + 1).Take(session - combatEnd - 1), s => Assert.Equal(StepRole.Discarded, s.Role));
        Assert.DoesNotContain(steps.Take(combatEnd), s => s.Role == StepRole.Discarded);
    }

    // ---------------------------------------------------------------- 5N4GN1NF8L8Y: Blitz, Sealed Deck, three acts

    private const string Blitz = "5N4GN1NF8L8Y";

    private static ReplayScript BlitzCodex() => CodexScript.Build(CodexJournal.Load(TestTapes.CodexPath(Blitz)));

    private static ReplayScript BlitzSpgn() => ReplayScript.Build(SpgnTape.Load(TestTapes.Path(Blitz)));

    [CodexFact(Blitz)]
    public void BlitzInputsMatchTheSpgnTape()
    {
        var codex = BlitzCodex();
        var spgn = BlitzSpgn();
        Assert.Equal("blitz", codex.Source.GameModeName);
        Assert.Equal(new[] { "MODIFIER.SEALED_DECK" }, codex.Source.Modifiers);
        int Actions(string type) => LiveSpgn<ActionRecord>(spgn, a => a.TypeName == type).Count;
        Assert.Equal(Actions("NetVoteForMapCoordAction"), Live(codex, CodexOp.MapVote).Count);
        Assert.Equal(Actions("NetPlayCardAction"), Live(codex, CodexOp.PlayCard).Count);
        Assert.Equal(Actions("NetEndPlayerTurnAction"), Live(codex, CodexOp.EndTurn).Count);
        Assert.Equal(Actions("NetUsePotionAction"), Live(codex, CodexOp.UsePotion).Count);
        Assert.Equal(Actions("NetDiscardPotionGameAction"), Live(codex, CodexOp.DiscardPotion).Count);
        Assert.Equal(Actions("NetPickRelicAction"), Live(codex, CodexOp.TreasurePick).Count);
        Assert.Equal(Actions("NetVoteToMoveToNextActAction"), Live(codex, CodexOp.NextAct).Count);
        Assert.Equal(
            LiveSpgn<AuxRecord>(spgn, a => a.AuxType == AuxRecord.EventOption).Select(a => a.Data2Text!.Split('|')[0]),
            Live(codex, CodexOp.EventOption).Select(r => r.Text));
    }

    /// <summary>In Blitz the next act starts in its ancient's room: no map room and no map vote.</summary>
    [CodexFact(Blitz)]
    public void BlitzActChangeHasNoMapVote()
    {
        var steps = BlitzCodex().Steps.Select(s => s.Record).OfType<CodexRecord>().ToList();
        foreach (int i in Enumerable.Range(0, steps.Count).Where(i => steps[i].Op == CodexOp.NextAct))
        {
            var next = steps.Skip(i + 1).First(r => r.Op is CodexOp.MapVote or CodexOp.RoomEnter);
            Assert.Equal(CodexOp.RoomEnter, next.Op);
            Assert.Equal("event", next.Text);
        }
    }

    /// <summary>
    /// Both recorders write a Blitz purchase after what it led to; the scripts move each purchase first. The tape
    /// names the entry type, so it can be bought; the journal does not, so those steps ask for a hand purchase.
    /// </summary>
    [CodexFact(Blitz)]
    public void BlitzPurchasesComeBeforeTheirRewards()
    {
        var spgn = BlitzSpgn().Steps.Where(s => s.Role != StepRole.Info && s.Record is not ChecksumRecord).Select(s => s.Record).ToList();
        int room = spgn.FindIndex(r => r is BoundaryRecord { Type: BoundaryType.RoomEnter, TotalFloor: 4 });
        var floor4 = spgn.Skip(room + 1).TakeWhile(r => r is not ActionRecord).Select(r => r switch
        {
            AuxRecord a => "buy " + ReplayScript.BlitzEntryType(a),
            ChoiceRecord => "choice",
            RewardClaimRecord c => "claim " + c.Model,
            _ => r.Describe(),
        });
        Assert.Equal(new[]
        {
            "buy BlitzMerchantUpgradedRareCardEntry",
            "buy BlitzMerchantColorlessCardRewardEntry", "choice", "claim CARD.PRODUCTION",
            "buy BlitzMerchantRelicEntry", "claim RELIC.ANCHOR",
        }, floor4);
        Assert.Equal(9, BlitzSpgn().Steps.Count(s => s.Role == StepRole.Input && ReplayScript.IsBlitzPurchase(s.Record)));

        var codex = Live(BlitzCodex(), CodexOp.ShopBuy, CodexOp.CardReward, CodexOp.ClaimReward)
            .Where(r => r.Floor == 4).Select(r => r.Op.ToString()).ToList();
        Assert.Equal(new[] { "ShopBuy", "ShopBuy", "CardReward", "ShopBuy", "ClaimReward" }, codex);
        // Every Blitz entry costs 0, so matching by price cannot tell them apart; the replay asks for a hand purchase.
        Assert.All(Live(BlitzCodex(), CodexOp.ShopBuy), r => Assert.Equal(0, r.Price));
        Assert.Equal(9, Live(BlitzCodex(), CodexOp.ShopBuy).Count);
    }

    // ---------------------------------------------------------------- 3MJEV8H4U1DM: standard, Sealed Deck, won after the Architect

    private const string Win = "3MJEV8H4U1DM";

    private static ReplayScript WinCodex() => CodexScript.Build(CodexJournal.Load(TestTapes.CodexPath(Win)));

    private static ReplayScript WinSpgn() => ReplayScript.Build(SpgnTape.Load(TestTapes.Path(Win)));

    [CodexFact(Win)]
    public void WonRunInputsMatchTheSpgnTape()
    {
        var codex = WinCodex();
        var spgn = WinSpgn();
        Assert.Equal("victory", codex.Source.Result);
        int Actions(string type) => LiveSpgn<ActionRecord>(spgn, a => a.TypeName == type).Count;
        Assert.Equal(Actions("NetVoteForMapCoordAction"), Live(codex, CodexOp.MapVote).Count);
        Assert.Equal(Actions("NetVoteToMoveToNextActAction"), Live(codex, CodexOp.NextAct).Count);
        Assert.Equal(Actions("NetPlayCardAction"), Live(codex, CodexOp.PlayCard).Count);
        Assert.Equal(Actions("NetEndPlayerTurnAction"), Live(codex, CodexOp.EndTurn).Count);
        Assert.Equal(Actions("NetUsePotionAction"), Live(codex, CodexOp.UsePotion).Count);
        Assert.Equal(Actions("NetDiscardPotionGameAction"), Live(codex, CodexOp.DiscardPotion).Count);
        Assert.Equal(Actions("NetPickRelicAction"), Live(codex, CodexOp.TreasurePick).Count);
        Assert.Empty(Live(codex, CodexOp.Unsupported));
        // The final exit after the Architect is not a save and quit, so its dialogue choices are kept.
        Assert.DoesNotContain(codex.Steps, s => s.Role == StepRole.Discarded);
        Assert.Equal(
            LiveSpgn<AuxRecord>(spgn, a => a.AuxType == AuxRecord.EventOption).Select(a => a.Data2Text!.Split('|')[0]),
            Live(codex, CodexOp.EventOption).Select(r => r.Text));
    }

    /// <summary>The journal records only the price of a normal shop purchase; it matches the tape's ShopBuy prices.</summary>
    [CodexFact(Win)]
    public void ShopBuyPricesMatchTheSpgnTape()
    {
        var tape = LiveSpgn<ShopBuyRecord>(WinSpgn()).Select(b => b.Price).ToList();
        Assert.Equal(new int?[] { 158, 154, 201, 127, 57 }, tape);
        Assert.Equal(tape, Live(WinCodex(), CodexOp.ShopBuy).Select(r => r.Price));
    }

    [CodexFact(Seed)]
    public void PlaysAndPotionsResolveToTheirTargets()
    {
        var codex = Codex();
        var plays = Live(codex, CodexOp.PlayCard);
        Assert.All(plays, p => Assert.StartsWith("CARD.", p.Model));
        Assert.Equal(123, plays.Count(p => p.Target != null));
        // Deck-copied plays carry the deck position they came from; cards made in combat do not.
        Assert.Contains(plays, p => p.DeckIndex != null);
        Assert.Contains(plays, p => p.DeckIndex == null && p.Model == "CARD.DEEP_STRETCH");
        var potions = Live(codex, CodexOp.UsePotion);
        Assert.Equal(new[] { "POTION.SKILL_POTION", "POTION.EXPLOSIVE_AMPOULE", "POTION.ENTROPIC_BREW", "POTION.FIRE_POTION",
            "POTION.BLESSING_OF_THE_FORGE", "POTION.FIRE_POTION", "POTION.SWIFT_POTION", "POTION.MAZALETHS_GIFT", "POTION.FIRE_POTION" },
            potions.Select(p => p.Model));
        Assert.Equal(new[] { "MONSTER.PHANTASMAL_GARDENER", "MONSTER.LAGAVULIN_MATRIARCH", "MONSTER.ENTOMANCER" },
            potions.Where(p => p.Target != null).Select(p => p.Target!.Value.ModelId));
    }
}
