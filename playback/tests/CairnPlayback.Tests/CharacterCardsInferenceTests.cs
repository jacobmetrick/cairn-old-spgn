using CairnPlayback;
using MegaCrit.Sts2.Core.Random;
using Spgn;
using Xunit;
using static CairnPlayback.CharacterCardsInference;

/// <summary>
/// Character Cards' character when the recording leaves it out (<see cref="CharacterCardsInference"/>): the daily roll
/// and reading ahead in the tape. The game's models are not loaded here, so the roll uses <see cref="Pick2Good1Bad"/>,
/// a copy of <c>ModifierModel.Pick2Good1Bad</c> over the v0.111.0 to v0.114.0 lists, and card pools come from a small
/// table. The mod calls the game's own.
/// </summary>
[Collection("ModelIdCache")] // TapeRows swaps the game's net-ID cache (TapeIdScope)
public class CharacterCardsInferenceTests
{
    const string CC = ModifierId;

    // ModelDb.GoodModifiers, BadModifiers and the mutually exclusive set, v0.111.0 to v0.114.0 (decompiled).
    static readonly string[] Good = { "DRAFT", "SEALED_DECK", "HOARDER", "SPECIALIZED", "INSANITY", "ALL_STAR", "FLIGHT", "VINTAGE", "CHARACTER_CARDS" };
    static readonly string[] Bad = { "DEADLY_EVENTS", "CURSED_RUN", "BIG_GAME_HUNTER", "MIDAS", "MURDEROUS", "NIGHT_TERRORS", "TERMINAL" };
    static readonly string[] Exclusive = { "SEALED_DECK", "DRAFT", "INSANITY" };
    // ModelDb.AllCharacters; the Fool joined in v0.113.0.
    static readonly string[] Five = { "IRONCLAD", "SILENT", "REGENT", "NECROBINDER", "DEFECT" };
    static readonly string[] Six = { "IRONCLAD", "SILENT", "REGENT", "NECROBINDER", "DEFECT", "FOOL" };

    static IReadOnlyList<Rolled> Pick2Good1Bad(Rng rng, string[] all, params string[] players)
    {
        var good = Good.ToList();
        var characters = all.Except(players).ToList();
        if (characters.Count == 0) good.Remove("CHARACTER_CARDS");
        var list = new List<Rolled>();
        for (int i = 0; i < 2; i++)
        {
            string pick = rng.NextItem(good)!;
            list.Add(new Rolled("MODIFIER." + pick, pick == "CHARACTER_CARDS" ? "CHARACTER." + rng.NextItem(characters) : null));
            good.Remove(pick);
            if (Exclusive.Contains(pick)) good.RemoveAll(Exclusive.Contains);
        }
        list.Add(new Rolled("MODIFIER." + rng.NextItem(Bad)!, null));
        return list;
    }

    [Theory]
    [InlineData("25_11_2026_1P", "25_11_2026")]
    [InlineData("02_10_2026_2P", "02_10_2026")]
    [InlineData("1A8YABBLN28H", null)]
    [InlineData("31_02_2026_1P", null)]
    [InlineData("25_11", null)]
    public void DailyDateIsTheSeedsDatePart(string seed, string? date) => Assert.Equal(date, DailyDate(seed));

    /// <summary>
    /// 25_11_2026_1P (v0.114.0, Defect): its run-history file names the Regent. The roll gives the tape's modifiers, in
    /// order, and the Regent.
    /// </summary>
    [Fact]
    public void TheDailyRollGivesTheRegentFor25November()
    {
        var rolled = RollDaily("25_11_2026", rng => Pick2Good1Bad(rng, Six, "DEFECT"));
        var tape = new[] { CC, "MODIFIER.SEALED_DECK", "MODIFIER.CURSED_RUN" };
        Assert.Equal(tape, rolled.Select(r => r.Id));
        var guess = FromDailyRoll("25_11_2026", tape, rolled);
        Assert.Equal("CHARACTER.REGENT", guess.Character);
        Assert.Contains("daily of 25_11_2026", guess.Note);
    }

