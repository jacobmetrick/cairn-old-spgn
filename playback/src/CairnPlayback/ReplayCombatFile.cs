using HarmonyLib;
using MegaCrit.Sts2.Core.Runs;

namespace CairnPlayback;

/// <summary>
/// Keeps a replay's fights out of the player's <c>replays/latest.mcr</c>: the game's record of the last fight played
/// (<c>CombatReplayWriter</c>), which it writes at the end of each fight, when a run is cleaned up mid-fight, when a
/// co-op client diverges, and for the console's log bundle, and which the feedback screen attaches to a bug report.
/// While a replay owns the run (see <see cref="ReplayProgress.ReplayOwnsRun"/>) the file is not written, so it keeps the
/// player's own last fight. From a hand-off on the run is the player's and the file is written again. A fast-forward
/// may also turn the writer off for speed (<see cref="CombatReplaySwitch"/>), but only while it runs.
/// </summary>
[HarmonyPatch(typeof(RunManager), nameof(RunManager.WriteReplay))]
internal static class ReplayCombatFile
{
    [HarmonyPrefix]
    public static bool Prefix(RunManager __instance, bool stopRecording)
    {
        if (!ReplayProgress.ReplayOwnsRun()) return true;
        // What the game would have done after writing: a fight that ends stops its recording.
        if (stopRecording) __instance.CombatReplayWriter?.StopRecording();
        return false;
    }
}
