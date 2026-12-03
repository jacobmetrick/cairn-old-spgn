using Spgn;
using Spgn.Codex;
using Xunit;

/// <summary>
/// Spire Codex <c>replay_version</c> 9 journals (Spire Codex mod v1.4.1), checked against the .spgn tape of the same
/// run (both recorders ran side by side). v9 names the shop entry on buy rows and writes a buy_start row before the
/// rewards a purchase opens.
/// </summary>
public class CodexV9Tests
{
    /// <summary>The Defect, A1, Sealed Deck, v0.114.0, won; shop buys of cards, relics and a card removal.</summary>
    private const string Standard = "N5WQALPVD6BR";

    /// <summary>The Necrobinder, A1, Sealed Deck, v0.114.0, won; Lord's Parasol buys two whole shops.</summary>
    private const string Parasol = "9LJM56441HVB";

    /// <summary>The Necrobinder, A0, Blitz, v0.113.1, won; nine Blitz merchant buys.</summary>
    private const string Blitz = "G07J6XLRCB8N";

    private static ReplayScript Codex(string seed) => CodexScript.Build(CodexJournal.Load(TestTapes.CodexPath(seed)));

    private static ReplayScript Spgn(string seed) => ReplayScript.Build(SpgnTape.Load(TestTapes.Path(seed)));

    private static List<CodexRecord> Live(ReplayScript script, params CodexOp[] ops) =>
        script.Steps.Where(s => s.Role is not (StepRole.Discarded or StepRole.ResumeEcho))
            .Select(s => s.Record).OfType<CodexRecord>().Where(r => ops.Contains(r.Op)).ToList();

    private static List<T> LiveSpgn<T>(ReplayScript script, Func<T, bool>? filter = null) where T : TapeRecord =>
        script.Steps.Where(s => s.Role is not (StepRole.Discarded or StepRole.ResumeEcho or StepRole.Info))
            .Select(s => s.Record).OfType<T>().Where(r => filter?.Invoke(r) ?? true).ToList();

    [CodexFact(Standard)]
    public void HeaderDescribesTheRun()
    {
        var journal = CodexJournal.Load(TestTapes.CodexPath(Standard));
        Assert.Equal(9, journal.ReplayVersion);
        var source = CodexScript.Build(journal).Source;
        Assert.Equal(Standard, source.Seed);
        Assert.Equal("v0.114.0", source.GameVersion);
        Assert.Equal("a7b9a9c0", source.GitCommit);
        Assert.Equal(new[] { "CHARACTER.DEFECT" }, source.Characters);
        Assert.Equal(1, source.Ascension);
        Assert.Equal(new[] { "MODIFIER.SEALED_DECK" }, source.Modifiers);
        Assert.Equal("victory", source.Result);
        Assert.False(source.Multiplayer);
    }

    [CodexFact(Standard)]
    public void InputsMatchTheSpgnTape() => AssertInputsMatch(Standard);

    [CodexFact(Parasol)]
    public void ParasolRunInputsMatchTheSpgnTape() => AssertInputsMatch(Parasol);

    [CodexFact(Blitz)]
    public void BlitzRunInputsMatchTheSpgnTape() => AssertInputsMatch(Blitz);

