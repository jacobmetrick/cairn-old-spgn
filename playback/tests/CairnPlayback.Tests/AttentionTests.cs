using Spgn;
using Xunit;

/// <summary>
/// Attention and offers (spgn-spec E17, record keys 34 and 35) on the spec's vector: read for "Show attention", and
/// never part of the replay itself.
/// </summary>
public class AttentionTests
{
    private static SpgnTape Vector() => SpgnTape.Load(Path.Combine(AppContext.BaseDirectory, "Vectors", "cairn-attention.spgn"));

    [Fact]
    public void TheVectorsEntriesReadBackWithTheirPlayersAndModels()
    {
        var tape = Vector();
        Assert.True(tape.CrcValid);
        Assert.Equal(10, tape.Records.Count);
        Assert.Equal(new[] { 3, 1, 1 }, new[] { 6, 7, 8 }.Select(i => tape.Records[i].Attention().Count));

        var play = tape.Records[6].Attention();
        Assert.Equal("the recording player viewed CardPile (3) for 2000 ms", play[0].Describe());
        Assert.Equal((AttentionEntry.Hover, 800L, 500L), (play[1].Type, play[1].AgoMs, play[1].DurationMs));
        Assert.Equal("player 1 reacted ThumbUp", play[2].Describe());
        Assert.Equal("player 1 viewed DeckView for 5200 ms", tape.Records[8].Attention().Single().Describe());

        var offers = tape.Records[7].Offers();
        Assert.Equal(new[] { OfferEntry.Rewards, OfferEntry.CardReward }, offers.Select(o => o.Type));
        Assert.Equal(new[] { ("STRIKE_IRONCLAD", 0), ("BASH", 1), ("MOD_CARD", 0) }, offers[1].Items.Select(i => TapeSideData.Model(i, tape.NetIds)));
    }

    [Fact]
    public void EntriesAddNoStepsToTheReplayScript()
    {
        var tape = Vector();
        var script = ReplayScript.Build(tape);
        // Steps are records of the tape, each at most once: an entry is never a step of its own.
        Assert.DoesNotContain(script.Steps, s => s.Record.Index > 9);
        Assert.Equal(script.Steps.Select(s => s.Record.Index).Distinct().Count(), script.Steps.Count);
        Assert.Empty(tape.Records.Where(r => r.Attention().Count > 0 && r.KindValue is not (1 or 2 or 3)));
    }
}
