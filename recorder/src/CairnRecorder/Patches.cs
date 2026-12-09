using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Events.Custom.CrystalSphereEvent;
#if STS2_0113_OR_LATER
using MegaCrit.Sts2.Core.Entities.Save;
#endif
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;

namespace CairnRecorder;

// Every hook only observes. Each one catches its own exceptions so the game never sees them.
// Builds define STS2_MMMM_OR_LATER for every game build up to their target (GameVersions.props): v0.113 code is under
// STS2_0113_OR_LATER, the v0.111 fallback under its negation. The builds hook the same events
// through the members each version has.

[HarmonyPatch(typeof(RunManager), nameof(RunManager.OnEnded))]
internal static class RunEndedPatch
{
#if !STS2_0113_OR_LATER
    // v0.111: OnEnded returns the ended run itself.
    private static void Postfix(bool isVictory, SerializableRun __result) => End(isVictory, __result);
#else
    // v0.113: OnEnded returns a progress result that carries the ended run.
    private static void Postfix(bool isVictory, PostRunProgressUpdateResult __result) => End(isVictory, __result.run);
#endif

    private static void End(bool isVictory, SerializableRun? endedRun)
    {
        var session = RecordingSession.Current;
        if (session == null) return;
        try
        {
            int score = 0;
            if (endedRun is { } run)
            {
                try { score = ScoreUtility.CalculateScore(run, isVictory); }
                catch { score = 0; }
            }
            session.End(isVictory, new RecordingSession.SerializableRunScore(score, null, null));
        }
        catch (Exception ex)
        {
            ModEntry.LogError($"Run-end hook failed (game unaffected): {ex}");
        }
    }
}

[HarmonyPatch(typeof(RunManager), nameof(RunManager.CleanUp))]
internal static class RunCleanUpPatch
{
    // A prefix, so the session unsubscribes before cleanup tears down combat and fires its events.
    private static void Prefix()
    {
        try { RecordingSession.OnRunCleanUp(); }
        catch (Exception ex) { ModEntry.LogError($"Cleanup hook failed (game unaffected): {ex}"); }
    }
}

[HarmonyPatch(typeof(EventSynchronizer), nameof(EventSynchronizer.ChooseLocalOption))]
internal static class EventOptionPatch
{
    private static void Prefix(EventSynchronizer __instance, int index) => RecordingSession.Current?.RecordEventOption(__instance, index);
}

[HarmonyPatch(typeof(CardSelectCmd), nameof(CardSelectCmd.FromChooseACardScreen))]
internal static class ChooseACardPatch
{
    private static void Postfix(ref Task<CardModel?> __result, IReadOnlyList<CardModel> cards, Player player)
    {
        if (RecordingSession.Current == null || __result == null || cards == null) return;
        try { __result = RecordAfter(__result, cards.ToList(), player); }
        catch (Exception ex) { ModEntry.LogError($"Card-select hook failed (game unaffected): {ex.Message}"); }
    }

    private static async Task<CardModel?> RecordAfter(Task<CardModel?> inner, List<CardModel> offer, Player player)
    {
        var chosen = await inner;
        RecordingSession.Current?.RecordCardSelect(offer, player, chosen);
        return chosen;
    }
}

/// <summary>
/// A won combat, just before <c>CombatManager</c> raises <c>CombatWon</c>, whose handlers may roll the rewards at once:
/// <c>EndCombatInternal</c> calls this right before it, and nothing else calls it. See
/// <c>RecordingSession.OnCombatWinning</c>.
/// </summary>
[HarmonyPatch(typeof(SaveManager), nameof(SaveManager.UpdateProgressAfterCombatWon))]
internal static class CombatWinningPatch
{
    private static void Prefix() => RecordingSession.Current?.OnCombatWinning();
}

[HarmonyPatch(typeof(RewardsSetSynchronizer), nameof(RewardsSetSynchronizer.SelectLocalReward))]
internal static class SelectRewardPatch
{
    private static void Prefix(Reward reward)
    {
        if (reward != null) RecordingSession.Current?.RecordRewardSelected(reward);
    }
}

