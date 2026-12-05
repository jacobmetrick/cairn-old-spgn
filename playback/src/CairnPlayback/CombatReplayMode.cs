using System.Collections;
using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Runs;
using Spgn;

namespace CairnPlayback;

/// <summary>
/// PROTOTYPE (docs/REPLAY-MODE-SPIKE.md): single-player combat under <c>NetGameType.Replay</c>, the way the game's own
/// combat replay viewer and the UndoAndRedo mod run a room. While it is on, the singleplayer net service reports
/// Replay, so the game itself drops every action, hook action and resume the local player requests
/// (<c>ActionQueueSynchronizer.RequestEnqueue</c> and siblings have no Replay case), waits for a "remote" choice instead
/// of opening a selection screen (<c>CardSelectCmd</c>, <c>RelicSelectCmd</c>), and does not queue the ready-to-begin-
/// enemy-turn signal. The replay feeds all of those from the tape, through the same private methods the singleplayer
/// branch would have called (player actions and choices from the tape, resumes and hook actions as the game asks).
/// Outside combat nothing changes.
/// </summary>
internal static class CombatReplayMode
{
    /// <summary>The check asked for it (fast-check.json <c>replayMode</c>), single player only.</summary>
    public static bool Wanted => FastSeek.Current?.Options.ReplayMode == true && ReplayController.Active is { Script.IsCoop: false } c && !c.Finished;

    /// <summary>The game runs as a replay now: wanted, and a combat is in progress.</summary>
    public static bool Active => Wanted && CombatManager.Instance is { IsInProgress: true };

    private static readonly MethodInfo? EnqueueActionMethod = AccessTools.Method(typeof(ActionQueueSynchronizer), "EnqueueAction");
    private static readonly FieldInfo? ReceivedChoicesField = AccessTools.Field(typeof(PlayerChoiceSynchronizer), "_receivedChoices");

    private static ActionQueueSynchronizer Sync => RunManager.Instance.ActionQueueSynchronizer;

    /// <summary>Enqueues an action as the singleplayer branch of <c>RequestEnqueue</c> does (non-combat actions are held
    /// until combat ends).</summary>
    public static void Enqueue(GameAction action) => EnqueueActionMethod!.Invoke(Sync, new object[] { action, action.OwnerId });

    /// <summary>The ID of the choice the game is waiting for from this player as a remote choice, or null.</summary>
    public static uint? WaitingChoiceId(ulong owner)
    {
        if (ReceivedChoicesField?.GetValue(RunManager.Instance.PlayerChoiceSynchronizer) is not IEnumerable list) return null;
        foreach (var item in list)
        {
            var t = item.GetType();
            if (t.GetField("senderId")?.GetValue(item) is not ulong sender || sender != owner) continue;
            if (t.GetField("completionSource")?.GetValue(item) is not TaskCompletionSource<NetPlayerChoiceResult> source) continue;
            if (!source.Task.IsCompleted && t.GetField("choiceId")?.GetValue(item) is uint id) return id;
        }
        return null;
    }

}

/// <summary>
/// Resuming an action after a choice and enqueueing a hook action are the game's own logic, not player decisions, and
/// older tapes (spgn-recorder 0.1.0) do not record them. Under Replay the game drops its own requests for the local
/// player, so these run them as the singleplayer branch would.
/// </summary>
[HarmonyPatch(typeof(ActionQueueSynchronizer))]
internal static class ReplayModeGameRequests
{
    private static readonly MethodInfo? EnqueueHook = AccessTools.Method(typeof(ActionQueueSynchronizer), "EnqueueHookAction");
    private static readonly MethodInfo? Resume = AccessTools.Method(typeof(ActionQueueSynchronizer), "ResumeActionAfterPlayerChoice");

    [HarmonyPatch(nameof(ActionQueueSynchronizer.RequestResumeActionAfterPlayerChoice))]
    [HarmonyPrefix]
    public static bool BeforeResume(ActionQueueSynchronizer __instance, GameAction action)
    {
        if (!CombatReplayMode.Active || action.Id is not uint id) return true;
        Resume!.Invoke(__instance, new object[] { id });
        return false;
    }

    [HarmonyPatch(nameof(ActionQueueSynchronizer.RequestEnqueueHookAction))]
    [HarmonyPrefix]
    public static bool BeforeHook(ActionQueueSynchronizer __instance, GenericHookGameAction action)
    {
        if (!CombatReplayMode.Active) return true;
        EnqueueHook!.Invoke(__instance, new object[] { action });
        return false;
    }
}

/// <summary>The singleplayer net service reports Replay while <see cref="CombatReplayMode.Active"/>.</summary>
[HarmonyPatch(typeof(NetSingleplayerGameService), nameof(NetSingleplayerGameService.Type), MethodType.Getter)]
internal static class ReplayModeType
{
    [HarmonyPostfix]
    public static void Postfix(ref NetGameType __result)
    {
        if (CombatReplayMode.Active) __result = NetGameType.Replay;
    }
}
