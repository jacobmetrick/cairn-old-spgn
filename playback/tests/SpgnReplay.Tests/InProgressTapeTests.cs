using System.Text;
using Spgn;
using Xunit;

/// <summary>
/// In-progress tapes (spgn-recorder c617d78: result 3, integrity key 8 = the resume point's room-entry anchor). No real
/// one has been recorded yet, so these tests turn a finished tape into one: same body, header result 3, floor and
/// anchor of a chosen room entry, CRC recomputed. That is what the recorder writes at that room entry, except that a
/// real in-progress tape also lacks the records after it that the final tape has (inferred from its docs).
/// </summary>
public class InProgressTapeTests
{
    private const string Solo = "N5WQALPVD6BR";
    private const string Resumed = "4G3Q4R4AM4TA";

    /// <summary>The tape with its header changed to an in-progress one resuming at <paramref name="resume"/> (or with no anchor).</summary>
    internal static SpgnTape InProgress(string seed, BoundaryRecord? resume, Action<Dictionary<object, object?>>? edit = null) =>
        TapeRewrite.WithHeader(seed, header =>
        {
            var claims = (Dictionary<object, object?>)header[7L]!;
            claims[1L] = 3L;
            if (resume?.TotalFloor is { } floor) claims[2L] = (long)floor;
            var integrity = (Dictionary<object, object?>)header[9L]!;
            if (resume != null) integrity[8L] = resume.Anchor;
            edit?.Invoke(header);
        });

    private static BoundaryRecord RoomEnter(SpgnTape tape, int nth) =>
        tape.Records.OfType<BoundaryRecord>().Where(b => b.Type == BoundaryType.RoomEnter).ElementAt(nth);

    [TapeFact(Solo)]
    public void HeaderReadsResultAndResumeAnchor()
    {
        var finished = SpgnTape.Load(TestTapes.Path(Solo));
        var room = RoomEnter(finished, 20);
        var tape = InProgress(Solo, room);
        Assert.True(tape.CrcValid);
        Assert.Equal(TapeResult.InProgress, tape.Header.Result);
        Assert.Equal(room.Anchor, tape.Header.ResumeAnchor);
        Assert.Equal(room.TotalFloor, tape.Header.ClaimedFloor);
        Assert.Null(finished.Header.ResumeAnchor);
        Assert.Equal(nameof(TapeResult.InProgress), ReplayScript.Build(tape).Source.Result);
    }

    /// <summary>Everything after the resume point is discarded; everything before it keeps its role.</summary>
    [TapeFact(Solo)]
    public void RecordsAfterTheResumePointAreDiscarded()
    {
        var finished = ReplayScript.Build(SpgnTape.Load(TestTapes.Path(Solo)));
        var room = RoomEnter(finished.Tape!, 20);
        var script = ReplayScript.Build(InProgress(Solo, room));
        Assert.Null(finished.ResumePoint);
        Assert.Equal(room.Index, script.ResumePoint!.Index);
        var roles = script.Steps.ToDictionary(s => s.Record.Index, s => s.Role);
        var finishedRoles = finished.Steps.ToDictionary(s => s.Record.Index, s => s.Role);
        foreach (var (index, role) in roles)
            Assert.Equal(index > room.Index ? StepRole.Discarded : finishedRoles[index], role);
        Assert.True(script.DecisionCount < finished.DecisionCount);
        // Anchors are not unique on a tape (several records can share one), which is why the match is on RoomEnter.
        Assert.Contains(finished.Tape!.Records.Where(r => r.Anchor >= 0).GroupBy(r => r.Anchor), g => g.Count() > 1);
    }

    /// <summary>Before the first room entry there is no anchor, and nothing is discarded.</summary>
    [TapeFact(Solo)]
    public void WithoutAnAnchorNothingIsDiscarded()
    {
        var finished = ReplayScript.Build(SpgnTape.Load(TestTapes.Path(Solo)));
        var script = ReplayScript.Build(InProgress(Solo, null));
        Assert.Null(script.Tape!.Header.ResumeAnchor);
        Assert.Null(script.ResumePoint);
        Assert.Equal(finished.Steps.Select(s => s.Role), script.Steps.Select(s => s.Role));
    }