    /// <summary>The user's Character Cards dailies (tape headers): the roll gives each tape's modifier IDs, in order.</summary>
    [Theory]
    [InlineData("02_10_2026", "NECROBINDER", "CHARACTER_CARDS", "VINTAGE", "BIG_GAME_HUNTER")]
    [InlineData("10_10_2026", "SILENT", "CHARACTER_CARDS", "DRAFT", "BIG_GAME_HUNTER")]
    [InlineData("16_10_2026", "IRONCLAD", "FLIGHT", "CHARACTER_CARDS", "MIDAS")]
    [InlineData("22_10_2026", "DEFECT", "SPECIALIZED", "CHARACTER_CARDS", "NIGHT_TERRORS")]
    [InlineData("24_10_2026", "DEFECT", "SPECIALIZED", "CHARACTER_CARDS", "MIDAS")]
    [InlineData("27_09_2026", "REGENT", "SPECIALIZED", "CHARACTER_CARDS", "MURDEROUS")]
    [InlineData("30_09_2026", "SILENT", "CHARACTER_CARDS", "SEALED_DECK", "BIG_GAME_HUNTER")]
    public void TheDailyRollGivesTheV0111TapesModifiers(string date, string player, params string[] ids)
    {
        var tape = ids.Select(i => "MODIFIER." + i).ToList();
        var rolled = RollDaily(date, rng => Pick2Good1Bad(rng, Five, player));
        var guess = FromDailyRoll(date, tape, rolled);
        Assert.NotNull(guess.Character);
        Assert.NotEqual("CHARACTER." + player, guess.Character);
    }

    [Fact]
    public void ARollThatIsNotTheTapesGivesNoCharacter()
    {
        var rolled = RollDaily("25_11_2026", rng => Pick2Good1Bad(rng, Six, "DEFECT"));
        var guess = FromDailyRoll("25_11_2026", new[] { CC, "MODIFIER.DRAFT", "MODIFIER.CURSED_RUN" }, rolled);
        Assert.Null(guess.Character);
        Assert.Contains("not the tape's modifiers", guess.Note);
        // Same IDs in another order are another run.
        guess = FromDailyRoll("25_11_2026", new[] { "MODIFIER.SEALED_DECK", CC, "MODIFIER.CURSED_RUN" }, rolled);
        Assert.Null(guess.Character);
    }

    // ------------------------------------------------------------------------------------------ look-ahead

    /// <summary>Card pools for the look-ahead tests (null: colorless, curse, status, unknown).</summary>
    static readonly Dictionary<string, string> Pools = new()
    {
        ["CARD.REFINE_BLADE"] = "CHARACTER.REGENT",
        ["CARD.SOVEREIGN_BLADE"] = "CHARACTER.REGENT",
        ["CARD.SYNTHESIS"] = "CHARACTER.DEFECT",
        ["CARD.MACHINE_LEARNING"] = "CHARACTER.DEFECT",
        ["CARD.FOOTWORK"] = "CHARACTER.SILENT",
        ["CARD.BLOODLETTING"] = "CHARACTER.IRONCLAD",
    };
    static string? Pool(string card) => Pools.TryGetValue(card, out var c) ? c : null;
    static Offer O(string card, string owner = "CHARACTER.DEFECT") => new(card, owner, "test");

    [Fact]
    public void OneOtherCharactersCardsAreTheAnswer()
    {
        var guess = FromOffers(new[] { O("CARD.SYNTHESIS"), O("CARD.REFINE_BLADE"), O("CARD.MASTER_OF_STRATEGY"), O("CARD.MACHINE_LEARNING"), O("CARD.SOVEREIGN_BLADE") }, Pool);
        Assert.Equal("CHARACTER.REGENT", guess.Character);
        Assert.Contains("2 card(s)", guess.Note);
    }

    [Fact]
    public void OnlyTheirOwnOrColorlessCardsLeaveItOpen()
    {
        var guess = FromOffers(new[] { O("CARD.SYNTHESIS"), O("CARD.MASTER_OF_STRATEGY") }, Pool);
        Assert.Null(guess.Character);
        Assert.Contains("none of the 2", guess.Note);
    }

    [Fact]
    public void AnEarlyDeathLeavesItOpen()
    {
        var guess = FromOffers(Array.Empty<Offer>(), Pool);
        Assert.Null(guess.Character);
        Assert.Contains("no claimed card rewards", guess.Note);
    }

    [Fact]
    public void TwoOtherCharactersAreAmbiguous()
    {
        var guess = FromOffers(new[] { O("CARD.REFINE_BLADE"), O("CARD.FOOTWORK"), O("CARD.SOVEREIGN_BLADE") }, Pool);
        Assert.Null(guess.Character);
        Assert.Contains("more than one", guess.Note);
        Assert.Contains("CHARACTER.REGENT", guess.Note);
        Assert.Contains("CHARACTER.SILENT", guess.Note);
    }

