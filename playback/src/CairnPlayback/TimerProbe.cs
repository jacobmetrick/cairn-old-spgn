using HarmonyLib;
using MegaCrit.Sts2.Core.Runs;
using Godot;

namespace CairnPlayback;

/// <summary>
/// A check-only probe of the run timer (docs/RUN-TIME.md), on with <c>CAIRN_CHECK_TIMER=1</c>: after every step it logs
/// what the game's timer shows, the tape's play time up to the record and the game's own clock. Once, after record
/// <c>CAIRN_CHECK_TIMER_PAUSE</c> (default 30), it holds 3 s between records, then 3 s with the game paused
/// (<c>RunManager.IsPaused</c>, as the pause menu sets it), and logs the timer before and after each.
/// </summary>
internal static class TimerProbe
{
    public static bool Enabled => System.Environment.GetEnvironmentVariable("CAIRN_CHECK_TIMER") == "1";

    private static int PauseAfter =>
        int.TryParse(System.Environment.GetEnvironmentVariable("CAIRN_CHECK_TIMER_PAUSE"), out int r) ? r : 30;

    private static ReplayController? _paused;

    public static async Task AfterStepAsync(ReplayController replay)
    {
        Line(replay, "step");
        if (ReferenceEquals(_paused, replay) || replay.LastPerformedRecordIndex < PauseAfter) return;
        _paused = replay;
        await HoldAsync(replay, 3000);
        Line(replay, "after 3 s between records");
        RunManager.Instance.IsPaused = true;
        Line(replay, "game paused");
        await HoldAsync(replay, 3000);
        Line(replay, "after 3 s with the game paused");
        RunManager.Instance.IsPaused = false;
        Line(replay, "game unpaused");
    }

    private static async Task HoldAsync(ReplayController replay, ulong ms)
    {
        ulong until = Time.GetTicksMsec() + ms;
        while (!replay.IsStopped && Time.GetTicksMsec() < until) await replay.NextFrameAsync();
    }

    private static void Line(ReplayController replay, string what)
    {
        var rm = RunManager.Instance;
        var t = Traverse.Create(rm);
        long own = rm.IsPaused && rm.DebugOnlyGetState()?.Players.Count == 1
            ? t.Field("_prevSessionRunTime").GetValue<long>() + t.Field("_activeRunTime").GetValue<long>()
            : t.Field("_prevSessionRunTime").GetValue<long>() + t.Field("_activeRunTime").GetValue<long>()
              + DateTimeOffset.UtcNow.ToUnixTimeSeconds() - t.Field("_startOfCurrentActiveRunTime").GetValue<long>();
        long tapeMs = replay.Tape is { } tape ? HandOffRunTime.ClockFor(tape).MsAt(replay.LastPerformedRecordIndex) : -1;
        replay.Log.Line($"Timer probe ({what}): record #{replay.LastPerformedRecordIndex}, timer shows {rm.RunTime} s, tape {tapeMs} ms, game's own clock {own} s.");
    }
}