    /// <summary>
    /// Every single-player v9 journal in <c>tapes/</c> that has the .spgn tape of the same run beside it: input counts
    /// per type agree. Copy more pairs into <c>tapes/</c> to widen it.
    /// </summary>
    [Fact]
    public void EveryPairedV9JournalMatchesItsTape()
    {
        if (TestTapes.Directory.Length == 0) return;
        var problems = new List<string>();
        int checkedPairs = 0;
        foreach (string path in Directory.GetFiles(TestTapes.Directory, "*.jsonl"))
        {
            CodexJournal journal;
            try { journal = CodexJournal.Load(path); }
            catch (NotSupportedException) { continue; } // v10 co-op journals copied for other tests
            if (journal.ReplayVersion != 9 || journal.PlayerCount > 1 || TestTapes.Find(journal.Seed) is not { } tapePath) continue;
            checkedPairs++;
            var codex = CodexScript.Build(journal);
            var spgn = ReplayScript.Build(SpgnTape.Load(tapePath));
            int Actions(string type) => LiveSpgn<ActionRecord>(spgn, a => a.TypeName == type).Count;
            void Same(string what, int tape, int journalCount)
            {
                if (tape != journalCount) problems.Add($"{journal.Seed}: {what} tape {tape}, journal {journalCount}");
            }
            Same("map votes", Actions("NetVoteForMapCoordAction"), Live(codex, CodexOp.MapVote).Count);
            Same("next act", Actions("NetVoteToMoveToNextActAction"), Live(codex, CodexOp.NextAct).Count);
            Same("plays", Actions("NetPlayCardAction"), Live(codex, CodexOp.PlayCard).Count);
            // A combat won by end-of-turn effects has no end_turn row unless a Lightning orb shows it; the replayer
            // ends the turn at such a combat end (InPlayerTurn) when the game is still on the player's turn.
            int endTurns = Actions("NetEndPlayerTurnAction"), journalEnds = Live(codex, CodexOp.EndTurn).Count;
            int open = Live(codex, CodexOp.CombatEnd).Count(r => r.InPlayerTurn);
            if (journalEnds > endTurns || journalEnds + open < endTurns)
                problems.Add($"{journal.Seed}: end turns tape {endTurns}, journal {journalEnds} (+ up to {open} at combat ends)");
            Same("potions", Actions("NetUsePotionAction"), Live(codex, CodexOp.UsePotion).Count);
            Same("discards", Actions("NetDiscardPotionGameAction"), Live(codex, CodexOp.DiscardPotion).Count);
            Same("treasure", Actions("NetPickRelicAction"), Live(codex, CodexOp.TreasurePick).Count);
            Same("event options", LiveSpgn<AuxRecord>(spgn, a => a.AuxType == AuxRecord.EventOption).Count, Live(codex, CodexOp.EventOption).Count);
            Same("unsupported", 0, Live(codex, CodexOp.Unsupported).Count);
            // The tape's Lord's Parasol purchases (price 0 after a merchant room entry) are the journal's ignore_cost buys.
            Same("shop buys", LiveSpgn<ShopBuyRecord>(spgn, b => true).Count(b => spgn.Steps.Any(s => s.Record == b && s.Role == StepRole.Input)),
                Live(codex, CodexOp.ShopBuy).Count(r => r.Text is not null && !r.Text.StartsWith("blitz")));
            Same("Lord's Parasol buys",
                spgn.Steps.Count(s => s.Role == StepRole.Expected && s.Record is ShopBuyRecord),
                Live(codex, CodexOp.Note).Count(r => r.Text?.StartsWith("bought by Lord's Parasol") == true));
        }
        Assert.True(problems.Count == 0, $"{problems.Count} differences over {checkedPairs} pairs:\n" + string.Join("\n", problems));
    }

    private static void AssertInputsMatch(string seed)
    {
        var codex = Codex(seed);
        var spgn = Spgn(seed);
        int Actions(string type) => LiveSpgn<ActionRecord>(spgn, a => a.TypeName == type).Count;
        Assert.Equal(Actions("NetVoteForMapCoordAction"), Live(codex, CodexOp.MapVote).Count);
        Assert.Equal(Actions("NetVoteToMoveToNextActAction"), Live(codex, CodexOp.NextAct).Count);
        Assert.Equal(Actions("NetPlayCardAction"), Live(codex, CodexOp.PlayCard).Count);
        Assert.Equal(Actions("NetEndPlayerTurnAction"), Live(codex, CodexOp.EndTurn).Count);
        Assert.Equal(Actions("NetUsePotionAction"), Live(codex, CodexOp.UsePotion).Count);
        Assert.Equal(Actions("NetDiscardPotionGameAction"), Live(codex, CodexOp.DiscardPotion).Count);
        Assert.Equal(Actions("NetPickRelicAction"), Live(codex, CodexOp.TreasurePick).Count);
        Assert.Empty(Live(codex, CodexOp.Unsupported));
        Assert.Equal(
            LiveSpgn<AuxRecord>(spgn, a => a.AuxType == AuxRecord.EventOption).Select(a => a.Data2Text!.Split('|')[0]),
            Live(codex, CodexOp.EventOption).Select(r => r.Text));
    }

