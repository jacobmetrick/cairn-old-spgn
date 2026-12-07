using Spgn;
using SpgnDiff;
using SpgnWriter;
using Xunit;

/// <summary>
/// Attention and offers (spgn-spec E17, record keys 33 and 34): entries ride on the next record, read back with their
/// times, never add records, and are ignored by readers and comparisons that do not know them.
/// </summary>
public class SideDataTests
{
    private const ulong Me = 1;

    private sealed class FakeTime { public long Now; }

    private static CMap Play(long anchor) => TapeRecords.Action(anchor, 5, Me, new byte[] { 1 }, "NetPlayCardAction");

    private static SpgnTape Tape(params CMap[] records) => SpgnTape.Parse(TapeBuilder.Build(
        new CMap { { 1, "S" }, { 6, new object[] { Recorder.Name, Recorder.Version } } }, records.Select(r => CborEncoder.Encode(r)).ToList()));

    [Fact]
    public void ViewsAndMomentsRideOnTheNextRecordWithTheirStartAndLength()
    {
        var t = new FakeTime();
        var log = new AttentionLog(() => t.Now);

        t.Now = 1000; log.Open(AttentionType.Screen, null, 6, 3);           // the discard pile
        t.Now = 2200; log.Open(AttentionType.Screen, null, 6, 3);           // the same view goes on
        t.Now = 3000; log.Close(AttentionType.Screen, null);                // open 2 s
        t.Now = 3100; log.Open(AttentionType.Hover, null, 1, 42);
        t.Now = 3200; log.Open(AttentionType.Hover, null, 1, 43);           // 100 ms: a passing glance, dropped
        t.Now = 3700; log.Close(AttentionType.Hover, null);                 // 500 ms: kept
        t.Now = 3800; log.Moment(AttentionType.Reaction, 1, 7, 120, -450);  // a teammate's thumbs up
        log.Open(AttentionType.Screen, 1, 5);                               // a teammate opens their deck, still open

        t.Now = 4000;
        var record = Play(1);
        log.Attach(record);
        var next = Play(2);
        log.Attach(next);
        Assert.DoesNotContain(next, kv => kv.Key == AttentionLog.Key);          // nothing new since

        var entries = Tape(record, next).Records[0].Attention();
        Assert.Equal(3, entries.Count);
        Assert.Equal((AttentionEntry.Screen, 3000L, 2000L, (int?)null), (entries[0].Type, entries[0].AgoMs, entries[0].DurationMs, entries[0].Slot));
        Assert.Equal(new object?[] { 6L, 3L }, entries[0].Detail);
        Assert.Equal((AttentionEntry.Hover, 800L, 500L), (entries[1].Type, entries[1].AgoMs, entries[1].DurationMs));
        Assert.Equal(new object?[] { 1L, 43L }, entries[1].Detail);
        Assert.Equal((AttentionEntry.Reaction, 200L, (long?)null, (int?)1), (entries[2].Type, entries[2].AgoMs, entries[2].DurationMs, entries[2].Slot));
        Assert.Equal("player 1 reacted ThumbUp", entries[2].Describe());

        // The teammate's open deck view is written when the recording ends.
        t.Now = 9000;
        log.CloseAll();
        var last = Play(3);
        log.Attach(last);
        var closed = Tape(last).Records[0].Attention().Single();
        Assert.Equal((AttentionEntry.Screen, 5200L, 5200L, (int?)1), (closed.Type, closed.AgoMs, closed.DurationMs, closed.Slot));
        Assert.Equal("player 1 viewed DeckView for 5200 ms", closed.Describe());
    }

    [Fact]
    public void AGapWithTooManyEntriesKeepsTheFirstAndCountsTheRest()
    {
        var t = new FakeTime();
        var log = new AttentionLog(() => t.Now);
        for (int i = 0; i < AttentionLog.MaxPerRecord + 5; i++) log.Moment(AttentionType.EndTurnPing, 1);
        var record = Play(1);
        log.Attach(record);
        var entries = Tape(record).Records[0].Attention();
        Assert.Equal(AttentionLog.MaxPerRecord + 1, entries.Count);
        Assert.Equal((AttentionEntry.Overflow, 5L), (entries[^1].Type, entries[^1].AgoMs));
    }

    [Fact]
    public void OffersReadBackWithModelsResolvedByTheNetIdTable()
    {
        var offers = new OfferLog();
        offers.Add(OfferType.CardReward, 0, OfferLog.Card(1, 1), OfferLog.Card("MOD_CARD", 0));
        offers.Add(OfferType.Shop, new CArray { 0, 2, 75 }, new CArray { 2, 2, 150, 1 }, new CArray { 4, null, 75 });
        var record = Play(3);
        offers.Add(OfferType.EventOptions, OfferLog.ShortEventKey("NEOW", "NEOW.pages.INITIAL.options.FIGHT"), new CArray { "OTHER.KEY.FORM", 2, true });
        offers.Attach(record);

        var table = NetIdTable.Parse("# game_version=v0.114.0\nENTRIES\n0 : STRIKE_IRONCLAD\n1 : BASH\n2 : ANCHOR\n");
        var read = Tape(record).Records[0].Offers();
        Assert.Equal(new[] { OfferEntry.CardReward, OfferEntry.Shop, OfferEntry.EventOptions }, read.Select(o => o.Type));
        Assert.Equal(("STRIKE_IRONCLAD", 0), TapeSideData.Model(read[0].Items[0], table));
        Assert.Equal(("BASH", 1), TapeSideData.Model(read[0].Items[1], table));
        Assert.Equal(("MOD_CARD", 0), TapeSideData.Model(read[0].Items[2], table));
        Assert.Equal(("ANCHOR", 0), TapeSideData.Model(((List<object?>)read[1].Items[1]!)[1], table));
        Assert.Equal("INITIAL.FIGHT", read[2].Items[0]);
        Assert.Equal("NEOW.pages.INITIAL.options.FIGHT", TapeSideData.EventOptionKey("NEOW", (string)read[2].Items[0]!));
        Assert.Equal("OTHER.KEY.FORM", TapeSideData.EventOptionKey("NEOW", "OTHER.KEY.FORM"));
    }

    [Fact]
    public void ReadersAndComparisonsThatDoNotKnowE17SeeTheSameTape()
    {
        var plain = Play(1);
        var withSide = Play(1);
        var t = new FakeTime();
        var log = new AttentionLog(() => t.Now);
        log.Moment(AttentionType.MapPing, null, 3, 4);
        log.Attach(withSide);
        var offers = new OfferLog();
        offers.Add(OfferType.TreasureRelics, 2);
        offers.Attach(withSide);

        var a = Tape(plain);
        var b = Tape(withSide);
        Assert.True(b.CrcValid);
        Assert.Equal(a.Records.Select(r => r.Describe()), b.Records.Select(r => r.Describe()));
        var result = TapeComparer.Compare(a, b);
        Assert.Equal(0, result.Unexpected);
        Assert.Contains(result.Differences, d => d.Reason?.Contains("E17") == true);
    }
}