/// <summary>
/// A teammate's reward pick, applied locally: <c>RewardsSetSynchronizer.SelectRewardForPlayer(RewardsSetState, Reward)</c>
/// is private and runs for every player's selection (the local one through <c>SelectLocalReward</c>, which is
/// recorded above). Skipped, not failed, if a game build lacks the method.
/// </summary>
[HarmonyPatch]
internal static class RemoteRewardSelectedPatch
{
    private static MethodBase? Target() => AccessTools.GetDeclaredMethods(typeof(RewardsSetSynchronizer))
        .FirstOrDefault(m => m.Name == "SelectRewardForPlayer" && m.GetParameters() is { Length: 2 } p && p[1].ParameterType == typeof(Reward));

    private static bool Prepare()
    {
        if (Target() != null) return true;
        ModEntry.LogError("RewardsSetSynchronizer.SelectRewardForPlayer(state, reward) not found; teammates' reward claims are not recorded.");
        return false;
    }

    private static MethodBase TargetMethod() => Target()!;

    private static void Prefix(Reward reward)
    {
        if (reward != null) RecordingSession.Current?.RecordRemoteRewardSelected(reward);
    }
}

/// <summary>
/// Every message from another player that targets a run location (reward picks and skips, shop purchases, event
/// options and votes, rest-site skips, chest openings, …) reaches its handlers through the private
/// <c>RunLocationTargetedMessageBuffer.CallHandlersOfType</c>, either at once or, when it was held for a location
/// the player had not reached yet, from <c>OnLocationChanged</c>.
/// </summary>
[HarmonyPatch]
internal static class NetMessagePatch
{
    // Above zero while OnLocationChanged releases held messages (game thread only).
    [ThreadStatic] internal static int ReleasingHeld;

    private static MethodBase? Target() =>
        AccessTools.Method(typeof(RunLocationTargetedMessageBuffer), "CallHandlersOfType", new[] { typeof(Type), typeof(INetMessage), typeof(ulong) });

    private static bool Prepare()
    {
        if (Target() != null) return true;
        ModEntry.LogError("RunLocationTargetedMessageBuffer.CallHandlersOfType not found; teammates' messages are not recorded.");
        return false;
    }

    private static MethodBase TargetMethod() => Target()!;

    // A prefix, so the message is written before whatever its handlers record (a teammate's choice, claim, purchase).
    private static void Prefix(INetMessage? message, ulong senderId)
    {
        if (message != null) RecordingSession.Current?.RecordNetMessage(message, senderId, ReleasingHeld > 0);
    }
}

/// <summary>
/// E1 keys 7 and 8: every message from another player reaches its handlers through
/// <c>NetMessageBus.SendMessageToAllHandlers</c>, on the host and on a client. A mod's message type that is not
/// registered through the run-location buffer (Downfall's <c>PrismaticConfigMessage</c>) passes only here.
/// </summary>
[HarmonyPatch(typeof(NetMessageBus), nameof(NetMessageBus.SendMessageToAllHandlers))]
internal static class ModNetMessagePatch
{
    private static bool Prepare()
    {
        if (ModNetMessages.Available) return true;
        ModEntry.LogError("NetMessageBus's handler table not found; mods' own network messages are not recorded.");
        return false;
    }

    private static void Prefix(NetMessageBus __instance, INetMessage? message, ulong senderId)
    {
        if (message == null || !ModNetMessages.IsModType(message.GetType())) return;
        try
        {
            if (ModNetMessages.Classify(__instance, message) != ModNetMessages.Verdict.Record) return;
            if (LaunchPatch.Launching > 0) RecordingSession.HoldBeforeRun(message, senderId);
            else RecordingSession.Current?.RecordModNetMessage(message, senderId);
        }
        catch (Exception ex)
        {
            ModEntry.LogError($"Could not record a mod's network message {message.GetType().Name}: {ex.Message}");
        }
    }
}

/// <summary>
/// <c>RunManager.Launch</c> releases the messages the lobby buffered while the run loaded, then raises
/// <c>RunStarted</c>, which starts the recording. Mods' messages released in between are held for the new session
/// (E1 key 8).
/// </summary>
[HarmonyPatch(typeof(RunManager), nameof(RunManager.Launch))]
internal static class LaunchPatch
{
    [ThreadStatic] internal static int Launching;

    private static void Prefix()
    {
        Launching++;
        RecordingSession.ClearHeldBeforeRun();
    }

    private static void Finalizer()
    {
        if (Launching > 0) Launching--;
        RecordingSession.ClearHeldBeforeRun();
    }
}

