using CairnRecorder;
using Spgn;
using SpgnWriter;
using Xunit;

/// <summary>Picks on a mod's own screens (spgn-spec cairn.md E13 part E): kind-16 records.</summary>
public class ModChoiceTests
{
    private const ulong Me = 1;
    private static readonly Dictionary<int, long> Rng = new() { { 0, 1 } };
    private static readonly Dictionary<ulong, IReadOnlyDictionary<int, long>> Players = new() { { Me, Rng } };

    private sealed record Model(string Id);
    private sealed record Card(string Id, int? Deck, (int, int)? Combat);

    private static CMap Encode(object? value) => ModChoiceValues.Encode(value,
        o => o switch { Model m => m.Id, Card c => c.Id, _ => null },
        o => (o as Card)?.Deck,
        o => (o as Card)?.Combat);

    private static SpgnTape Tape(params CMap[] records)
    {
        var all = new List<CMap>
        {
            TapeRecords.Preamble(new PreambleInfo { Seed = "MODCHOICE" }),
            TapeRecords.Boundary(1, BoundaryType.RunStart, Rng, Players, 0, 0, ""),
        };
        all.AddRange(records);
        var journal = JournalReader.Read(all.SelectMany(r => CborEncoder.Encode(r)).ToArray());
        var (bytes, tape) = TapeBuilder.FromJournal(journal, _ => new FinalizeInfo { Result = TapeResult.Defeat });
        Assert.True(SpgnTape.Parse(bytes).CrcValid);
        return tape;
    }

    private static ModChoiceResult RoundTrip(object? value) =>
        Tape(TapeRecords.ModChoice(2, Me, "Mod.Screen", null, Encode(value), null, null, null))
            .Records.OfType<ModChoiceRecord>().Single().Result!;

    [Fact]
    public void EveryValueTypeRoundTrips()
    {
        Assert.Equal(ModChoiceValueType.None, RoundTrip(null).Type);
        Assert.Equal(ModChoiceValueType.None, RoundTrip(new List<Model>()).Type);

        var relics = RoundTrip(new[] { new Model("RELIC.HEAVY_HITTER_RUNE") });
        Assert.Equal(ModChoiceValueType.Models, relics.Type);
        Assert.Equal(new[] { "RELIC.HEAVY_HITTER_RUNE" }, relics.ModelIds);
        // A single model (not a list) is written as a list of one.
        Assert.Equal(new[] { "RELIC.X" }, RoundTrip(new Model("RELIC.X")).ModelIds);

        var deck = RoundTrip(new[] { new Card("CARD.A", 3, null), new Card("CARD.B", 0, (1, 2)) });
        Assert.Equal(ModChoiceValueType.DeckCards, deck.Type);
        Assert.Equal(new long[] { 3, 0 }, deck.Ints);

        var combat = RoundTrip(new[] { new Card("CARD.A", null, (2, 4)) });
        Assert.Equal(ModChoiceValueType.CombatCards, combat.Type);
        Assert.Equal(new[] { (2, 4) }, combat.CombatCards);

        // A card in neither the deck nor a combat pile is canonical: by ID.
        var canonical = RoundTrip(new[] { new Card("CARD.C", null, null) });
        Assert.Equal(ModChoiceValueType.Models, canonical.Type);
        Assert.Equal(new[] { "CARD.C" }, canonical.ModelIds);

        Assert.Equal(-7, RoundTrip(-7).Int);
        Assert.Equal(true, RoundTrip(true).Bool);
        Assert.Equal("left", RoundTrip("left").Text);
        Assert.Equal(new long[] { 1, 5 }, RoundTrip(new List<int> { 1, 5 }).Ints);
        Assert.Equal(ModChoiceValueType.IntList, RoundTrip(new List<int> { 1, 5 }).Type);

        var odd = RoundTrip(new Uri("https://example.invalid/"));
        Assert.Equal(ModChoiceValueType.Unsupported, odd.Type);
        Assert.Equal("System.Uri", odd.Text);
        Assert.Equal(ModChoiceValueType.Unsupported, RoundTrip(new object[] { new Model("RELIC.X"), 3.5 }).Type);
    }

    [Fact]
    public void KeysAreTrimmedAndRolesFollowTheOutcome()
    {
        var tape = Tape(
            TapeRecords.ModChoice(2, Me, "HextechRunes.HextechRuneSelectionScreen", null, Encode(new[] { new Model("RELIC.A") }),
                null, new Dictionary<int, long> { { 9, 14 } }, new Dictionary<ulong, IReadOnlyDictionary<int, long>> { { Me, new Dictionary<int, long> { { 2, 3 } } } }),
            TapeRecords.ModChoice(3, Me, "Mod.TwoTasks", "_confirm", Encode(true), null, null, null, callSite: "Mod.Opener.Open"),
            TapeRecords.ModChoice(4, Me, "Mod.Screen", null, null, (int)ModChoiceOutcome.Cancelled, new Dictionary<int, long>(), null));

        var records = tape.Records.OfType<ModChoiceRecord>().ToList();
        Assert.Equal(3, records.Count);
        var rune = records[0];
        Assert.True(rune.Completed);
        Assert.Equal(Me, rune.Owner);
        Assert.Null(rune.Field);
        Assert.Null(rune.CallSite);
        Assert.Equal(14, rune.RunRng[9]);
        Assert.Equal(3, rune.PlayerRng[Me][2]);
        Assert.False(rune.Raw.Has(10));
        Assert.Equal("_confirm", records[1].Field);
        Assert.Equal("Mod.Opener.Open", records[1].CallSite);
        Assert.Equal(ModChoiceOutcome.Cancelled, records[2].Outcome);
        Assert.False(records[2].Completed);
        Assert.False(records[2].Raw.Has(8));
        Assert.False(records[2].Raw.Has(9));

        var roles = ReplayScript.Build(tape).Steps.ToDictionary(s => s.Record.Anchor, s => s.Role);
        Assert.Equal(StepRole.Input, roles[2]);
        Assert.Equal(StepRole.Input, roles[3]);
        Assert.Equal(StepRole.Info, roles[4]);
    }
}
