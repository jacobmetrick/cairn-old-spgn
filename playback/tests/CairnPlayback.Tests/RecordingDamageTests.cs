using Spgn;
using Spgn.Codex;
using Xunit;

/// <summary>
/// Recordings that say they were damaged: integrity keys 5 and 6 and Fault records on a tape, <c>hook_error</c> and
/// <c>hook_lost</c> rows in a Spire Codex journal. Everything is built here; no real recording is needed.
/// </summary>
public class RecordingDamageTests
{
    private static Dictionary<object, object?> Fault(string message) => new() { [0L] = (long)RecordKind.Fault, [2L] = message };

    private static Dictionary<object, object?> Room(int floor) => SyntheticTape.Boundary(BoundaryType.RoomEnter, floor, "CombatRoom");

    private static Action<Dictionary<object, object?>> Integrity(long? faults, bool? incomplete, string? recorder = "cairn-recorder") => header =>
    {
        var integrity = new Dictionary<object, object?> { [1L] = 1L };
        if (faults is { } f) integrity[5L] = f;
        if (incomplete is { } i) integrity[6L] = i;
        header[9L] = integrity;
        TapeRewrite.SetRecorder(header, recorder);
    };

    [Theory]
    [InlineData("cairn-recorder")]
    [InlineData("spirebird-recorder")]
    public void AFlaggedTapeReportsItsFaultsWithPositions(string recorder)
    {
        var tape = SyntheticTape.Build(Integrity(2, true, recorder),
            Room(3), Fault("first: InvalidOperationException: a\r\n\tat B"), Room(7), Room(8), Fault("second: NullReferenceException"));
        var damage = ReplayScript.Build(tape).Source.Damage!;
        Assert.True(damage.Incomplete);
        Assert.Equal(2, damage.FaultCount);
        Assert.Equal(new[] { new RecordingFault(1, 3, "first: InvalidOperationException: a at B"), new RecordingFault(4, 8, "second: NullReferenceException") }, damage.Faults);
        Assert.Equal(1, damage.Nearest(0)!.Position);
        Assert.Equal(4, damage.Nearest(3)!.Position);
        Assert.Equal("the recording was flagged incomplete; nearest fault at record #4, floor 8: second: NullReferenceException", damage.DivergenceNote(3));
        Assert.DoesNotContain('\t', damage.Summary);
        Assert.DoesNotContain('\n', damage.Summary);
        Assert.Contains("flagged incomplete", damage.Warning());
        Assert.Contains("second: NullReferenceException", damage.Warning());
    }

    [Fact]
    public void TheIncompleteFlagAloneCounts()
    {
        var damage = RecordingDamage.Of(SyntheticTape.Build(Integrity(null, true), Room(1)))!;
        Assert.True(damage.Incomplete);
        Assert.Empty(damage.Faults);
        Assert.Null(damage.Nearest(0));
        Assert.Equal("the recording was flagged incomplete", damage.DivergenceNote(0));
        Assert.Equal("the recording was flagged incomplete; 0 fault(s)", damage.Summary);
    }

    [Fact]
    public void FaultsWithoutTheFlagCount()
    {
        var counted = RecordingDamage.Of(SyntheticTape.Build(Integrity(3, false), Room(1)))!;
        Assert.Equal(3, counted.FaultCount);
        var recorded = RecordingDamage.Of(SyntheticTape.Build(Integrity(null, null), Fault("x")))!;
        Assert.False(recorded.Incomplete);
        Assert.Equal(1, recorded.FaultCount);
        Assert.Contains("recorder faults", recorded.Warning());
    }

    [Fact]
    public void AHealthyTapeReportsNothing()
    {
        var tape = SyntheticTape.Build(Integrity(0, false), Room(1));
        Assert.Null(RecordingDamage.Of(tape));
        Assert.Null(ReplayScript.Build(tape).Source.Damage);
    }

