using Spgn;
using SpgnDiff;
using SpgnWriter;
using Xunit;

public class DiffToolTests
{
    private static string? SmallTape() => TestTapes.All().FirstOrDefault(p => Path.GetFileName(p).StartsWith("REWZXLEPV5VT_", StringComparison.Ordinal));

    /// <summary>Rebuilds a tape with an edited header and edited records, re-encoding everything else unchanged.</summary>
    private static SpgnTape Rebuild(SpgnTape tape, Action<Dictionary<object, object?>> editHeader, Func<List<Dictionary<object, object?>>, List<Dictionary<object, object?>>> editRecords)
    {
        var header = new Dictionary<object, object?>(tape.Header.Raw.Raw);
        editHeader(header);
        var records = editRecords(tape.Records.Select(r => new Dictionary<object, object?>(r.Raw.Raw)).ToList());
        var headerMap = new CMap();
        foreach (var (k, v) in header) headerMap.Add((long)k, v);
        return SpgnTape.Parse(TapeBuilder.Build(headerMap, records.Select(r => CborEncoder.Encode(r)).ToList()));
    }

    [Fact]
    public void ATapeComparedWithItselfHasNoDifferences()
    {
        if (SmallTape() is not { } path) return;
        var tape = SpgnTape.Load(path);
        var result = TapeComparer.Compare(tape, tape);
        Assert.Empty(result.Differences);
        Assert.Equal(tape.Records.Count, result.IdenticalRecords);
    }

    [Fact]
    public void KnownRecorderDifferencesAreExpected()
    {
        if (SmallTape() is not { } path) return;
        var tape = SpgnTape.Load(path);
        var ours = Rebuild(tape,
            h =>
            {
                h[6L] = new List<object?> { Recorder.Name, Recorder.Version };
                var integrity = new Dictionary<object, object?>((Dictionary<object, object?>)h[9L]!) { [7L] = false, [2L] = 1L };
                h[9L] = integrity;
            },
            records =>
            {
                records[0][6L] = new List<object?> { Recorder.Name, Recorder.Version };
                records[0][8L] = 123L;
                string text = (string)records[1][2L]!;
                records[1][2L] = $"# {Recorder.Name} {Recorder.Version} net-id table" + text[text.IndexOf('\n')..];
                return records;
            });
        var result = TapeComparer.Compare(tape, ours);
        Assert.True(result.Unexpected == 0, string.Join(Environment.NewLine, result.Differences.Where(d => d.Kind == DiffKind.Unexpected)));
        Assert.Contains(result.Differences, d => d.Path == "header.9.7");
        Assert.Contains(result.Differences, d => d.Path == "header.9.2");
        Assert.Contains(result.Differences, d => d.Reason == "ID table title line names the recorder");
    }

    [Fact]
    public void CombatStateDumpsAreExpectedOnlyWhenOneSideHasNone()
    {
        var withDump = new Dictionary<object, object?> { [0L] = 7L, [1L] = 1L, [2L] = 3L, [3L] = 9L, [4L] = "ctx", [5L] = "AAAA", [6L] = "state" };
        var otherDump = new Dictionary<object, object?>(withDump) { [5L] = "BBBB" };
        var noDump = new Dictionary<object, object?> { [0L] = 7L, [1L] = 1L, [2L] = 3L, [3L] = 9L, [4L] = "ctx" };
        SpgnTape Tape(Dictionary<object, object?> r) =>
            SpgnTape.Parse(TapeBuilder.Build(new CMap { { 1, "S" } }, new[] { CborEncoder.Encode(r) }));

        Assert.Equal(0, TapeComparer.Compare(Tape(withDump), Tape(noDump)).Unexpected);
        Assert.Equal(1, TapeComparer.Compare(Tape(withDump), Tape(otherDump)).Unexpected);
    }

    [Fact]
    public void MissingAndChangedRecordsAreUnexpected()
    {
        if (SmallTape() is not { } path) return;
        var tape = SpgnTape.Load(path);
        int actionAt = tape.Records.ToList().FindIndex(r => r is ActionRecord);
        int boundaryAt = tape.Records.ToList().FindIndex(r => r is BoundaryRecord { State: not null });
        var edited = Rebuild(tape, _ => { }, records =>
        {
            var state = new Dictionary<object, object?>((Dictionary<object, object?>)records[boundaryAt][9L]!) { [3L] = 12345L };
            records[boundaryAt][9L] = state;
            records.RemoveAt(actionAt);
            return records;
        });
        var result = TapeComparer.Compare(tape, edited);
        Assert.Contains(result.Differences, d => d.Kind == DiffKind.Unexpected && d.Path == $"left #{actionAt}");
        Assert.Contains(result.Differences, d => d.Kind == DiffKind.Unexpected && d.Path.EndsWith(".9.3", StringComparison.Ordinal) && d.Right == "12345");
        // Every other record still aligns, despite the shifted anchors.
        Assert.Equal(tape.Records.Count - 1, result.MatchedRecords);
    }
}
