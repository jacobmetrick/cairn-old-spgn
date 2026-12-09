using Spgn;
using Xunit;

/// <summary>
/// Tapes that were not written to the end (TESTING.md's incomplete-tape warning; TEST-PLAN.md section 5 checked the
/// flag by hand on 2026-12-03). Two kinds:
/// <list type="bullet">
/// <item>The Recorder knew: a run that ended without its run-end record, a journal whose half-written last record was
/// dropped, a recorder fault. It writes the tape whole and sets the incomplete flag (integrity key 6); Playback replays
/// it with the warning. <see cref="RecordingDamageTests"/> has the flag's own cases.</item>
/// <item>The file itself is cut short: copied while it was still being written, or cut off. It has no trustworthy flag,
/// so Playback refuses it with a message that says it was cut short, wherever it ends, and never replays the part it
/// could read.</item>
/// </list>
/// Fixtures are the spec vectors, cut and edited in code.
/// </summary>
public class IncompleteTapeTests
{
    private static byte[] Vector(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Vectors", name));

    public static TheoryData<string> Vectors() => new() { "cairn-console.spgn", "cairn-attention.spgn", "cairn-timing.spgn" };

    private static T OnDisk<T>(byte[] bytes, Func<string, T> use)
    {
        string path = Path.Combine(Path.GetTempPath(), $"cairn-test-{Guid.NewGuid():N}.spgn");
        File.WriteAllBytes(path, bytes);
        try { return use(path); }
        finally { File.Delete(path); }
    }

    [Theory]
    [MemberData(nameof(Vectors))]
    public void ACompleteTapeLoadsWithoutAWarning(string name)
    {
        var (journal, tape) = OnDisk(Vector(name), Recording.Load);
        Assert.True(tape!.CrcValid);
        Assert.False(tape.Header.Incomplete);
        Assert.Null(RecordingDamage.Of(journal, tape));
        Assert.Null(ReplayScript.Build(tape).Source.Damage);
    }

    /// <summary>Every shorter length of a whole tape, the empty file to one byte short of the CRC.</summary>
    [Theory]
    [MemberData(nameof(Vectors))]
    public void ATapeCutShortAnywhereIsRefusedAsCutShort(string name)
    {
        byte[] whole = Vector(name);
        for (int length = 0; length < whole.Length; length++)
        {
            var ex = Assert.Throws<FormatException>(() => SpgnTape.Parse(whole[..length]));
            Assert.True(ex.Message.StartsWith("The tape is cut short", StringComparison.Ordinal), $"cut at {length} of {whole.Length}: {ex.Message}");
        }
    }

    /// <summary>A copy made while the last record was being written: the records so far are there, the rest is not.</summary>
    [Theory]
    [MemberData(nameof(Vectors))]
    public void ATapeCutMidRecordIsRefusedFromDisk(string name)
    {
        byte[] whole = Vector(name);
        var records = SpgnTape.Parse(whole).Records;
        Assert.True(records.Count >= 2);
        foreach (int cut in new[] { records[^1].Offset + 1, records[records.Count / 2].Offset + 1, whole.Length - 4 })
        {
            var ex = Assert.Throws<FormatException>(() => OnDisk(whole[..cut], Recording.Load));
            Assert.Contains($"the file ends after {cut} bytes, before the end of its records and CRC", ex.Message);
            Assert.Contains("not written to the end", ex.Message);
        }
    }

    /// <summary>A file that is not a tape at all is still told apart from one cut short.</summary>
    [Fact]
    public void AFileThatIsNotATapeIsNotCalledCutShort()
    {
        var ex = Assert.Throws<FormatException>(() => SpgnTape.Parse("{\"t\":\"header\"}"u8.ToArray()));
        Assert.Equal("Not an .spgn file (missing SPGN magic).", ex.Message);
    }

    private static Dictionary<object, object?> Room(int floor) => SyntheticTape.Boundary(BoundaryType.RoomEnter, floor, "CombatRoom");
    private static Dictionary<object, object?> RunEnd(int floor) => SyntheticTape.Boundary(BoundaryType.RunEnd, floor);

    private static Action<Dictionary<object, object?>> Header(long result, bool incomplete) => header =>
    {
        if (header.GetValueOrDefault(7L) is not Dictionary<object, object?> claims) header[7L] = claims = new();
        claims[1L] = result;
        header[9L] = new Dictionary<object, object?> { [1L] = 1L, [5L] = 0L, [6L] = incomplete };
        TapeRewrite.SetRecorder(header, "cairn-recorder");
    };

    /// <summary>
    /// A run that stopped without its run-end record: the Recorder finalizes it as abandoned and flagged, and Playback
    /// warns. The same records with their run-end record and no flag replay without one.
    /// </summary>
    [Fact]
    public void ATapeWithoutItsRunEndRecordIsFlaggedAndWarned()
    {
        var stopped = SyntheticTape.Build(Header((long)TapeResult.Abandoned, incomplete: true), Room(1), Room(2));
        Assert.DoesNotContain(stopped.Records, r => r is BoundaryRecord { Type: BoundaryType.RunEnd });
        var damage = ReplayScript.Build(stopped).Source.Damage!;
        Assert.True(damage.Incomplete);
        Assert.StartsWith("Warning: the recording was flagged incomplete.", damage.Warning());

        var ended = SyntheticTape.Build(Header((long)TapeResult.Defeat, incomplete: false), Room(1), Room(2), RunEnd(2));
        Assert.Contains(ended.Records, r => r is BoundaryRecord { Type: BoundaryType.RunEnd });
        Assert.Null(ReplayScript.Build(ended).Source.Damage);
    }

    /// <summary>
    /// An in-progress tape (result 3) has no run-end record because the run has not ended, not because the recording
    /// is damaged: unflagged, it replays to its resume point without the warning. Flagged (a recorder fault so far),
    /// it warns like any other.
    /// </summary>
    [Fact]
    public void AnInProgressTapeIsNotIncompleteUnlessFlagged()
    {
        var running = SyntheticTape.Build(Header((long)TapeResult.InProgress, incomplete: false), Room(1), Room(2));
        Assert.Equal(TapeResult.InProgress, running.Header.Result);
        Assert.Null(RecordingDamage.Of(running));

        var faulted = SyntheticTape.Build(Header((long)TapeResult.InProgress, incomplete: true), Room(1), Room(2));
        Assert.True(RecordingDamage.Of(faulted)!.Incomplete);
    }
}
