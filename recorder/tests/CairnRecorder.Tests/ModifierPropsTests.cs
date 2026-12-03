using MegaCrit.Sts2.Core.Saves.Runs;
using MegaCrit.Sts2.Core.Models;
using Spgn;
using SpgnWriter;
using Xunit;

/// <summary>
/// Modifier settings (run params key 8, spgn-spec E10): a custom run's "character cards" modifier cannot be set up
/// without the character whose cards it adds, which tapes before 0.2.0 did not record.
/// </summary>
public class ModifierPropsTests
{
    private static ModifierPropsInfo Regent()
    {
        var p = new ModifierPropsInfo();
        p.ModelIds["CharacterModel"] = "CHARACTER.REGENT";
        return p;
    }

    private static RunParamsInfo CustomRun() => new()
    {
        Characters = new() { "CHARACTER.IRONCLAD" },
        Modifiers = new() { "MODIFIER.SEALED_DECK", "MODIFIER.CHARACTER_CARDS" },
        ModifierProps = new() { null, Regent() },
        IsCustom = true,
    };

    [Fact]
    public void PreambleAndHeaderCarryModifierSettingsBesideTheIds()
    {
        var record = CborEncoder.Encode(TapeRecords.Preamble(new PreambleInfo { Seed = "S", RunParams = CustomRun() }));
        var read = TapeRecords.ReadPreamble(new CborMap((Dictionary<object, object?>)new CborReader(record, 0).Read()!));
        Assert.Null(read.RunParams.ModifierProps[0]);
        Assert.Equal("CHARACTER.REGENT", read.RunParams.ModifierProps[1]!.ModelIds["CharacterModel"]);

        var tape = SpgnTape.Parse(TapeBuilder.Build(TapeBuilder.Header(read, new FinalizeInfo()), new[] { record }));
        Assert.True(tape.CrcValid);
        var rp = tape.Header.RunParams;
        Assert.Equal(new[] { "MODIFIER.SEALED_DECK", "MODIFIER.CHARACTER_CARDS" }, rp.Modifiers);
        Assert.Null(rp.ModifierProps[0]);
        Assert.Equal("CHARACTER.REGENT", rp.ModifierProps[1]!.ModelIds["CharacterModel"]);
    }

    [Fact]
    public void Key8IsLeftOutWhenNoModifierHasSettings()
    {
        var plain = new RunParamsInfo { Modifiers = new() { "MODIFIER.SEALED_DECK" }, ModifierProps = new() { null } };
        Assert.DoesNotContain(plain.ToCbor(), kv => kv.Key == 8);
        Assert.DoesNotContain(new RunParamsInfo().ToCbor(), kv => kv.Key == 8);
        Assert.Contains(CustomRun().ToCbor(), kv => kv.Key == 8);
    }

    /// <summary>
    /// The 4 KB cap (E10, as E13): a mod's frozen configuration or generated card pool saved on its modifier is left
    /// out and named in key 6; values at the cap are kept.
    /// </summary>
    [Fact]
    public void ValuesOverTheCapAreLeftOutAndNamed()
    {
        var reported = new List<(string, int)>();
        // A text string's CBOR head is 3 bytes for lengths 256..65535.
        string atCap = new('x', ModifierPropsInfo.MaxPropertyBytes - 3);
        string overCap = new('y', ModifierPropsInfo.MaxPropertyBytes - 2);
        int[] bigArray = Enumerable.Range(100_000, 2000).ToArray();
        var p = ModifierPropsInfo.FromGroups(
            new[] { ("Count", 3) }, null,
            new[] { ("Config", (string?)atCap), ("PoolSnapshot", (string?)overCap) },
            new[] { ("Big", (int[]?)bigArray), ("Small", (int[]?)new[] { 1, 2 }) },
            null, new[] { "Card" }, (n, size) => reported.Add((n, size)))!;
        Assert.Equal(atCap, p.Strings["Config"]);
        Assert.False(p.Strings.ContainsKey("PoolSnapshot"));
        Assert.False(p.IntArrays.ContainsKey("Big"));
        Assert.Equal(new[] { 1, 2 }, p.IntArrays["Small"]);
        Assert.Equal(new[] { "PoolSnapshot", "Big", "Card" }, p.Omitted);
        Assert.Equal(new[] { "PoolSnapshot", "Big" }, reported.Select(r => r.Item1));
        Assert.Equal(ModifierPropsInfo.MaxPropertyBytes + 1, reported[0].Item2);

        // Only names left: the entry still says what is missing, and a tape with it parses.
        var onlyBig = ModifierPropsInfo.FromGroups(null, null, new[] { ("PoolSnapshot", (string?)overCap) }, null, null, null)!;
        Assert.Equal(new[] { "PoolSnapshot" }, onlyBig.Omitted);
        var rp = new RunParamsInfo { Modifiers = new() { "MODIFIER.MOD_POOL" }, ModifierProps = new() { onlyBig } };
        var record = CborEncoder.Encode(TapeRecords.Preamble(new PreambleInfo { Seed = "S", RunParams = rp }));
        var tape = SpgnTape.Parse(TapeBuilder.Build(TapeBuilder.Header(new PreambleInfo { Seed = "S", RunParams = rp }, new FinalizeInfo()), new[] { record }));
        Assert.True(tape.CrcValid);
        Assert.Equal(new[] { "PoolSnapshot" }, tape.Header.RunParams.ModifierProps[0]!.Omitted);
    }