    /// <summary>Every v9 purchase names its entry, and model, kind and price agree with the tape's ShopBuy records.</summary>
    [CodexFact(Standard)]
    public void ShopBuysNameTheEntryTheTapeBought()
    {
        var tape = LiveSpgn<ShopBuyRecord>(Spgn(Standard));
        var codex = Live(Codex(Standard), CodexOp.ShopBuy);
        Assert.Equal(6, codex.Count);
        Assert.All(codex, r => Assert.NotNull(r.EntryId));
        Assert.All(codex, r => Assert.NotNull(r.EntryClass));
        Assert.Equal(tape.Select(b => b.Price), codex.Select(r => r.Price));
        Assert.Equal(tape.Select(b => string.IsNullOrEmpty(b.Model) ? null : b.Model), codex.Select(r => r.Model));
        Assert.Equal(tape.Select(b => b.EntryKind switch
        {
            ShopEntryKind.CharacterCard or ShopEntryKind.ColorlessCard => "card",
            ShopEntryKind.Relic => "relic",
            ShopEntryKind.Potion => "potion",
            _ => "removal_service",
        }), codex.Select(r => r.Text));
        // Relic slots are the inventory's relic list on both; the removal has none in the journal.
        foreach (var (t, c) in tape.Zip(codex).Where(p => p.First.EntryKind == ShopEntryKind.Relic))
            Assert.Equal(t.Slot, c.Slot);
        Assert.Null(codex.Single(r => r.Text == "removal_service").Slot);
    }

    /// <summary>
    /// A card removal is bought at its buy_start, before the deck selection it opens; the buy row itself is written
    /// after the removal.
    /// </summary>
    [CodexFact(Standard)]
    public void CardRemovalComesBeforeItsDeckSelection()
    {
        var steps = Live(Codex(Standard), CodexOp.ShopBuy, CodexOp.DeckSelect, CodexOp.MapVote);
        int buy = steps.FindIndex(r => r.Op == CodexOp.ShopBuy && r.Text == "removal_service");
        Assert.Equal(CodexOp.DeckSelect, steps[buy + 1].Op);
        Assert.Contains("remove", steps[buy + 1].Line.Str("decision_type"));
    }

    /// <summary>
    /// Lord's Parasol buys the whole shop by itself (ignore_cost on buy_start). Those buys are notes, not inputs; the
    /// tape records them as ShopBuy records at price 0, in the same order.
    /// </summary>
    [CodexFact(Parasol)]
    public void LordsParasolBuysAreNotDriven()
    {
        var tape = LiveSpgn<ShopBuyRecord>(Spgn(Parasol));
        var script = Codex(Parasol);
        var buys = script.Steps.Select(s => s.Record).OfType<CodexRecord>()
            .Where(r => r.Line.Type == "buy").ToList();
        Assert.Equal(tape.Count, buys.Count);
        Assert.Equal(22, buys.Count(r => r.Op == CodexOp.Note));
        Assert.All(buys.Where(r => r.Op == CodexOp.Note), r => Assert.StartsWith("bought by Lord's Parasol", r.Text));
        Assert.Equal(tape.Select(b => b.Price == 0), buys.Select(r => r.Op == CodexOp.Note));
        var models = buys.Select(r => r.Line.Str("id") is { } id ? id : "");
        Assert.Equal(tape.Select(b => (b.Model ?? "").Split('.').Last()), models);
        Assert.Equal(5, Live(script, CodexOp.ShopBuy).Count);
    }

    /// <summary>
    /// The .spgn script makes the same 22 Parasol purchases game-driven (Expected) and keeps the player's 5 buys and
    /// the Parasol card removals' deck selections.
    /// </summary>
    [CodexFact(Parasol)]
    public void SpgnScriptLeavesLordsParasolBuysToTheGame()
    {
        var steps = Spgn(Parasol).Steps;
        var buys = steps.Where(s => s.Record is ShopBuyRecord).ToList();
        var auto = buys.Where(s => s.Role == StepRole.Expected).Select(s => (ShopBuyRecord)s.Record).ToList();
        Assert.Equal(22, auto.Count);
        Assert.All(auto, b => Assert.Equal(0, b.Price));
        Assert.Equal(2, auto.Count(b => b.EntryKind == ShopEntryKind.CardRemoval));
        Assert.Equal(new int?[] { 157, 245, 205, 50, 48 },
            buys.Where(s => s.Role == StepRole.Input).Select(s => ((ShopBuyRecord)s.Record).Price));
        Assert.Equal(StepRole.Choice, steps.First(s => s.Record.Index == 1630).Role);
    }

