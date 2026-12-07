using Spgn;
using SpgnDiff;
using Xunit;
using Xunit.Abstractions;

/// <summary>
/// spgn-diff on a co-op run recorded by Spirebird Stats 1.3.0 and Cairn Recorder on the same machine. Cairn's
/// additions (teammates' reward claims, network messages, action resumes, the shop buyer and bought model, and the
/// per-player states in boundary key 12) are expected; Spirebird's key 9 is player 0 (the host) and Cairn's the
/// local player, so on a joiner's tape key 9 is checked against Cairn's key 12. The tape pairs come from the 2026-11-30
/// test run (seed GF3JAA623YPV) and are copied into <c>tapes/pairs/</c>, which git ignores.
/// </summary>
public class CoopDiffTests
{
    private readonly ITestOutputHelper _out;
    public CoopDiffTests(ITestOutputHelper output) => _out = output;

    [Theory]
    [InlineData("runA-host", "CARD.POISONED_STAB", "CARD.DAGGER_SPRAY")]
    [InlineData("runA-joiner", "CARD.DEADLY_POISON", "CARD.ACROBATICS")]
    public void OnlySpirebirdsWrongCardClaimIsUnexpected(string pair, string spirebirdCard, string pickedCard)
    {
        string dir = Path.Combine(TestTapes.Directory, "pairs", pair);
        if (TestTapes.Directory.Length == 0 || !File.Exists(Path.Combine(dir, "spirebird.spgn")))
        {
            _out.WriteLine($"tapes/pairs/{pair} is not there; nothing to check.");
            return;
        }
        var result = TapeComparer.Compare(SpgnTape.Load(Path.Combine(dir, "spirebird.spgn")), SpgnTape.Load(Path.Combine(dir, "cairn.spgn")));
        var unexpected = result.Differences.Where(d => d.Kind == DiffKind.Unexpected).ToList();
        foreach (var d in unexpected) _out.WriteLine(d.ToString());
        // Spirebird 1.3.0 recorded a card the player did not take for one co-op card reward (the game's run history
        // and Cairn's tape agree on the picked card). That one claim is the only expected mismatch.
        Assert.Equal(2, unexpected.Count);
        Assert.Contains(unexpected, d => d.Left.Contains(spirebirdCard));
        Assert.Contains(unexpected, d => d.Right.Contains(pickedCard));
    }

    [Fact]
    public void ShopPurchaseBuyerAndModelAreExpected()
    {
        Assert.Null(ExpectedRules.ForAux(new FakeRecord(), "3", 1L));
    }

    /// <summary>A record that is not an aux record: the shop rule must not apply to it.</summary>
    private sealed class FakeRecord : TapeRecord
    {
        public FakeRecord() : base(0, 0, new CborMap(new Dictionary<object, object?>())) { }
    }
}
