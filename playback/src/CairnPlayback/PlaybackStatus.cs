namespace CairnPlayback;

/// <summary>
/// What other mods (Cairn Recorder) need to know about a replay, in plain types so they can read it by reflection
/// without referencing this assembly: <c>Type.GetType("CairnPlayback.PlaybackStatus, CairnPlayback")</c>.
/// <list type="bullet">
/// <item><see cref="IsReplaying"/>: a replay drives the current run, from before the run starts (the run's own start
/// events already see it) until the replay stops, finishes or hands the run over. A recorder records nothing then.</item>
/// <item><see cref="HandedOff"/>: the replay ended while the run goes on, played by the player: the player took over
/// (single player: raised from the guard of the player's first own move after Take over, before that move runs), or a
/// single-player in-progress tape ended at its resume point. Arguments: the replayed tape
/// (Cairn Playback's own copy; the original is not touched), the index of the last tape record the replay performed
/// (records up to it describe the run so far; later ones were not replayed), and a short reason. Raised after
/// <see cref="IsReplaying"/> turns false. A co-op replay never hands off: its teammates exist only in the tape.</item>
/// </list>
/// </summary>
public static class PlaybackStatus
{
    /// <summary>True while a replay drives the current run.</summary>
    public static bool IsReplaying => ReplayController.Active is { IsDrivingRun: true };

    /// <summary>The replay ended and the player plays on: (tape path, last performed record index, reason).</summary>
    public static event Action<string, int, string>? HandedOff;

    internal static void RaiseHandedOff(string tapePath, int lastRecordIndex, string reason)
    {
        Log($"handed the run over after record #{lastRecordIndex} of {Path.GetFileName(tapePath)}: {reason}");
        // The run is the player's from here: their fights count in their profile again (ReplayProgress).
        ReplayProgress.Guard.Release("the player has the run");
        foreach (var handler in HandedOff?.GetInvocationList() ?? Array.Empty<Delegate>())
        {
            try { ((Action<string, int, string>)handler)(tapePath, lastRecordIndex, reason); }
            catch (Exception ex) { ModEntry.LogError($"A hand-off listener failed: {ex}"); }
        }
    }

    private static void Log(string text) => ModEntry.Log("playback status: " + text);
}