[HarmonyPatch(typeof(RunLocationTargetedMessageBuffer), nameof(RunLocationTargetedMessageBuffer.OnLocationChanged))]
internal static class HeldMessagesReleasedPatch
{
    private static void Prefix() => NetMessagePatch.ReleasingHeld++;

    private static void Finalizer()
    {
        if (NetMessagePatch.ReleasingHeld > 0) NetMessagePatch.ReleasingHeld--;
    }
}

[HarmonyPatch]
internal static class RewardSkippedPatch
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        foreach (var type in new[] { typeof(Reward), typeof(CardReward), typeof(RelicReward), typeof(PotionReward), typeof(SpecialCardReward) })
            if (AccessTools.DeclaredMethod(type, nameof(Reward.OnSkipped)) is { } method)
                yield return method;
    }

    private static void Postfix(Reward __instance)
    {
        if (__instance != null) RecordingSession.Current?.RecordRewardSkipped(__instance);
    }
}

[HarmonyPatch(typeof(RewardSynchronizer))]
internal static class RewardModelPatches
{
    [HarmonyPostfix, HarmonyPatch(nameof(RewardSynchronizer.SyncLocalObtainedRelic))]
    private static void ObtainedRelic(RelicModel relic) => RecordingSession.Current?.RecordRewardModel(relic?.Id.ToString(), "relic", true);

    [HarmonyPostfix, HarmonyPatch(nameof(RewardSynchronizer.SyncLocalSkippedRelic))]
    private static void SkippedRelic(RelicModel relic) => RecordingSession.Current?.RecordRewardModel(relic?.Id.ToString(), "relic", false);

    [HarmonyPostfix, HarmonyPatch(nameof(RewardSynchronizer.SyncLocalObtainedPotion))]
    private static void ObtainedPotion(PotionModel potion) => RecordingSession.Current?.RecordRewardModel(potion?.Id.ToString(), "potion", true);

    [HarmonyPostfix, HarmonyPatch(nameof(RewardSynchronizer.SyncLocalSkippedPotion))]
    private static void SkippedPotion(PotionModel potion) => RecordingSession.Current?.RecordRewardModel(potion?.Id.ToString(), "potion", false);
}

[HarmonyPatch(typeof(MerchantEntry))]
internal static class ShopPatches
{
#if !STS2_0113_OR_LATER
    // v0.111: purchases start in OnTryPurchaseWrapper; card removal has its own three-argument version (below).
    [HarmonyPrefix, HarmonyPatch(nameof(MerchantEntry.OnTryPurchaseWrapper), typeof(MerchantInventory), typeof(bool))]
#else
    [HarmonyPrefix, HarmonyPatch(nameof(MerchantEntry.OnTryPurchaseUnsynchronized))]
#endif
    private static void Attempt(MerchantEntry __instance, MerchantInventory? inventory, bool ignoreCost) =>
        RecordingSession.Current?.RecordShopAttempt(__instance, inventory, ignoreCost);

#if !STS2_0113_OR_LATER
    [HarmonyPrefix, HarmonyPatch(typeof(MerchantCardRemovalEntry), nameof(MerchantCardRemovalEntry.OnTryPurchaseWrapper),
        typeof(MerchantInventory), typeof(bool), typeof(bool))]
    private static void RemovalAttempt(MerchantCardRemovalEntry __instance, MerchantInventory? inventory, bool ignoreCost) =>
        RecordingSession.Current?.RecordShopAttempt(__instance, inventory, ignoreCost);
#endif

    [HarmonyPostfix, HarmonyPatch(nameof(MerchantEntry.InvokePurchaseCompleted))]
    private static void Completed(MerchantEntry __instance) => RecordingSession.Current?.RecordShopPurchase(__instance);
}

[HarmonyPatch(typeof(CardPileCmd), nameof(CardPileCmd.RemoveFromDeck), typeof(IReadOnlyList<CardModel>), typeof(bool))]
internal static class RemoveFromDeckPatch
{
    private static void Prefix(IReadOnlyList<CardModel> cards)
    {
        if (cards != null) RecordingSession.Current?.RecordDeckRemoval(cards);
    }
}

