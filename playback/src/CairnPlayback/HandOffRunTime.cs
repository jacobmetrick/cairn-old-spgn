using HarmonyLib;
using MegaCrit.Sts2.Core.Runs;
using Spgn;

namespace CairnPlayback;

/// <summary>
/// The game's run timer for a run a replay hands to the player (Take over, or an in-progress tape's resume point).
/// <para>
/// A replay sets up a new run (<c>RunManager.SetUpNewSingleplayer</c>: start time now, run time 0) or continues an
/// engine-written save (<c>start_time</c> now, <c>run_time</c> 0), so at the hand-off <c>RunManager.RunTime</c> is the
/// replay's own wall time: fast-forward and seek included. At the hand-off this sets the timer to the original
/// player's time up to the last performed record, from the tape's E12 timing (key 23 summed within segments, less the
/// paused share, key 25, as the game's timer leaves pauses out). The player's own time adds to it from then on.
/// </para>
/// Untimed records (tapes before Cairn Recorder 0.3.0, other producers) count nothing.
/// </summary>
internal static class HandOffRunTime
{
    /// <summary>The original play time in ms over the records up to <paramref name="lastIndex"/> (record index, inclusive).</summary>
    public static (long Ms, int Timed, int Untimed) PlayedMs(IReadOnlyList<TapeRecord> records, int lastIndex)
    {
        var times = TapeTiming.Times(records);
        long ms = 0;
        int timed = 0, untimed = 0;
        for (int i = 0; i < records.Count && records[i].Index <= lastIndex; i++)
        {
            if (times[i] is { } t && records[i].DeltaMs() is { } delta)
            {
                ms += Math.Max(0, delta - t.PausedMs);
                timed++;
            }
            else untimed++;
        }
        return (ms, timed, untimed);
    }

    /// <summary>Sets the live run's timer to the tape's play time up to the hand-off; returns the seconds set, or null.</summary>
    public static long? Apply(SpgnTape? tape, int lastIndex, Action<string> log)
    {
        if (tape == null) return null;
        try
        {
            var (ms, timed, untimed) = PlayedMs(tape.Records, lastIndex);
            var rm = RunManager.Instance;
            long before = rm.RunTime;
            long seconds = ms / 1000;
            var t = Traverse.Create(rm);
            t.Field("_prevSessionRunTime").SetValue(seconds);
            t.Field("_activeRunTime").SetValue(0L);
            t.Field("_startOfCurrentActiveRunTime").SetValue(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            log($"Run timer set to the tape's play time up to the hand-off: {Format(seconds)} (was {Format(before)}, the replay's own time; now reads {Format(rm.RunTime)})"
                + (untimed > 0 ? $"; {untimed} of {timed + untimed} records have no time and count nothing." : "."));
            return seconds;
        }
        catch (Exception ex)
        {
            log($"Could not set the run timer at the hand-off: {ex.Message}");
            return null;
        }
    }

    private static string Format(long s) => $"{s / 3600}:{s / 60 % 60:00}:{s % 60:00}";
}