    [Fact]
    public void EveryGroupRoundTrips()
    {
        var p = new ModifierPropsInfo();
        p.Ints["B"] = 2; p.Ints["A"] = -1;
        p.Bools["On"] = true;
        p.Strings["Name"] = "x";
        p.IntArrays["Values"] = new() { 3, 4 };
        p.ModelIds["CharacterModel"] = "CHARACTER.FOOL";
        p.Omitted.Add("Card");
        var rp = new RunParamsInfo { Modifiers = new() { "MODIFIER.TEST" }, ModifierProps = new() { p } };
        var back = RunParamsInfo.FromCbor(new CborMap((Dictionary<object, object?>)new CborReader(CborEncoder.Encode(rp.ToCbor()), 0).Read()!));
        var q = back.ModifierProps[0]!;
        Assert.Equal(new[] { "A", "B" }, q.Ints.Keys);
        Assert.Equal(-1, q.Ints["A"]);
        Assert.True(q.Bools["On"]);
        Assert.Equal("x", q.Strings["Name"]);
        Assert.Equal(new[] { 3, 4 }, q.IntArrays["Values"]);
        Assert.Equal("CHARACTER.FOOL", q.ModelIds["CharacterModel"]);
        Assert.Equal(new[] { "Card" }, q.Omitted);
    }

    /// <summary>
    /// The game's own SavedProperties type, filled as <c>SavedProperties.From</c> fills it for a Character Cards modifier
    /// (one model-ID property), mapped the way GameFacts.ModifierProps maps it. <c>From</c> itself needs the game's
    /// initialised model database, which the test host does not have; the mod assembly is not referenced by the tests.
    /// </summary>
    [Fact]
    public void MapsTheGamesSavedProperties()
    {
        var saved = new SavedProperties
        {
            modelIds = new() { new SavedProperties.SavedProperty<ModelId>("CharacterModel", ModelId.Deserialize("CHARACTER.REGENT")) },
            ints = new() { new SavedProperties.SavedProperty<int>("Count", 2) },
        };
        var info = ModifierPropsInfo.FromGroups(
            saved.ints?.Select(p => (p.name, p.value)),
            saved.bools?.Select(p => (p.name, p.value)),
            saved.strings?.Select(p => (p.name, (string?)p.value)),
            saved.intArrays?.Select(p => (p.name, (int[]?)p.value)),
            saved.modelIds?.Select(p => (p.name, (string?)p.value?.ToString())),
            (saved.cards?.Select(p => p.name) ?? []).Concat(saved.cardArrays?.Select(p => p.name) ?? []))!;
        Assert.Equal("CHARACTER.REGENT", info.ModelIds["CharacterModel"]);
        Assert.Equal(2, info.Ints["Count"]);
        Assert.Empty(info.Omitted);
        Assert.Null(ModifierPropsInfo.FromGroups(null, null, null, null, null, null));
    }
}
