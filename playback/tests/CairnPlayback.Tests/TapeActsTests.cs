using System.Text;
using CairnPlayback;
using Spgn;
using Xunit;

/// <summary>
/// Cairn E19 in Playback: the run's acts from run params key 10 (header) and session key 10, read only on Cairn tapes;
/// a recorded act the game lacks is reported.
/// </summary>
public class TapeActsTests
{
    private static readonly List<object?> Acts = new() { "ACT.OVERGROWTH", "ACT.HIVE", "ACT.GLORY" };

    private static Dictionary<object, object?> Session(List<object?>? acts)
    {
        var s = new Dictionary<object, object?> { [0L] = 4L, [1L] = 1L, [2L] = 1700000000L };
        if (acts != null) s[10L] = acts;
        return s;
    }

    private static SpgnTape Tape(List<object?>? acts, string producer = "cairn-recorder", params Dictionary<object, object?>[] records)
    {
        var runParams = new Dictionary<object, object?> { [1L] = new List<object?> { "CHARACTER.DEFECT" } };
        if (acts != null) runParams[10L] = acts;
        var header = new Dictionary<object, object?>
        {
            [1L] = "SEED", [2L] = "v0.114.0", [5L] = runParams, [6L] = new List<object?> { producer, "0.5.5" },
        };
        var body = new List<object?> { new Dictionary<object, object?> { [0L] = 0L, [1L] = "SEED", [2L] = "v0.114.0" } };
        body.AddRange(records);
        byte[] h = Cbor.Encode(header), b = Cbor.Encode(body);
        var o = new List<byte>(Encoding.ASCII.GetBytes("SPGN")) { 0, 2 };
        o.AddRange(BitConverter.GetBytes((uint)h.Length));
        o.AddRange(h);
        o.Add((byte)'V');
        o.AddRange(BitConverter.GetBytes((uint)b.Length));
        o.AddRange(b);
        o.AddRange(BitConverter.GetBytes(Crc32C.Compute(o.ToArray())));
        return SpgnTape.Parse(o.ToArray());
    }

    [Fact]
    public void TheSourceCarriesTheTapesActsInOrder()
    {
        var tape = Tape(Acts);
        Assert.True(tape.CrcValid);
        Assert.Equal(new[] { "ACT.OVERGROWTH", "ACT.HIVE", "ACT.GLORY" }, ReplaySource.FromTape(tape).Acts);
    }

    [Fact]
    public void AnOlderTapeHasNoActs()
    {
        Assert.Null(ReplaySource.FromTape(Tape(null)).Acts);
    }

    [Fact]
    public void TheHeaderRowCarriesTheActsForTheSimulator()
    {
        Assert.Equal(new[] { "ACT.OVERGROWTH", "ACT.HIVE", "ACT.GLORY" },
            (IEnumerable<string>)TapeRows.HeaderOf(Tape(Acts), "t.spgn")["acts"]!);
        Assert.Null(TapeRows.HeaderOf(Tape(null), "t.spgn")["acts"]);
    }

    [Fact]
    public void AnotherProducersKey10IsNotRead()
    {
        var tape = Tape(Acts, "spirebird", Session(Acts));
        Assert.Null(ReplaySource.FromTape(tape).Acts);
        Assert.Null(tape.Records.OfType<SessionRecord>().Single().Acts);
    }

    [Fact]
    public void AnActTheGameLacksIsNamed()
    {
        var ids = new[] { "ACT.OVERGROWTH", "ACT.SOME_MOD-ACT", "ACT.GLORY", "ACT.SOME_MOD-ACT" };
        Assert.Equal(new[] { "ACT.SOME_MOD-ACT" }, TapeActs.Missing(ids, id => !id.Contains("SOME_MOD")));
        Assert.Empty(TapeActs.Missing(ids, _ => true));
        Assert.Equal(ids.Distinct(), TapeActs.Missing(ids, _ => throw new InvalidOperationException()));
    }

    [Fact]
    public void AResumeWithOtherActsIsFound()
    {
        var same = Tape(Acts, records: Session(Acts));
        Assert.Null(TapeActs.ChangedAtResume(same));

        var other = new List<object?> { "ACT.OVERGROWTH", "ACT.HIVE", "ACT.UNDERDOCKS" };
        var changed = TapeActs.ChangedAtResume(Tape(Acts, records: new[] { Session(Acts), Session(other) }));
        Assert.NotNull(changed);
        Assert.Equal(2, changed!.Value.Record.Index);
        Assert.Equal("ACT.UNDERDOCKS", changed.Value.Acts[2]);

        Assert.Null(TapeActs.ChangedAtResume(Tape(Acts, records: Session(null))));
    }
}
