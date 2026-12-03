using HarmonyLib;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

namespace CairnPlayback;

/// <summary>
/// A replay runs with <c>shouldSave: false</c>, so <c>RunManager.OnEnded</c> never builds a run history. The game-over
/// screen then falls back to an empty <c>RunHistory</c> with no killer, and shows the game's debug death quote
/// ("… is probably trying to debug the game …"). After a replay's run ends, this builds the in-memory history the
/// game would have built (who won, what killed the player), without writing anything to disk.
/// </summary>
[HarmonyPatch(typeof(RunManager), nameof(RunManager.OnEnded))]
internal static class ReplayHistory
{
    /// <summary>The replay's run-end state, taken where the recorders take theirs (see <c>ReplayController.ObserveRunEnd</c>).</summary>
    [HarmonyPrefix]
    public static void Prefix(RunManager __instance)
    {
        if (!GameBuild.HasRunEnded) ReplayController.Active?.ObserveRunEnd();
    }

    [HarmonyPostfix]
    public static void Postfix(RunManager __instance, bool isVictory)
    {
        GameBuild.NoteRunEnded();
        PostfixCore(__instance, isVictory);
    }

    private static void PostfixCore(RunManager __instance, bool isVictory)
    {
        try
        {
            if (__instance.History != null) return;
            var state = __instance.DebugOnlyGetState();
            if (state == null) return;
            // Also a run the player took over, or one an in-progress tape handed off: the replay is gone by then, but
            // the game saved no history for the run either (the game-over screen showed its debug death quote).
            if (ReplayController.Active == null && !ReplayController.IsReplayRun(state)) return;
            var (encounter, evt) = Killer(state, isVictory);
            __instance.History = new RunHistory
            {
                Win = isVictory,
                WasAbandoned = __instance.IsAbandoned,
                KilledByEncounter = encounter,
                KilledByEvent = evt,
            };
        }
        catch (Exception ex)
        {
            ModEntry.LogError($"Could not build the replay's run history for the game-over screen: {ex.Message}");
        }
    }

    /// <summary>The same rule as the game's <c>RunHistoryUtilities.CreateRunHistoryEntry</c>: the last room of a lost run.</summary>
    private static (ModelId Encounter, ModelId Event) Killer(RunState state, bool isVictory)
    {
        if (isVictory) return (ModelId.none, ModelId.none);
        var room = state.MapPointHistory.LastOrDefault()?.LastOrDefault()?.Rooms.LastOrDefault();
        if (room?.ModelId is not { } id) return (ModelId.none, ModelId.none);
        if (room.RoomType.IsCombatRoom()) return (id, ModelId.none);
        if (room.RoomType == RoomType.Event) return (ModelId.none, id);
        return (ModelId.none, ModelId.none);
    }
}