    /// <summary>
    /// TEST-PLAN.md section 5 (2026-12-03), done by hand then: a copy of a tape edited to carry the incomplete flag and
    /// a Fault record, read from disk as the headless check reads it (<see cref="Recording.Load"/>). The flagged copy's
    /// damage column names the flag and the fault, a divergence after the fault carries the flag, and the untouched
    /// original reports nothing (the column's "-").
    /// </summary>
    [Fact]
    public void AFlaggedCopyOnDiskIsReportedAndTheOriginalIsNot()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"cairn-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            string original = Path.Combine(dir, "TESTSEED0001_original.spgn"), flagged = Path.Combine(dir, "TESTSEED0001_flagged.spgn");
            File.WriteAllBytes(original, SyntheticTape.Bytes(Integrity(0, false), Room(1), Room(2)));
            File.WriteAllBytes(flagged, SyntheticTape.Bytes(Integrity(1, true), Room(1), Fault("Hook failed: NullReferenceException"), Room(2)));

            var (originalJournal, originalTape) = Recording.Load(original);
            Assert.Null(RecordingDamage.Of(originalJournal, originalTape));
            Assert.Null(ReplayScript.Build(originalTape!).Source.Damage);

            var (journal, tape) = Recording.Load(flagged);
            Assert.True(tape!.CrcValid);
            var damage = RecordingDamage.Of(journal, tape)!;
            Assert.Equal("the recording was flagged incomplete; 1 fault(s); first at record #1, floor 1: Hook failed: NullReferenceException",
                damage.Summary);
            Assert.Equal("the recording was flagged incomplete; nearest fault at record #1, floor 1: Hook failed: NullReferenceException",
                damage.DivergenceNote(2));
            Assert.True(ReplayScript.Build(tape).Source.Damage!.Incomplete);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void TheWarningStaysShort()
    {
        var tape = SyntheticTape.Build(Integrity(4, true), Fault(new string('a', 500)), Fault("b"), Fault("b"), Fault("c"));
        var lines = RecordingDamage.Of(tape)!.Warning().Split('\n');
        Assert.Equal(4, lines.Length);
        Assert.All(lines.Skip(1), l => Assert.True(l.Length <= 100, l));
    }

    private static T Journal<T>(Func<CodexJournal, T> use, params string[] lines)
    {
        string path = Path.Combine(Path.GetTempPath(), $"cairn-test-{Guid.NewGuid():N}.jsonl");
        File.WriteAllLines(path, lines);
        try { return use(CodexJournal.Load(path)); }
        finally { File.Delete(path); }
    }

    private const string HookError = """{"t":"hook_error","floor":4,"hook":"CardPlayed","error":"NullReferenceException","message":"boom"}""";
    private const string HookLost = """{"t":"hook_lost","floor":6,"method":"Combat.Start","hook":"Postfix"}""";

    [Fact]
    public void ASinglePlayerJournalReportsItsHookRows()
    {
        var damage = Journal(j => CodexScript.Build(j).Source.Damage,
            """{"t":"header","replay_version":10,"seed":"S","character":"IRONCLAD"}""", HookError, HookLost)!;
        Assert.True(damage.IsJournal);
        Assert.False(damage.Incomplete);
        Assert.Equal(new[]
        {
            new RecordingFault(2, 4, "hook error in CardPlayed: NullReferenceException: boom"),
            new RecordingFault(3, 6, "hook lost: Combat.Start (Postfix)"),
        }, damage.Faults);
        Assert.StartsWith("the journal reports recorder errors; nearest fault at line 3, floor 6", damage.DivergenceNote(40));
    }

    [Fact]
    public void ATranslatedCoopJournalReportsItsHookRows()
    {
        var damage = Journal(j => ReplayScript.Build(CodexCoopTape.TryBuild(j)!).Source.Damage,
            """{"t":"header","replay_version":10,"seed":"S","player_count":2,"players":[{"player_slot":0,"character":"IRONCLAD","mine":true},{"player_slot":1,"character":"SILENT"}]}""",
            """{"t":"action","player_slot":0,"action_type":"NetEndPlayerTurnAction"}""", HookError)!;
        Assert.True(damage.IsJournal);
        Assert.Equal(3, Assert.Single(damage.Faults).Position);
    }

    [Fact]
    public void AJournalWithoutHookRowsReportsNothing() =>
        Assert.Null(Journal(j => RecordingDamage.Of(j, null), """{"t":"header","replay_version":10,"seed":"S","character":"IRONCLAD"}"""));
}
