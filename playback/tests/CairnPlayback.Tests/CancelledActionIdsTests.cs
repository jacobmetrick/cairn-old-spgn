using System.Text;
using CairnPlayback;
using Spgn;
using Xunit;

/// <summary>
/// Cairn E18 in Playback: the action IDs the recording's game gave to actions it cancelled (aux <c>action_cancelled</c>)
/// are skipped when the replay's game hands out IDs, per tape session.
/// </summary>
public class CancelledActionIdsTests
{
    private static Dictionary<object, object?> Aux(string type, long id) =>
        new() { [0L] = 5L, [1L] = 1L, [2L] = type, [3L] = 1L, [8L] = id };

    private static Dictionary<object, object?> Session() => new() { [0L] = 4L, [1L] = 1L, [2L] = 1700000000L };

    private static SpgnTape Tape(params Dictionary<object, object?>[] records)
    {
        var header = new Dictionary<object, object?> { [1L] = "SEED", [2L] = "v0.114.0", [6L] = new List<object?> { "cairn-recorder", "0.5.4" } };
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

    private static uint Next(uint next) => CancelledActionIds.Skip(next);

    [Fact]
    public void CancelledIdsAreSkippedInTheirOwnSession()
    {
        // Session 1 cancelled IDs 5 and 6 (a fight that ended with two card plays queued); session 2, after a resume,
        // cancelled ID 2. Hook actions and resumes name IDs too, but those actions ran: they are not skipped.
        var tape = Tape(
            Aux(AuxRecord.HookAction, 4),
            Aux(AuxRecord.ActionCancelled, 5),
            Aux(AuxRecord.ActionCancelled, 6),
            Aux(AuxRecord.ActionResumed, 4),
            Session(),
            Aux(AuxRecord.ActionCancelled, 2));
        try
        {
            var log = new List<string>();
            Assert.Equal(3, CancelledActionIds.Begin(tape, 1, log.Add));
            Assert.Equal(4u, Next(4));
            Assert.Equal(7u, Next(5));
            Assert.Equal(2, log.Count);
            Assert.Equal(2u, Next(2));

            int resumedAt = tape.Records.OfType<SessionRecord>().Single().Index + 1;
            CancelledActionIds.EnterSessionOf(resumedAt);
            Assert.Equal(3u, Next(2));
            Assert.Equal(5u, Next(5));

            CancelledActionIds.End();
            Assert.Equal(2u, Next(2));
        }
        finally
        {
            CancelledActionIds.End();
        }
    }

    [Fact]
    public void ATapeWithoutCancellationsSkipsNothing()
    {
        var tape = Tape(Aux(AuxRecord.HookAction, 0));
        Assert.Equal(0, CancelledActionIds.Begin(tape, 1, _ => { }));
        Assert.Equal(0u, Next(0));
    }
}
