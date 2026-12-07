using HarmonyLib;
using MegaCrit.Sts2.Core.Runs;
using Spgn;

namespace CairnPlayback;

/// <summary>
/// The game's run timer during a replay and after it hands the run to the player (docs/RUN-TIME.md).
/// <para>
/// A replay sets up a new run (<c>RunManager.SetUpNewSingleplayer</c>: start time now, run time 0) or continues an
/// engine-written save (<c>start_time</c> now, <c>run_time</c> 0), so the game's own <c>RunManager.RunTime</c> is the
/// replay's wall time: fast-forward and seek included. While a tape replay owns the run, <see cref="RunTimePatch"/>
/// makes <c>RunTime</c> read the original player's play time up to the last performed record instead
/// (<see cref="PlayedMs"/>: E12 key 23 summed within segments, less the paused share, key 25, as the game's timer leaves
/// pauses out). It is a function of the record index only: it holds between records and while the replay is paused,
/// and seek, fast-forward, seek by simulation and rewind land on the target record's time.
/// At the hand-off <see cref="Apply"/> writes that time into the timer's fields; the player's own time adds to it.
/// </para>
/// Untimed records (tapes before Cairn Recorder 0.3.0, other producers) count nothing, so a wholly untimed tape shows
/// a still 0:00:00 until the hand-off. Spire Codex journals (no tape) keep the game's own clock.
/// </summary>
internal static class HandOffRunTime
{
    /// <summary>Running play time per record, for one tape.</summary>
    internal sealed class Clock
    {
        private readonly int[] _indices;
        private readonly long[] _cumulativeMs;
        public int Timed { get; }
        public int Untimed { get; }

        public Clock(IReadOnlyList<TapeRecord> records)
        {
            var times = TapeTiming.Times(records);
            _indices = new int[records.Count];
            _cumulativeMs = new long[records.Count];
            long ms = 0;
            for (int i = 0; i < records.Count; i++)
            {
                if (times[i] is { } t && records[i].DeltaMs() is { } delta)
                {
                    ms += Math.Max(0, delta - t.PausedMs);
                    Timed++;
                }
                else Untimed++;
                _indices[i] = records[i].Index;
                _cumulativeMs[i] = ms;
            }
        }

        /// <summary>Play time in ms over the records up to <paramref name="lastIndex"/> (record index, inclusive).</summary>
        public long MsAt(int lastIndex)
        {
            // Records are in index order; find the last one at or before lastIndex.
            int lo = 0, hi = _indices.Length - 1, found = -1;
            while (lo <= hi)
            {
                int mid = (lo + hi) / 2;
                if (_indices[mid] <= lastIndex) { found = mid; lo = mid + 1; }
                else hi = mid - 1;
            }
            return found < 0 ? 0 : _cumulativeMs[found];
        }

        /// <summary>Records up to <paramref name="lastIndex"/> with and without a time.</summary>
        public (int Timed, int Untimed) CountsAt(int lastIndex, IReadOnlyList<TapeRecord> records)
        {
            int timed = 0, untimed = 0;
            var times = TapeTiming.Times(records);
            for (int i = 0; i < records.Count && records[i].Index <= lastIndex; i++)
                if (times[i] != null && records[i].DeltaMs() != null) timed++; else untimed++;
            return (timed, untimed);
        }
    }

    private static SpgnTape? _cachedTape;
    private static Clock? _cachedClock;

    /// <summary>The clock for <paramref name="tape"/>, built once per tape.</summary>
    internal static Clock ClockFor(SpgnTape tape)
    {
        if (!ReferenceEquals(tape, _cachedTape) || _cachedClock == null)
        {
            _cachedClock = new Clock(tape.Records);
            _cachedTape = tape;
        }
        return _cachedClock;
    }

    /// <summary>The original play time in ms over the records up to <paramref name="lastIndex"/> (record index, inclusive).</summary>
    public static (long Ms, int Timed, int Untimed) PlayedMs(IReadOnlyList<TapeRecord> records, int lastIndex)
    {
        var clock = new Clock(records);
        var (timed, untimed) = clock.CountsAt(lastIndex, records);
        return (clock.MsAt(lastIndex), timed, untimed);
    }

    /// <summary>
    /// The seconds the game's timer shows while a tape replay owns the run (from set-up to the end of the tape, paused
    /// or not), or null when the game's own clock applies: no replay, a Spire Codex journal, or after the hand-off.
    /// </summary>
    internal static long? ReplaySeconds()
    {
        if (ReplayController.Active is not { IsStopped: false, HasHandedOff: false, Tape: { } tape } replay) return null;
        // A replay started from a save (seek by simulation, a start point) is already at its start record while the
        // records before it are skipped.
        int last = Math.Max(replay.LastPerformedRecordIndex, (replay.Script.StartRecord ?? 0) - 1);
        return ClockFor(tape).MsAt(last) / 1000;
    }

    /// <summary>Sets the live run's timer to the tape's play time up to the hand-off; returns the seconds set, or null.</summary>
    public static long? Apply(SpgnTape? tape, int lastIndex, Action<string> log)
    {
        if (tape == null) return null;
        try
        {
            var clock = ClockFor(tape);
            var (timed, untimed) = clock.CountsAt(lastIndex, tape.Records);
            long seconds = clock.MsAt(lastIndex) / 1000;
            var rm = RunManager.Instance;
            var t = Traverse.Create(rm);
            long own = t.Field("_prevSessionRunTime").GetValue<long>() + t.Field("_activeRunTime").GetValue<long>()
                + DateTimeOffset.UtcNow.ToUnixTimeSeconds() - t.Field("_startOfCurrentActiveRunTime").GetValue<long>();
            t.Field("_prevSessionRunTime").SetValue(seconds);
            t.Field("_activeRunTime").SetValue(0L);
            t.Field("_startOfCurrentActiveRunTime").SetValue(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            log($"Run timer set to the tape's play time up to the hand-off: {Format(seconds)} (the replay's own clock was about {Format(own)}; now reads {Format(rm.RunTime)})"
                + (untimed > 0 ? $"; {untimed} of {timed + untimed} records have no time and count nothing." : "."));
            return seconds;
        }
        catch (Exception ex)
        {
            log($"Could not set the run timer at the hand-off: {ex.Message}");
            return null;
        }
    }

    internal static string Format(long s) => $"{s / 3600}:{s / 60 % 60:00}:{s % 60:00}";
}

/// <summary>
/// While a tape replay owns the run, <c>RunManager.RunTime</c> reads the tape's play time up to the last performed
/// record (<see cref="HandOffRunTime.ReplaySeconds"/>). The top bar's <c>NRunTimer</c> reads it once a second; the win
/// time, score and a save's <c>run_time</c> read it too.
/// </summary>
[HarmonyPatch(typeof(RunManager), nameof(RunManager.RunTime), MethodType.Getter)]
internal static class RunTimePatch
{
    private static void Postfix(ref long __result)
    {
        try
        {
            if (HandOffRunTime.ReplaySeconds() is long seconds) __result = seconds;
        }
        catch
        {
            // Keep the game's own value.
        }
    }
}
