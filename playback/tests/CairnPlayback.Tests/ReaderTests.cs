using System.Text.Json;
using Spgn;
using Xunit;

/// <summary>Container, header and record decoding without any game code.</summary>
public class ReaderTests
{
    public static readonly string[] AllSeeds = { "1C95S17ZVDK7", "REWZXLEPV5VT", "V9MRG305JUHA", "FNLLXR25XG54" };

    [TapeFact("1C95S17ZVDK7", "REWZXLEPV5VT", "V9MRG305JUHA", "FNLLXR25XG54")]
    public void EveryTapeParsesWithValidCrcAndIncreasingAnchors()
    {
        foreach (var seed in AllSeeds)
        {
            var tape = SpgnTape.Load(TestTapes.Path(seed));
            Assert.True(tape.CrcValid, $"{seed}: trailer CRC-32C mismatch");
            Assert.Equal(seed, tape.Header.Seed);
            Assert.Equal("v0.111.0", tape.Header.GameVersion);
            Assert.Equal(RecordKind.Preamble, tape.Records[0].Kind);
            Assert.All(tape.Records, r => Assert.NotNull(r.Kind));
            // Anchors restart at 1 on each resumed session.
            for (int i = 1; i < tape.Records.Count; i++)
                Assert.True(tape.Records[i] is SessionRecord || tape.Records[i].Anchor >= tape.Records[i - 1].Anchor,
                    $"{seed}: anchor decreases at record {i}");
            Assert.Equal(tape.Header.Sessions - 1, tape.Records.OfType<SessionRecord>().Count());
        }
    }

    [TapeFact("V9MRG305JUHA")]
    public void HeaderOfStandardRegentRun()
    {
        var h = SpgnTape.Load(TestTapes.Path("V9MRG305JUHA")).Header;
        Assert.Equal(new[] { "CHARACTER.REGENT" }, h.RunParams.Characters);
        Assert.Equal(1, h.RunParams.Ascension);
        Assert.Equal(1, h.RunParams.GameMode);
        Assert.Empty(h.RunParams.Modifiers);
        Assert.Equal(TapeResult.Victory, h.Result);
        Assert.Equal(48, h.ClaimedFloor);
        Assert.Equal("41cef1ea", h.GitCommit);
    }

    [TapeFact("FNLLXR25XG54")]
    public void HeaderOfSealedDeckCustomRun()
    {
        var h = SpgnTape.Load(TestTapes.Path("FNLLXR25XG54")).Header;
        Assert.Equal(new[] { "CHARACTER.DEFECT" }, h.RunParams.Characters);
        Assert.Equal(new[] { "MODIFIER.SEALED_DECK" }, h.RunParams.Modifiers);
        Assert.Equal(3, h.Sessions);
        Assert.Equal(1568834832u, h.ModelIdHash);
        Assert.Equal(new[] { "spirebird_stats" }, h.Mods.Select(m => m.Id));
    }

    [TapeFact("REWZXLEPV5VT")]
    public void NetIdTableIsDenseAndMatchesItsBitWidths()
    {
        var table = SpgnTape.Load(TestTapes.Path("REWZXLEPV5VT")).NetIds!;
        Assert.Equal("v0.111.0", table.GameVersion);
        Assert.Equal(1688, table.Entries.Count);
        Assert.Equal(20, table.Categories.Count);
        Assert.Equal(57, table.Epochs.Count);
        Assert.Equal((int)Math.Ceiling(Math.Log2(table.Entries.Count)), table.EntryIdBits);
        Assert.Equal((int)Math.Ceiling(Math.Log2(table.Categories.Count)), table.CategoryIdBits);
        Assert.Equal("CARD", table.Category(5));
        Assert.Equal("NONE", table.Entry(0));
    }

    [TapeFact("REWZXLEPV5VT")]
    public void IndexChoicesDecodeWithoutTheGame()
    {
        var choices = SpgnTape.Load(TestTapes.Path("REWZXLEPV5VT")).Records.OfType<ChoiceRecord>().ToList();
        Assert.Equal(new[] { 38, 59, 24, 31, 47, 42, 54, 40, 14, 45 }, choices[0].Indexes);
        Assert.Equal(new[] { 72, 82, 178, 191, 197 }, choices[1].Indexes);
    }

    [TapeFact("V9MRG305JUHA")]
    public void ScriptClassifiesMapMovesAsExpectedAndVotesAsInputs()
    {
        var script = ReplayScript.Build(SpgnTape.Load(TestTapes.Path("V9MRG305JUHA")));
        var byType = script.Steps.Where(s => s.Record is ActionRecord)
            .GroupBy(s => ((ActionRecord)s.Record).TypeName)
            .ToDictionary(g => g.Key, g => g.Select(s => s.Role).Distinct().Single());
        Assert.Equal(StepRole.Input, byType["NetVoteForMapCoordAction"]);
        Assert.Equal(StepRole.Expected, byType["NetMoveToMapCoordAction"]);
        Assert.Equal(StepRole.Input, byType["NetPlayCardAction"]);
        Assert.Equal(StepRole.Expected, byType["NetReadyToBeginEnemyTurnAction"]);
        // Step numbers count decisions only and never skip.
        var numbers = script.Steps.Where(s => s.IsDecision).Select(s => s.Number).ToList();
        Assert.Equal(Enumerable.Range(1, script.DecisionCount), numbers);
    }