    /// <summary>
    /// Anchors restart after a save and quit, so the same anchor can belong to room entries in different sessions; the
    /// resume point is the last one (after a resume, the echoed room entry).
    /// </summary>
    [TapeFact(Resumed)]
    public void TheLastRoomEntryWithTheAnchorIsTheResumePoint()
    {
        var finished = SpgnTape.Load(TestTapes.Path(Resumed));
        var rooms = finished.Records.OfType<BoundaryRecord>().Where(b => b.Type == BoundaryType.RoomEnter).ToList();
        var shared = rooms.GroupBy(b => b.Anchor).FirstOrDefault(g => g.Count() > 1);
        Assert.NotNull(shared);
        var script = ReplayScript.Build(InProgress(Resumed, shared!.First()));
        Assert.Equal(shared!.Last().Index, script.ResumePoint!.Index);
    }
}

/// <summary>Test copies of tapes with an edited header (same body, CRC recomputed).</summary>
internal static class TapeRewrite
{
    public static SpgnTape WithHeader(string seed, Action<Dictionary<object, object?>> edit)
    {
        var bytes = File.ReadAllBytes(TestTapes.Path(seed));
        int headerLength = (int)BitConverter.ToUInt32(bytes, 6);
        var header = (Dictionary<object, object?>)new CborReader(bytes, 10).Read()!;
        edit(header);
        var encoded = Cbor.Encode(header);
        var rest = bytes.AsSpan(10 + headerLength, bytes.Length - 10 - headerLength - 4);
        var output = new List<byte>(bytes.Length);
        output.AddRange(bytes.AsSpan(0, 6).ToArray());
        output.AddRange(BitConverter.GetBytes((uint)encoded.Length));
        output.AddRange(encoded);
        output.AddRange(rest.ToArray());
        output.AddRange(BitConverter.GetBytes(Crc32C.Compute(output.ToArray())));
        return SpgnTape.Parse(output.ToArray());
    }

    /// <summary>Sets header key 6 to <c>[name, version]</c>, or removes it when <paramref name="name"/> is null.</summary>
    public static void SetRecorder(Dictionary<object, object?> header, string? name)
    {
        if (name == null) header.Remove(6L);
        else header[6L] = new List<object?> { name, "9.9.9" };
    }
}

/// <summary>A minimal CBOR encoder for the values <see cref="CborReader"/> produces, to rewrite tape headers in tests.</summary>
internal static class Cbor
{
    public static byte[] Encode(object? value)
    {
        var output = new List<byte>();
        Write(output, value);
        return output.ToArray();
    }

    private static void Write(List<byte> o, object? v)
    {
        switch (v)
        {
            case null: o.Add(0xf6); break;
            case bool b: o.Add(b ? (byte)0xf5 : (byte)0xf4); break;
            case long l when l >= 0: Head(o, 0, (ulong)l); break;
            case long l: Head(o, 1, (ulong)(-1 - l)); break;
            case int i: Write(o, (long)i); break;
            case byte[] bytes: Head(o, 2, (ulong)bytes.Length); o.AddRange(bytes); break;
            case string s: { var b = Encoding.UTF8.GetBytes(s); Head(o, 3, (ulong)b.Length); o.AddRange(b); break; }
            case List<object?> list: Head(o, 4, (ulong)list.Count); foreach (var x in list) Write(o, x); break;
            case Dictionary<object, object?> map:
                Head(o, 5, (ulong)map.Count);
                foreach (var (k, x) in map) { Write(o, k); Write(o, x); }
                break;
            case double d: o.Add(0xfb); o.AddRange(BitConverter.GetBytes(BitConverter.DoubleToInt64Bits(d)).Reverse()); break;
            default: throw new NotSupportedException(v.GetType().Name);
        }
    }

    private static void Head(List<byte> o, int major, ulong value)
    {
        byte m = (byte)(major << 5);
        if (value < 24) o.Add((byte)(m | (byte)value));
        else if (value <= byte.MaxValue) { o.Add((byte)(m | 24)); o.Add((byte)value); }
        else if (value <= ushort.MaxValue) { o.Add((byte)(m | 25)); o.Add((byte)(value >> 8)); o.Add((byte)value); }
        else if (value <= uint.MaxValue) { o.Add((byte)(m | 26)); for (int s = 24; s >= 0; s -= 8) o.Add((byte)(value >> s)); }
        else { o.Add((byte)(m | 27)); for (int s = 56; s >= 0; s -= 8) o.Add((byte)(value >> s)); }
    }
}
