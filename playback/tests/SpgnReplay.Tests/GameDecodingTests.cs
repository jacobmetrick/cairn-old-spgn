using MegaCrit.Sts2.Core.Entities.Models;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using Spgn;
using SpgnReplay;
using Xunit;

/// <summary>
/// Decodes payloads with the game's own PacketReader and net types (sts2.dll from the installed build)
/// outside the game. Model IDs are mapped through the tape's own net-ID table.
/// </summary>
[Collection("ModelIdCache")]
public class GameDecodingTests
{
    [TapeFact("V9MRG305JUHA", "FNLLXR25XG54", "REWZXLEPV5VT")]
    public void EveryActionAndChoiceDecodes()
    {
        foreach (var seed in new[] { "V9MRG305JUHA", "FNLLXR25XG54", "REWZXLEPV5VT" })
        {
            var tape = SpgnTape.Load(TestTapes.Path(seed));
            var (actions, choices) = TapeDecoder.DecodeAll(tape);
            Assert.Equal(tape.Records.OfType<ActionRecord>().Count(), actions.Count);
            Assert.All(actions, a => Assert.True(a.Ok && a.LeftoverBits < 8,
                $"{seed} #{a.Record.Index} {a.Record.TypeName}: {a.Error} leftover {a.LeftoverBits}"));
            Assert.All(choices, c => Assert.True(c.Ok, $"{seed} #{c.Record.Index}: {c.Error}"));
            // The game's PlayerChoiceType must agree with the type Spirebird recorded.
            Assert.All(choices, c => Assert.Equal(c.Record.ChoiceType, (int)c.Result!.Value.type));
        }
    }

    [TapeFact("V9MRG305JUHA")]
    public void PlayedCardModelIdsResolveThroughTheTapeTable()
    {
        var tape = SpgnTape.Load(TestTapes.Path("V9MRG305JUHA"));
        var (actions, _) = TapeDecoder.DecodeAll(tape);
        var cards = actions.Select(a => a.Action).OfType<NetPlayCardAction>().Select(p => p.modelId.ToString()).ToList();
        Assert.NotEmpty(cards);
        Assert.All(cards, id => Assert.StartsWith("CARD.", id));
        Assert.All(cards, id => Assert.Contains(id["CARD.".Length..], tape.NetIds!.Entries));
        Assert.Contains(cards, id => id.Contains("STRIKE"));
    }

    [TapeFact("V9MRG305JUHA")]
    public void IdScopeRestoresTheGameTable()
    {
        int before = ModelIdSerializationCache.EntryIdBitSize;
        var tape = SpgnTape.Load(TestTapes.Path("V9MRG305JUHA"));
        using (new TapeIdScope(tape.NetIds!))
            Assert.Equal(tape.NetIds!.EntryIdBits, ModelIdSerializationCache.EntryIdBitSize);
        Assert.Equal(before, ModelIdSerializationCache.EntryIdBitSize);
    }

    [TapeFact("V9MRG305JUHA")]
    public void IndexChoicesAgreeWithTheStandaloneDecoder()
    {
        var tape = SpgnTape.Load(TestTapes.Path("V9MRG305JUHA"));
        var (_, choices) = TapeDecoder.DecodeAll(tape);
        foreach (var c in choices.Where(c => c.Result!.Value.type == PlayerChoiceType.Index))
            Assert.Equal(c.Result!.Value.indexes, c.Record.Indexes);
    }
}
