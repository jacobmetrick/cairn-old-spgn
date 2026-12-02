using System.Text.Json;
using CairnPlayback;
using MegaCrit.Sts2.Core.Models.Modifiers;
using Spgn;
using Spgn.Codex;
using Xunit;

/// <summary>
/// Modifier settings (spgn-spec core 4.1 gap, Cairn extension E10: run params key 8; Spire Codex <c>modifier_props</c>)
/// and Spire Codex unlocks. A custom run's "character cards" modifier needs the character whose cards it adds.
/// </summary>
public class ModifierPropsTests
{
    private static string Vector(string name) => Path.Combine(AppContext.BaseDirectory, "Vectors", name + ".spgn");

    /// <summary>The spgn-spec vector cairn-custom-branch: Sealed Deck without settings, Character Cards with the Regent.</summary>
    [Fact]
    public void ReadsRunParamsKey8FromTheSpecVector()
    {
        var tape = SpgnTape.Load(Vector("cairn-custom-branch"));
        Assert.True(tape.CrcValid);
        Assert.Equal(12, tape.Records.Count);
        var rp = tape.Header.RunParams;
        Assert.Equal(new[] { "MODIFIER.SEALED_DECK", "MODIFIER.CHARACTER_CARDS" }, rp.Modifiers);
        Assert.Equal(2, rp.ModifierProps.Count);
        Assert.Null(rp.ModifierProps[0]);
        Assert.Equal("CHARACTER.REGENT", rp.ModifierProps[1]!.ModelIds["CharacterModel"]);
        Assert.Empty(rp.ModifierProps[1]!.Omitted);
        Assert.Equal("CHARACTER.REGENT", ReplaySource.FromTape(tape).ModifierProps[1]!.ModelIds["CharacterModel"]);
        // E9 in the same vector: the player's own unlocks.
        Assert.Equal(12, tape.Header.PlayerUnlocks[1].NumberOfRuns);
        // E11: a branched tape is one run, nothing is discarded at the branch point (anchor 9 follows anchor 8).
        Assert.DoesNotContain(ReplayScript.Build(tape).Steps, s => s.Role == StepRole.Discarded);
    }

    [Fact]
    public void Key8IsReadOnlyOnCairnTapes()
    {
        var raw = new Dictionary<object, object?>
        {
            [4L] = new List<object?> { "MODIFIER.CHARACTER_CARDS" },
            [8L] = new List<object?> { new Dictionary<object, object?> { [5L] = new Dictionary<object, object?> { ["CharacterModel"] = "CHARACTER.REGENT" } } },
        };
        Assert.Equal("CHARACTER.REGENT", new RunParams(new CborMap(raw), ours: true).ModifierProps[0]!.ModelIds["CharacterModel"]);
        Assert.Null(new RunParams(new CborMap(raw), ours: false).ModifierProps[0]);
    }

    [Fact]
    public void ReadsEveryGroupAndPadsToTheModifierCount()
    {
        var entry = new Dictionary<object, object?>
        {
            [1L] = new Dictionary<object, object?> { ["Count"] = 3L },
            [2L] = new Dictionary<object, object?> { ["On"] = true },
            [3L] = new Dictionary<object, object?> { ["Name"] = "x" },
            [4L] = new Dictionary<object, object?> { ["Values"] = new List<object?> { 1L, 2L } },
            [5L] = new Dictionary<object, object?> { ["CharacterModel"] = "CHARACTER.FOOL" },
            [6L] = new List<object?> { "SomeCard" },
        };
        var list = TapeModifierProps.ReadList(new List<object?> { entry }, 3);
        Assert.Equal(3, list.Count);
        var p = list[0]!;
        Assert.Equal(3, p.Ints["Count"]);
        Assert.True(p.Bools["On"]);
        Assert.Equal("x", p.Strings["Name"]);
        Assert.Equal(new[] { 1, 2 }, p.IntArrays["Values"]);
        Assert.Equal("CHARACTER.FOOL", p.ModelIds["CharacterModel"]);
        Assert.Equal(new[] { "SomeCard" }, p.Omitted);
        Assert.Null(list[1]);
        Assert.Null(list[2]);
    }

