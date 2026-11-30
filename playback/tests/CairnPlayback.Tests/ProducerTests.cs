using Spgn;
using Xunit;

/// <summary>
/// The reader interprets the numbers our recorder added to Spirebird's format (kind 13, result 3, integrity key 8,
/// boundary key 12, owner keys, aux keys 8-10, action key 6) only when header key 6 names our recorder. These tests
/// take one co-op tape of ours, written as an in-progress tape so it carries every extension, and change only the
/// recorder name in its header.
/// </summary>
public class ProducerTests
{
    private const string Coop = "XR89EH8MLT1J";
    private const string Spirebird = "FNLLXR25XG54";
    private const string Ours = "N5WQALPVD6BR";

    private static SpgnTape WithRecorder(string? name)
    {
        var finished = SpgnTape.Load(TestTapes.Path(Coop));
        var room = finished.Records.OfType<BoundaryRecord>().Where(b => b.Type == BoundaryType.RoomEnter).ElementAt(5);
        return InProgressTapeTests.InProgress(Coop, room, header => TapeRewrite.SetRecorder(header, name));
    }

    [TapeFact(Ours, Spirebird)]
    public void RealTapesNameTheirRecorder()
    {
        var ours = SpgnTape.Load(TestTapes.Path(Ours)).Header;
        Assert.Equal("spgn-recorder", ours.RecorderName);
        Assert.Equal(TapeProducer.Ours, ours.Producer);
        var spirebird = SpgnTape.Load(TestTapes.Path(Spirebird));
        Assert.Equal(TapeProducers.SpirebirdName, spirebird.Header.RecorderName);
        Assert.Equal(TapeProducer.Spirebird, spirebird.Header.Producer);
        Assert.Equal(TapeResult.Victory, spirebird.Header.Result);
        Assert.All(spirebird.Records, r => Assert.Equal(TapeProducer.Spirebird, r.Producer));
        Assert.NotEmpty(ReplayScript.Build(spirebird).Steps);
    }

    [Theory]
    [InlineData("spgn-recorder")]
    [InlineData("cairn-recorder")]
    public void OurNamesReadEveryExtension(string name)
    {
        if (TestTapes.Find(Coop) == null) return;
        var tape = WithRecorder(name);
        Assert.Equal(TapeProducer.Ours, tape.Header.Producer);
        Assert.Equal(name, tape.Header.RecorderName);
        Assert.Equal(TapeResult.InProgress, tape.Header.Result);
        Assert.NotNull(tape.Header.ResumeAnchor);
        Assert.NotEmpty(tape.Records.OfType<NetMessageRecord>());
        Assert.Contains(tape.Records.OfType<BoundaryRecord>(), b => b.PlayerStates != null);
        Assert.All(tape.Records.OfType<RewardClaimRecord>(), r => Assert.NotNull(r.Owner));
        Assert.Contains(tape.Records.OfType<ActionRecord>(), a => a.GameActionId != null);
        Assert.Equal(2, tape.PlayerIds.Count);
        Assert.NotNull(tape.LocalPlayerId);
        Assert.NotNull(ReplayScript.Build(tape).ResumePoint);
    }

    [Theory]
    [InlineData(TapeProducers.SpirebirdName, TapeProducer.Spirebird)]
    [InlineData("some-other-recorder", TapeProducer.Unknown)]
    [InlineData("SPGN-RECORDER", TapeProducer.Unknown)]
    [InlineData(null, TapeProducer.Unknown)]
    public void OtherProducersReadOnlyTheCoreFormat(string? name, TapeProducer producer)
    {
        if (TestTapes.Find(Coop) == null) return;
        var ours = WithRecorder("spgn-recorder");
        var tape = WithRecorder(name);
        Assert.Equal(producer, tape.Header.Producer);
        Assert.True(tape.CrcValid);

        // Result 3 and integrity key 8 are ours: unknown here.
        Assert.Equal(3, tape.Header.ResultValue);
        Assert.Null(tape.Header.Result);
        Assert.Null(tape.Header.ResumeAnchor);

        // Kind 13 is an unknown kind: kept as a plain record, not a NetMessageRecord.
        Assert.Equal(ours.Records.Count, tape.Records.Count);
        Assert.Empty(tape.Records.OfType<NetMessageRecord>());
        var kind13 = tape.Records.Where(r => r.KindValue == (int)RecordKind.NetMessage).ToList();
        Assert.Equal(ours.Records.OfType<NetMessageRecord>().Count(), kind13.Count);
        Assert.All(kind13, r => Assert.Null(r.Kind));

        // Extension keys inside core records read as absent.
        Assert.All(tape.Records.OfType<BoundaryRecord>(), b => Assert.Null(b.PlayerStates));
        Assert.All(tape.Records.OfType<RewardClaimRecord>(), r => Assert.Null(r.Owner));
        Assert.All(tape.Records.OfType<ShopBuyRecord>(), r => Assert.Null(r.Owner));
        Assert.All(tape.Records.OfType<RestOptionRecord>(), r => Assert.Null(r.Owner));
        Assert.All(tape.Records.OfType<ActionRecord>(), a => Assert.Null(a.GameActionId));
        Assert.All(tape.Records.OfType<AuxRecord>(), a => { Assert.Null(a.GameActionId); Assert.Null(a.HookId); Assert.Null(a.ActionType); });

        // Core fields still read: players come from the per-player RNG counters (key 4).
        Assert.Equal(ours.PlayerIds, tape.PlayerIds);
        Assert.Equal(ours.Records.OfType<ActionRecord>().Select(a => a.Owner), tape.Records.OfType<ActionRecord>().Select(a => a.Owner));

        // The script skips the unknown records and has no resume point.
        var script = ReplayScript.Build(tape);
        Assert.Null(script.ResumePoint);
        var roles = script.Steps.ToDictionary(s => s.Record.Index, s => s.Role);
        // (Discarded for one inside the attempt a save and quit undid, by the core session-record rule.)
        Assert.All(kind13, r => Assert.Contains(roles[r.Index], new[] { StepRole.Info, StepRole.Discarded }));
    }

    [Fact]
    public void ProducerFromName()
    {
        Assert.Equal(TapeProducer.Ours, TapeProducers.FromName("spgn-recorder"));
        Assert.Equal(TapeProducer.Ours, TapeProducers.FromName("cairn-recorder"));
        Assert.Equal(TapeProducer.Spirebird, TapeProducers.FromName("spirebird-recorder"));
        Assert.Equal(TapeProducer.Unknown, TapeProducers.FromName("Cairn Recorder"));
        Assert.Equal(TapeProducer.Unknown, TapeProducers.FromName(""));
        Assert.Equal(TapeProducer.Unknown, TapeProducers.FromName(null));
    }
}
