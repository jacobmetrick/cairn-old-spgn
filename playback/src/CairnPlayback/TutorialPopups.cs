using HarmonyLib;
using MegaCrit.Sts2.Core.Saves;

namespace CairnPlayback;

/// <summary>
/// The game's tutorial popups (FTUE: <c>NFtue</c> and its subclasses) do not show during a replay. Each one is shown
/// only while <c>SaveManager.SeenFtue(id)</c> is false: on a profile that has not seen it, on any tape (spgn-spec
/// design/ftue.md 1.2). The shuffle popup is awaited inside game logic (<c>CardPileCmd.ShuffleFtueCheck</c>) and
/// stopped a replayed fight until someone confirmed it; others wait on the rewards and map screens. So while a replay
/// drives the run, every popup counts as seen: the game takes its own "seen" path for all of them at once, with no
/// list of popups. Nothing is written to the profile, so a popup the player has not seen still shows after a take
/// over or in their own runs.
/// <para>
/// Popups change no run state and draw no random numbers (the "seen" path only skips the popup; for the combat rules
/// popup it shows the combat start banner instead). The first-run rules (fixed rewards, room order, first chest) are
/// not popups: they read the players' number of runs, which the replay sets from the tape (key 106, E9).
/// </para>
/// </summary>
[HarmonyPatch(typeof(SaveManager), nameof(SaveManager.SeenFtue))]
internal static class TutorialPopups
{
    // Popups this game session would have shown, logged once each.
    private static readonly HashSet<string> Logged = new();

    private static bool Prefix(SaveManager __instance, string ftueKey, ref bool __result)
    {
        if (!PlaybackStatus.IsReplaying) return true;
        __result = true;
        var progress = __instance.Progress;
        if (progress is { EnableFtues: true } && !progress.FtueCompleted.Contains(ftueKey) && Logged.Add(ftueKey))
            ModEntry.Log($"tutorial popup {ftueKey} not shown: popups count as seen during a replay (the profile is not changed)");
        return false;
    }
}
