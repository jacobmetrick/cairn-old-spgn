using HarmonyLib;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Managers;
using MegaCrit.Sts2.Core.Saves.Validation;

namespace CairnPlayback;

/// <summary>
/// Keeps a replay out of the player's profile (<c>progress.save</c>). A replay runs with <c>shouldSave: false</c>, which
/// stops the run save, the run history and the run-end progress update (<c>RunManager.OnEnded</c> checks it), but not
/// what the game records along the way: every won fight adds a win to <c>encounter_stats</c> and <c>enemy_stats</c>
/// (<c>CombatManager</c> calls <c>SaveManager.UpdateProgressAfterCombatWon</c> and then <c>SaveProgressFile</c>), and
/// cards, relics and potions shown are marked seen. All of it changes the in-memory <c>ProgressState</c>, which any
/// later save (the next fight, the game-over screen, quitting the game) writes.
/// <para>
/// So the player's progress is kept, as the game serializes it, when a replay starts; while the replay's run is not
/// the player's, the progress file is not written; and when the run becomes the player's (Take over, an in-progress
/// tape's hand-off) or the replay's run is cleaned up, the kept progress is put back in memory. From a hand-off on,
/// the player's own fights count again, on top of the profile as it was. Progress the player makes by other means
/// while a replay owns the run (a tutorial popup dismissed) is dropped with the replay's.
/// </para>
/// </summary>
internal static class ReplayProgress
{
    internal static readonly ProgressGuard Guard = new(Capture, Restore, ModEntry.Log);

    /// <summary>True while a replay owns the current run: it drives it, or it drove it and nobody took it over.</summary>
    internal static bool ReplayOwnsRun() =>
        PlaybackStatus.IsReplaying || ReplayController.IsReplayRun(RunManager.Instance.DebugOnlyGetState());

    private static string Capture() => JsonSerializationUtility.ToJson(SaveManager.Instance.Progress.ToSerializable());

    private static void Restore(string json)
    {
        var read = JsonSerializationUtility.FromJson<SerializableProgress>(json);
        if (!read.Success || read.SaveData == null)
            throw new InvalidDataException($"the kept progress could not be read back ({read.Status} {read.ErrorMessage})");
        SaveManager.Instance.Progress = ProgressState.FromSerializable(read.SaveData, new DeserializationContext());
    }
}

/// <summary>
/// The lifecycle of <see cref="ReplayProgress"/>, apart from the game so it can be tested: what is kept, when the
/// progress file may be written, and when the kept progress goes back.
/// </summary>
internal sealed class ProgressGuard
{
    private readonly Func<string> _capture;
    private readonly Action<string> _restore;
    private readonly Action<string> _log;
    private string? _kept;

    internal ProgressGuard(Func<string> capture, Action<string> restore, Action<string> log)
    {
        _capture = capture;
        _restore = restore;
        _log = log;
    }

    /// <summary>True while the player's progress is kept: a replay's progress is not theirs.</summary>
    internal bool Guarding => _kept != null;

    /// <summary>
    /// A replay starts. Keeps the player's progress, unless it is already kept: a step back's replay starts while the
    /// last one's run still counts nothing, and the progress to keep is the one from before the first replay.
    /// </summary>
    internal void Begin()
    {
        if (_kept != null) return;
        try { _kept = _capture(); }
        catch (Exception ex) { _log($"replay progress: could not keep the profile's progress, so a replay may change it: {ex.Message}"); }
    }

    /// <summary>The run is the player's again: the kept progress goes back in memory (once).</summary>
    internal void Release(string why)
    {
        if (_kept is not { } kept) return;
        _kept = null;
        try
        {
            _restore(kept);
            _log($"replay progress: the profile's progress is back as before the replay ({why}).");
        }
        catch (Exception ex) { _log($"replay progress: could not put the profile's progress back ({why}): {ex.Message}"); }
    }

    /// <summary>
    /// The game is about to write the progress file. False while a replay owns the run; once nothing does (a replay
    /// that never got its run, say), the kept progress goes back first and the write goes ahead.
    /// </summary>
    internal bool AllowSave(bool replayOwnsRun)
    {
        if (_kept == null) return true;
        if (replayOwnsRun) return false;
        Release("the replay no longer owns the run");
        return true;
    }

    /// <summary>The game cleans up a run. A replay still driving one (a step back starting again) keeps the progress.</summary>
    internal void RunCleanedUp(bool replayDriving)
    {
        if (!replayDriving) Release("the replay's run is over");
    }
}

/// <summary>The progress file is not written while a replay owns the run (see <see cref="ReplayProgress"/>).</summary>
[HarmonyPatch(typeof(ProgressSaveManager), nameof(ProgressSaveManager.SaveProgress))]
internal static class ReplayProgressSave
{
    [HarmonyPrefix]
    public static bool Prefix() => ReplayProgress.Guard.AllowSave(ReplayProgress.ReplayOwnsRun());
}

/// <summary>The kept progress goes back once a replay's run is cleaned up (see <see cref="ReplayProgress"/>).</summary>
[HarmonyPatch(typeof(RunManager), nameof(RunManager.CleanUp))]
internal static class ReplayProgressCleanUp
{
    [HarmonyPostfix]
    public static void Postfix() => ReplayProgress.Guard.RunCleanedUp(PlaybackStatus.IsReplaying);
}