    /// <summary>The run-history file's shape, as on 25_11_2026_1P (values synthetic).</summary>
    [Fact]
    public void ReadsTheRunHistoryShape()
    {
        using var doc = JsonDocument.Parse("""{"model_ids":[{"name":"CharacterModel","value":"CHARACTER.REGENT"}],"ints":[{"name":"N","value":2}],"cards":[{"name":"C","value":{}}]}""");
        var p = TapeModifierProps.FromJson(doc.RootElement)!;
        Assert.Equal("CHARACTER.REGENT", p.ModelIds["CharacterModel"]);
        Assert.Equal(2, p.Ints["N"]);
        Assert.Equal(new[] { "C" }, p.Omitted);
        using var empty = JsonDocument.Parse("{}");
        Assert.Null(TapeModifierProps.FromJson(empty.RootElement));
    }

    /// <summary>The settings reach the modifier through the game's own SavedProperties.Fill.</summary>
    [Fact]
    public void FillsCharacterCardsWithTheGamesSavedProperties()
    {
        var props = new TapeModifierProps { ModelIds = new Dictionary<string, string> { ["CharacterModel"] = "CHARACTER.REGENT" } };
        var modifier = (CharacterCards)new CharacterCards().ToMutable();
        RunSetup.ToSavedProperties(props).Fill(modifier);
        Assert.Equal("CHARACTER.REGENT", modifier.CharacterModel.ToString());
    }

    private static CodexJournal Journal(string headerJson)
    {
        string path = Path.Combine(Path.GetTempPath(), $"modprops-{Guid.NewGuid():N}.jsonl");
        File.WriteAllText(path, headerJson + "\n");
        try { return CodexJournal.Load(path); }
        finally { File.Delete(path); }
    }

    [Fact]
    public void ReadsCodexModifierPropsAndUnlockState()
    {
        var source = Journal("""{"t":"header","replay_version":10,"seed":"TESTSEED0001","character":"IRONCLAD","modifiers":["SEALED_DECK","CHARACTER_CARDS"],"modifier_props":[null,{"model_ids":[{"name":"CharacterModel","value":"CHARACTER.REGENT"}]}],"unlock_state":{"unlocked_epochs":["IRONCLAD1_EPOCH"],"encounters_seen":["ENCOUNTER.TEST"],"number_of_runs":7}}""").ToSource();
        Assert.Equal(new[] { "MODIFIER.SEALED_DECK", "MODIFIER.CHARACTER_CARDS" }, source.Modifiers);
        Assert.Null(source.ModifierProps[0]);
        Assert.Equal("CHARACTER.REGENT", source.ModifierProps[1]!.ModelIds["CharacterModel"]);
        var unlocks = Assert.Single(source.SlotUnlocks)!;
        Assert.Equal(new[] { "IRONCLAD1_EPOCH" }, unlocks.UnlockedEpochs);
        Assert.Equal(new[] { "ENCOUNTER.TEST" }, unlocks.EncountersSeen);
        Assert.Equal(7, unlocks.NumberOfRuns);
    }

    [Fact]
    public void ReadsCoopCodexUnlocksBySlot()
    {
        var slots = Journal("""{"t":"header","replay_version":10,"seed":"TESTSEED0001","character":"IRONCLAD","player_count":2,"modifiers":[],"unlock_state":{"unlocked_epochs":["A","B"]},"players":[{"player_slot":1,"mine":false,"unlock_state":{"unlocked_epochs":["A"]}},{"player_slot":0,"mine":true,"unlock_state":{"unlocked_epochs":["A","B"],"number_of_runs":3}}]}""").SlotUnlocks;
        Assert.Equal(2, slots.Count);
        Assert.Equal(new[] { "A", "B" }, slots[0]!.UnlockedEpochs);
        Assert.Equal(3, slots[0]!.NumberOfRuns);
        Assert.Equal(new[] { "A" }, slots[1]!.UnlockedEpochs);
    }

    /// <summary>25_11_2026_1P was recorded before E10 and modifier_props: the run history stays its only source.</summary>
    [TapeFact("25_11_2026_1P")]
    public void OlderCustomRunRecordingsHaveNoSettings()
    {
        var tape = SpgnTape.Load(TestTapes.Path("25_11_2026_1P"));
        Assert.Contains("MODIFIER.CHARACTER_CARDS", tape.Header.RunParams.Modifiers);
        Assert.All(tape.Header.RunParams.ModifierProps, Assert.Null);
        if (TestTapes.FindCodex("25_11_2026_1P") is { } journal)
        {
            var codex = CodexJournal.Load(journal);
            Assert.All(codex.ModifierProps, Assert.Null);
            // Its header does have the player's own unlock_state, which the replay now uses.
            Assert.NotNull(Assert.Single(codex.SlotUnlocks));
        }
    }
}