[HarmonyPatch(typeof(CardCmd), nameof(CardCmd.AutoPlay))]
internal static class AutoPlayPatch
{
    private static void Prefix(PlayerChoiceContext choiceContext, CardModel card, Creature? target, AutoPlayType type) =>
        RecordingSession.Current?.RecordAutoPlay(choiceContext, card, target, type);

    private static void Postfix(ref Task __result, PlayerChoiceContext choiceContext, CardModel card, AutoPlayType type)
    {
        if (RecordingSession.Current == null || __result == null) return;
        __result = ResolveAfter(__result, choiceContext, card, type);
    }

    private static async Task ResolveAfter(Task inner, PlayerChoiceContext context, CardModel card, AutoPlayType type)
    {
        await inner;
        RecordingSession.Current?.RecordAutoPlayResolved(context, card, type);
    }
}

[HarmonyPatch(typeof(CrystalSphereMinigame))]
internal static class CrystalSpherePatches
{
    // The constructor generates the board.
    [HarmonyPostfix, HarmonyPatch(MethodType.Constructor, typeof(Player), typeof(MegaCrit.Sts2.Core.Random.Rng), typeof(int))]
    private static void Board(CrystalSphereMinigame __instance) => RecordingSession.Current?.RecordCrystalSphereBoard(__instance);

    // A prefix, before the click spends a divination.
    [HarmonyPrefix, HarmonyPatch(nameof(CrystalSphereMinigame.CellClicked))]
    private static void Click(CrystalSphereMinigame __instance, CrystalSphereCell clickedCell)
    {
        if (clickedCell != null) RecordingSession.Current?.RecordCrystalSphereClick(__instance, clickedCell);
    }
}

// ------------------------------------------------------------------ decision timing (spgn-spec E12)

/// <summary>
/// The local player asked for an action: a card play, potion, end of turn, map move or relic pick. On a client the
/// action reaches the local queue only after the host's echo, so this is the input moment.
/// </summary>
[HarmonyPatch(typeof(ActionQueueSynchronizer), nameof(ActionQueueSynchronizer.RequestEnqueue))]
internal static class ActionRequestPatch
{
    private static void Prefix(GameAction action)
    {
        if (action != null) RecordingSession.Current?.OnActionRequested(action);
    }
}

/// <summary>An action paused for its owner's choice: when it is the local player's, the game now waits on them.</summary>
[HarmonyPatch(typeof(ActionQueueSet), nameof(ActionQueueSet.PauseActionForPlayerChoice))]
internal static class ChoiceOfferedPatch
{
    private static void Postfix(GameAction action)
    {
        if (action != null) RecordingSession.Current?.OnChoiceOffered(action.OwnerId);
    }
}

/// <summary>
/// The game's pause flag (the pause menu). The game's own run timer leaves the same time out in single player.
/// </summary>
[HarmonyPatch(typeof(RunManager), nameof(RunManager.IsPaused), MethodType.Setter)]
internal static class PausedPatch
{
    private static void Postfix(bool value) => RecordingSession.Current?.OnPausedChanged(value);
}

/// <summary>
/// Overlay screens (rewards, card rewards, card selection, …) opening or closing change what the player is asked:
/// the game waits on them from here.
/// </summary>
[HarmonyPatch(typeof(NOverlayStack))]
internal static class OverlayPatches
{
    [HarmonyPostfix, HarmonyPatch(nameof(NOverlayStack.Push))]
    private static void Pushed(IOverlayScreen screen)
    {
        RecordingSession.Current?.MarkReady();
        // E13 part E: watch a screen a mod opened for its pick.
        ModScreenWatch.OnPush(screen);
    }

    [HarmonyPostfix, HarmonyPatch(nameof(NOverlayStack.Remove))]
    private static void Removed(IOverlayScreen screen)
    {
        RecordingSession.Current?.MarkReady();
        if (screen != null) RecordingSession.Current?.OnModScreenRemoved(screen);
    }
}

/// <summary>
/// The map opened for the next move. Opened from the top bar, it is the player looking at the map, not the game
/// offering the move, so it is not a ready moment.
/// </summary>
[HarmonyPatch(typeof(NMapScreen), nameof(NMapScreen.Open))]
internal static class MapOpenedPatch
{
    private static void Postfix(bool isOpenedFromTopBar)
    {
        if (!isOpenedFromTopBar) RecordingSession.Current?.MarkReady();
    }
}
