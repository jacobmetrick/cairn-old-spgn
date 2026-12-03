namespace Spgn;

/// <summary>
/// When a record was written, in its clock segment (spgn-spec E12). <see cref="Ms"/> counts from the segment's start,
/// which was at <see cref="SegmentStartUnixMs"/> on the recording computer's wall clock.
/// </summary>
/// <param name="Segment">0 for the first timed segment of the tape, then 1, 2, … (a resume or a hand-off starts one).</param>
/// <param name="Ms">Milliseconds from the segment's start to this record.</param>
/// <param name="SegmentStartUnixMs">When the segment started, Unix ms (UTC).</param>
/// <param name="ThinkMs">On the local player's decisions: active ms the game had been waiting for this input (key 22).</param>
/// <param name="PausedMs">Of the gap since the previous record, ms with the game paused (key 25).</param>
/// <param name="UnfocusedMs">Of the gap since the previous record, ms with the window unfocused and the game not paused (key 26).</param>
/// <param name="InputLagMs">Ms between the input this record stands for and the record (key 27).</param>
/// <param name="FastMode">The game's fast-mode setting in effect (key 28.1, carried forward in the segment): <c>Normal</c>, <c>Fast</c>, <c>Instant</c>.</param>
/// <param name="TimeScaleMilli">The engine time scale in effect, in thousandths (key 28.2; 1000 = normal).</param>
public readonly record struct RecordTime(int Segment, long Ms, long SegmentStartUnixMs, long? ThinkMs,
    long PausedMs, long UnfocusedMs, long InputLagMs, string? FastMode = null, long? TimeScaleMilli = null)
{
    /// <summary>The record's wall-clock time, Unix ms (UTC).</summary>
    public long UnixMs => SegmentStartUnixMs + Ms;

    /// <summary>When the input this record stands for happened, in the segment's ms (the record's own time when no lag).</summary>
    public long InputMs => Ms - InputLagMs;
}

/// <summary>
/// Reads Cairn's decision timing (spgn-spec E12). Every record Cairn Recorder 0.3.0 and later writes carries key 23,
/// the milliseconds since the record before it; the first record of each clock segment also carries key 24, the
/// segment's start in Unix ms. A record without key 23 (an older recorder, or another producer) has no time and ends
/// the segment it is in. The keys are read only on tapes from our recorder.
/// </summary>
public static class TapeTiming
{
    public const long ThinkKey = 22;
    public const long DeltaKey = 23;
    public const long SegmentStartKey = 24;
    public const long PausedKey = 25;
    public const long UnfocusedKey = 26;
    public const long InputLagKey = 27;
    public const long SpeedKey = 28;

    private static long? Key(TapeRecord r, long key) => r.Producer == TapeProducer.Ours ? r.Raw.Long(key) : null;

    /// <summary>Ms since the previous record of the segment (key 23), or null when the record is not timed.</summary>
    public static long? DeltaMs(this TapeRecord r) => Key(r, DeltaKey);

    /// <summary>On a segment's first record: the segment's start, Unix ms (key 24).</summary>
    public static long? SegmentStartUnixMs(this TapeRecord r) => Key(r, SegmentStartKey);

    /// <summary>On the local player's decisions: active think time in ms (key 22).</summary>
    public static long? ThinkMs(this TapeRecord r) => Key(r, ThinkKey);

    /// <summary>True when any record of the tape is timed.</summary>
    public static bool HasTiming(SpgnTape tape) => tape.Records.Any(r => r.DeltaMs() != null);

    /// <summary>Each record's time, or null for a record outside any timed segment. Same order and length as the records.</summary>
    public static IReadOnlyList<RecordTime?> Times(IReadOnlyList<TapeRecord> records)
    {
        var times = new RecordTime?[records.Count];
        int segment = -1;
        bool inSegment = false;
        long start = 0, ms = 0;
        string? fastMode = null;
        long? timeScale = null;
        for (int i = 0; i < records.Count; i++)
        {
            var r = records[i];
            if (r.DeltaMs() is not { } delta || delta < 0)
            {
                inSegment = false;
                continue;
            }
            if (r.SegmentStartUnixMs() is { } unix)
            {
                segment++;
                inSegment = true;
                start = unix;
                ms = 0;
                fastMode = null;
                timeScale = null;
            }
            if (!inSegment) continue;
            ms += delta;
            if (r.Producer == TapeProducer.Ours && r.Raw.Map(SpeedKey) is { } speed)
            {
                fastMode = speed.String(1);
                timeScale = speed.Long(2);
            }
            times[i] = new RecordTime(segment, ms, start, r.ThinkMs(),
                Key(r, PausedKey) ?? 0, Key(r, UnfocusedKey) ?? 0, Key(r, InputLagKey) ?? 0, fastMode, timeScale);
        }
        return times;
    }

    public static IReadOnlyList<RecordTime?> Times(SpgnTape tape) => Times(tape.Records);
}