    /// <summary>
    /// Blitz offers all cost 0; v9 names each one, so the replay no longer pauses for a hand purchase. Each buy comes
    /// before the reward it opens, as on the tape.
    /// </summary>
    [CodexFact(Blitz)]
    public void BlitzBuysNameTheirOfferAndComeFirst()
    {
        var spgn = Spgn(Blitz);
        var codex = Codex(Blitz);
        Assert.Equal("blitz", codex.Source.GameModeName);
        var tapeTypes = spgn.Steps.Where(s => s.Role == StepRole.Input && ReplayScript.IsBlitzPurchase(s.Record))
            .Select(s => ReplayScript.BlitzEntryType(s.Record)).ToList();
        var buys = Live(codex, CodexOp.ShopBuy);
        Assert.Equal(9, buys.Count);
        Assert.Equal(tapeTypes, buys.Select(r => r.EntryClass));
        Assert.All(buys, r => Assert.NotNull(r.EntryId));
        Assert.All(buys, r => Assert.NotNull(r.Slot));

        var floor4 = Live(codex, CodexOp.ShopBuy, CodexOp.CardReward, CodexOp.ClaimReward)
            .Where(r => r.Floor == 4).Select(r => r.Op.ToString());
        Assert.Equal(new[]
        {
            "ShopBuy", "ClaimReward",
            "ShopBuy", "ClaimReward", "ClaimReward",
            "ShopBuy", "CardReward", "CardReward",
        }, floor4);
        // The Card Enchant offer opens a deck selection, which follows it.
        var withSelects = Live(codex, CodexOp.ShopBuy, CodexOp.DeckSelect);
        int enchant = withSelects.FindIndex(r => r.EntryClass == "BlitzMerchantCardEnchantEntry");
        Assert.Equal(CodexOp.DeckSelect, withSelects[enchant + 1].Op);
    }

    // ---------------------------------------------------------------- versions and player count (synthetic headers)

    private static string WriteJournal(string header)
    {
        string path = Path.Combine(Path.GetTempPath(), $"cairn-playback-test-{Guid.NewGuid():N}.jsonl");
        File.WriteAllText(path, header + "\n");
        return path;
    }

    [Theory]
    [InlineData(7)]
    [InlineData(11)]
    public void OtherVersionsAreRejected(int version)
    {
        string path = WriteJournal($$"""{"t":"header","s":0,"replay_version":{{version}},"seed":"TEST","player_count":1}""");
        try
        {
            var ex = Assert.Throws<NotSupportedException>(() => CodexJournal.Load(path));
            Assert.Contains($"version {version} is not supported", ex.Message);
            Assert.Contains("8, 9, 10", ex.Message);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void SinglePlayerVersion10IsRead()
    {
        string path = WriteJournal("""{"t":"header","s":0,"replay_version":10,"seed":"TEST","player_count":1}""");
        try { Assert.Equal(10, CodexJournal.Load(path).ReplayVersion); }
        finally { File.Delete(path); }
    }

    [Fact]
    public void CoopVersion10WithoutTheActionStreamIsRefused()
    {
        string path = WriteJournal("""{"t":"header","s":0,"replay_version":10,"seed":"TEST","player_count":2}""");
        try
        {
            var journal = CodexJournal.Load(path);
            Assert.Throws<NotSupportedException>(journal.RequireSinglePlayer);
            var ex = Assert.Throws<NotSupportedException>(() => Recording.Load(path));
            Assert.Contains("2-player run without the action stream", ex.Message);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void MultiplayerJournalsAreRejected()
    {
        string path = WriteJournal("""{"t":"header","s":0,"replay_version":9,"seed":"TEST","character":"IRONCLAD","player_count":2}""");
        try
        {
            var journal = CodexJournal.Load(path);
            Assert.Equal(2, journal.PlayerCount);
            // The single-player importer refuses it; co-op journals replay as a translated tape (CodexCoopTape).
            var ex = Assert.Throws<NotSupportedException>(() => CodexScript.Build(journal));
            Assert.Contains("co-op journals", ex.Message);
        }
        finally { File.Delete(path); }
    }
}