    /// <summary>
    /// Ultimate Custom Run's Headstart picks relics on the game's relic choice screen and records the picks as one
    /// index choice right after its Neow option; the replayer answers that screen with these indexes.
    /// </summary>
    [TapeFact("REWZXLEPV5VT")]
    public void HeadstartRelicPickIsAMultiIndexChoiceAfterItsOption()
    {
        var steps = ReplayScript.Build(SpgnTape.Load(TestTapes.Path("REWZXLEPV5VT"))).Steps.ToList();
        int option = steps.FindIndex(s => s.Record is AuxRecord { AuxType: AuxRecord.EventOption, Data2Text: "HEADSTART" });
        Assert.True(option >= 0);
        var choice = Assert.IsType<ChoiceRecord>(steps[option + 1].Record);
        Assert.Equal(StepRole.Choice, steps[option + 1].Role);
        Assert.Equal(new[] { 72, 82, 178, 191, 197 }, choice.Indexes);
    }

    [TapeFact("FNLLXR25XG54")]
    public void CrystalSphereBoardIsACheckpointAndClicksAreInputs()
    {
        var script = ReplayScript.Build(SpgnTape.Load(TestTapes.Path("FNLLXR25XG54")));
        var board = script.Steps.Single(s => s.Record is AuxRecord { AuxType: AuxRecord.CrystalSphereBoard });
        Assert.Equal(StepRole.Checkpoint, board.Role);
        var boardAux = (AuxRecord)board.Record;
        Assert.All(boardAux.DataText!.Split(';'), item => Assert.Matches(@"^[A-Za-z]+(\[[A-Za-z]+\])?@\d+,\d+\+\d+x\d+$", item));
        Assert.Equal(6, boardAux.OptionIndex);

        var clicks = script.Steps.Where(s => s.Record is AuxRecord { AuxType: AuxRecord.CrystalSphereClick }).ToList();
        Assert.Equal(6, clicks.Count);
        Assert.All(clicks, s => Assert.Equal(StepRole.Input, s.Role));
        Assert.All(clicks, s => Assert.Matches(@"^\d+,\d+$", ((AuxRecord)s.Record).DataText!));
        Assert.All(clicks, s => Assert.Contains(((AuxRecord)s.Record).Data2Text, new[] { "Big", "Small" }));
        // Divinations left count down from the board's total to zero.
        Assert.Equal(new int?[] { 5, 4, 3, 2, 1, 0 }, clicks.Select(s => ((AuxRecord)s.Record).OptionIndex));
    }

    [TapeFact("FNLLXR25XG54")]
    public void SaveAndResumeMarksEchoBoundaries()
    {
        var script = ReplayScript.Build(SpgnTape.Load(TestTapes.Path("FNLLXR25XG54")));
        var steps = script.Steps;
        int session = steps.ToList().FindIndex(s => s.Record is SessionRecord);
        Assert.True(session > 0);
        // Floor 35's turn-start boundary before the quit was undone; the reload's RunStart is an echo.
        Assert.Equal(StepRole.Discarded, steps[session - 1].Role);
        Assert.Equal(StepRole.ResumeEcho, steps[session + 1].Role);
        Assert.IsType<BoundaryRecord>(steps[session + 1].Record);
    }

    /// <summary>
    /// The run-end deck checksum must equal Spirebird's DeckCrc of the run-history deck.
    /// The research session confirmed this on 9 tapes; this repeats it for two.
    /// </summary>
    [TapeFact("V9MRG305JUHA", "FNLLXR25XG54")]
    public void RunEndDeckCrcMatchesRunHistory()
    {
        foreach (var seed in new[] { "V9MRG305JUHA", "FNLLXR25XG54" })
        {
            var tape = SpgnTape.Load(TestTapes.Path(seed));
            var end = tape.Records.OfType<BoundaryRecord>().Last(b => b.State?.DeckCrc != null);
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(TestTapes.Directory, seed + ".run")));
            var deck = doc.RootElement.GetProperty("players")[0].GetProperty("deck").EnumerateArray().Select(c =>
            {
                int upgrade = c.TryGetProperty("current_upgrade_level", out var u) ? u.GetInt32() : 0;
                if (c.TryGetProperty("enchantment", out var e))
                    return new DeckCrc.DeckCard(c.GetProperty("id").GetString()!, upgrade, e.GetProperty("id").GetString(),
                        e.TryGetProperty("amount", out var a) ? a.GetInt32() : 0);
                return new DeckCrc.DeckCard(c.GetProperty("id").GetString()!, upgrade, null, 0);
            });
            Assert.Equal(end.State!.DeckCrc, DeckCrc.Compute(deck));
        }
    }
}
