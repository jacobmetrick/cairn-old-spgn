using Spgn;
using SpgnWriter;
using Xunit;

/// <summary>
/// The run's acts (spgn-spec E19): run params key 10 in the preamble and header, session key 10 on a resume. The act
/// draw depends on the profile, the players' unlocks and any mod that changes it, so a replayer needs the recorded list.
/// </summary>
public class ActsTests
{
    private const ulong Me = 1;
    private static readonly Dictionary<int, long> Rng = new() { { 0, 1 } };
    private static readonly Dictionary<ulong, IReadOnlyDictionary<int, long>> Players = new() { { Me, Rng } };
    private static readonly List<string> Acts = new() { "ACT.OVERGROWTH", "ACT.HIVE", "ACT.GLORY" };

    private static CMap Preamble(List<string>? acts, string recorder = Recorder.Name) => TapeRecords.Preamble(new PreambleInfo
    {
        Seed = "ACTS",
        RecorderName = recorder,
        RunParams = new RunParamsInfo { Characters = new() { "CHARACTER.DEFECT" }, Acts = acts },
    });

    private static (byte[] Bytes, SpgnTape Tape) Finish(params CMap[] records) =>
        TapeBuilder.FromJournal(JournalReader.Read(records.SelectMany(r => CborEncoder.Encode(r)).ToArray()),
            _ => new FinalizeInfo { Result = TapeResult.InProgress });

    [Fact]
    public void PreambleAndHeaderCarryTheActsInOrder()
    {
        var (bytes, tape) = Finish(Preamble(Acts), TapeRecords.Boundary(1, BoundaryType.RunStart, Rng, Players, 0, 0, ""));
        Assert.True(SpgnTape.Parse(bytes).CrcValid);
        Assert.Equal(Acts, tape.Header.RunParams.Acts);
    }

    [Fact]
    public void ARoundTripThroughTheJournalKeepsThem()
    {
        var rp = new RunParamsInfo { Acts = Acts };
        var read = RunParamsInfo.FromCbor(new CborMap((Dictionary<object, object?>)new CborReader(CborEncoder.Encode(rp.ToCbor()), 0).Read()!));
        Assert.Equal(Acts, read.Acts);
    }

    [Fact]
    public void LeftOutWhenUnknown()
    {
        var rp = new RunParamsInfo { Characters = new() { "CHARACTER.DEFECT" } };
        Assert.DoesNotContain(rp.ToCbor(), kv => kv.Key == 10);
        var (bytes, tape) = Finish(Preamble(null));
        Assert.True(SpgnTape.Parse(bytes).CrcValid);
        Assert.Null(tape.Header.RunParams.Acts);
    }

    [Fact]
    public void ASessionRecordCarriesTheResumedRunsActs()
    {
        var resumed = new List<string> { "ACT.OVERGROWTH", "ACT.HIVE", "ACT.UNDERDOCKS" };
        var (bytes, tape) = Finish(Preamble(Acts), TapeRecords.Session(1, 1, Rng, Players, acts: resumed));
        Assert.True(SpgnTape.Parse(bytes).CrcValid);
        var session = tape.Records.OfType<SessionRecord>().Single();
        Assert.Equal(resumed, session.Acts);
        Assert.Equal(Acts, tape.Header.RunParams.Acts);
    }

    [Fact]
    public void AnotherProducersKey10IsNotReadAsActs()
    {
        var (_, tape) = Finish(Preamble(Acts, recorder: "spirebird"), TapeRecords.Session(1, 1, Rng, Players, acts: Acts));
        Assert.Null(tape.Header.RunParams.Acts);
        Assert.Null(tape.Records.OfType<SessionRecord>().Single().Acts);
    }
}