    /// <summary>Co-op: a card is foreign to the player who took it, not to the run.</summary>
    [Fact]
    public void ACardIsForeignToItsTaker()
    {
        var guess = FromOffers(new[] { O("CARD.BLOODLETTING", "CHARACTER.IRONCLAD"), O("CARD.REFINE_BLADE", "CHARACTER.IRONCLAD"), O("CARD.SYNTHESIS") }, Pool);
        Assert.Equal("CHARACTER.REGENT", guess.Character);
    }

    /// <summary>
    /// 25_11_2026_1P's records: claimed card rewards include the Regent's Refine Blade, and nothing taken is from a third
    /// character's pool.
    /// </summary>
    [TapeFact("25_11_2026_1P")]
    public void ReadsAheadIn25November()
    {
        var tape = SpgnTape.Load(TestTapes.Path("25_11_2026_1P"));
        var offers = Offers(tape.Records, _ => "CHARACTER.DEFECT").ToList();
        Assert.Contains(offers, o => o.Card == "CARD.REFINE_BLADE" && o.Where.StartsWith("card reward"));
        Assert.DoesNotContain(offers, o => o.Card == "CARD.STRENGTH_POTION");
        Assert.Equal("CHARACTER.REGENT", FromOffers(offers, Pool).Character);
    }

    /// <summary>A Spirebird tape (no owners on claims): merchant character cards count too.</summary>
    [TapeFact("10_10_2026_1P")]
    public void ReadsClaimsAndMerchantCardsFromASpirebirdTape()
    {
        var tape = SpgnTape.Load(TestTapes.Path("10_10_2026_1P"));
        var offers = Offers(tape.Records, owner => owner == null ? "CHARACTER.SILENT" : null).ToList();
        Assert.Contains(offers, o => o.Card == "CARD.MACHINE_LEARNING");
        Assert.Contains(offers, o => o.Where.StartsWith("merchant"));
        // Skipped rewards and colorless merchant cards are not offers of the modifier.
        Assert.DoesNotContain(offers, o => o.Card == "CARD.MASTER_OF_STRATEGY");
        Assert.Equal("CHARACTER.DEFECT", FromOffers(offers, Pool).Character);
        // The daily roll agrees.
        var rolled = RollDaily("10_10_2026", rng => Pick2Good1Bad(rng, Five, "SILENT"));
        Assert.Equal("CHARACTER.DEFECT", rolled.Single(r => r.Id == CC).Character);
    }

    // ------------------------------------------------------------------------------------------ props

    [Fact]
    public void WithCharacterKeepsTheOtherSettings()
    {
        var p = new TapeModifierProps { Ints = new Dictionary<string, int> { ["N"] = 2 }, Omitted = new[] { "Cards" } };
        var q = WithCharacter(p, "CHARACTER.REGENT");
        Assert.Equal(2, q.Ints["N"]);
        Assert.Equal(new[] { "Cards" }, q.Omitted);
        Assert.Equal("CHARACTER.REGENT", q.ModelIds["CharacterModel"]);
        Assert.Equal("CHARACTER.REGENT", WithCharacter(null, "CHARACTER.REGENT").ModelIds["CharacterModel"]);
    }

    /// <summary>The header row carries the inferred character for seek by simulation.</summary>
    [TapeFact("25_11_2026_1P")]
    public void TheHeaderRowCarriesTheInferredCharacter()
    {
        var tape = SpgnTape.Load(TestTapes.Path("25_11_2026_1P"));
        Assert.Null(TapeRows.HeaderOf(tape, "t.spgn")["modifier_props"]);
        var props = new TapeModifierProps?[] { WithCharacter(null, "CHARACTER.REGENT"), null, null };
        var row = (List<Dictionary<string, object?>?>)TapeRows.HeaderOf(tape, "t.spgn", props)["modifier_props"]!;
        Assert.Equal(3, row.Count);
        var ids = (IReadOnlyDictionary<string, string>)row[0]!["model_ids"]!;
        Assert.Equal("CHARACTER.REGENT", ids["CharacterModel"]);
        Assert.Null(row[1]);
        Assert.Contains("\"CharacterModel\":\"CHARACTER.REGENT\"", TapeRows.ToJsonl(tape, "t.spgn", modifierProps: props).Split('\n')[0]);
    }
}
