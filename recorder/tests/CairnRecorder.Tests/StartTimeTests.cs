using Spgn;
using SpgnWriter;
using Xunit;

/// <summary>
/// The run's start time (run params key 9, spgn-spec E16): the game's <c>start_time</c>, which names the run-history
/// file <c>&lt;start_time&gt;.run</c> a replayer needs for a tape recorded from a continued save.
/// </summary>
public class StartTimeTests
{
    private const long Start = 1791409887;

    private static SpgnTape Tape(RunParamsInfo rp, string recorder = Recorder.Name)
    {
        var preamble = new PreambleInfo { Seed = "S", RunParams = rp, RecorderName = recorder };
        var record = CborEncoder.Encode(TapeRecords.Preamble(preamble));
        var read = TapeRecords.ReadPreamble(new CborMap((Dictionary<object, object?>)new CborReader(record, 0).Read()!));
        Assert.Equal(rp.StartTime, read.RunParams.StartTime);
        return SpgnTape.Parse(TapeBuilder.Build(TapeBuilder.Header(read, new FinalizeInfo()), new[] { record }));
    }

    [Fact]
    public void PreambleAndHeaderCarryTheStartTime()
    {
        var tape = Tape(new RunParamsInfo { Characters = new() { "CHARACTER.DEFECT" }, StartTime = Start });
        Assert.True(tape.CrcValid);
        Assert.Equal(Start, tape.Header.RunParams.StartTime);
    }

    [Fact]
    public void LeftOutWhenUnknown()
    {
        var rp = new RunParamsInfo { Characters = new() { "CHARACTER.DEFECT" } };
        Assert.DoesNotContain(rp.ToCbor(), kv => kv.Key == 9);
        Assert.Null(Tape(rp).Header.RunParams.StartTime);
    }

    [Fact]
    public void CostsSixBytesInEachOfPreambleAndHeader()
    {
        var without = new RunParamsInfo { Characters = new() { "CHARACTER.DEFECT" } };
        var with = new RunParamsInfo { Characters = new() { "CHARACTER.DEFECT" }, StartTime = Start };
        Assert.Equal(6, CborEncoder.Encode(with.ToCbor()).Length - CborEncoder.Encode(without.ToCbor()).Length);
    }

    [Fact]
    public void AnotherProducersKey9IsNotReadAsTheStartTime()
    {
        var tape = Tape(new RunParamsInfo { StartTime = Start }, recorder: "spirebird");
        Assert.Null(tape.Header.RunParams.StartTime);
    }
}
