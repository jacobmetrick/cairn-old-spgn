using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Potions;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Rewards;

namespace CairnPlayback;

/// <summary>
/// While a replay runs or is paused, the player's own moves are refused: the replay performs every move from the tape.
/// They are allowed while the replay is stuck on a step it cannot perform (do the step by hand, then press Skip), and
/// in single player after the overlay's Take over button: the first one ends the replay, before it runs, and hands the
/// run to the player (until then Resume replay goes back to the replay). In co-op there is
/// no taking over: the replay drives the other players from the tape, which no longer fits once the local player plays
/// differently.
/// <para>
/// Each move is refused where the game starts it, before anything changes: playing a card (<c>CardModel.TryManualPlay</c>),
/// using or discarding a potion, the End Turn button, a map vote, a relic pick, taking a reward, leaving the rewards
/// screen, an event option, a rest-site option, a purchase and opening the chest. The replay makes its own out-of-combat
/// moves through the same screens, so those are refused only when the replay is not performing a step
/// (<see cref="ReplayController.IsDriving"/>). As a last guard, an action of the local player queued neither by the
/// replay (<see cref="ReplayController.IsIssuing"/>) nor by the game itself (ready to begin the enemy turn, the map move,
/// the next-act vote of the proceed button) is dropped.
/// </para>
/// </summary>
[HarmonyPatch]
internal static class ReplayInputGuard
{
    /// <summary>True when a move of the player's own must be refused now; tells the player why.</summary>
    private static bool Refuse(string what, bool replayUsesThisPath = false)
    {
        if (ReplayController.Active is not { } c || c.Finished || c.IsStuck) return false;
        // After Take over the replay is paused, so the grace period after its last step no longer covers a move: only a
        // step still in progress is the replay's own (a card pick right after Take over went through as the replay's).
        if (replayUsesThisPath && (c.TakeOverPending ? c.IsPerformingStep : c.IsDriving)) return false;
        // After Take over, the player's first own move ends the replay here, before the move runs, and goes through.
        if (c.TakeOverPending)
        {
            c.HandOffToPlayer(what);
            return false;
        }
        c.RefusedMove(what);
        return true;
    }

    private static readonly HashSet<string> GameQueued = new(StringComparer.Ordinal)
    {
        nameof(ReadyToBeginEnemyTurnAction), nameof(MoveToMapCoordAction),
    };

    [HarmonyPatch(typeof(ActionQueueSynchronizer), nameof(ActionQueueSynchronizer.RequestEnqueue))]
    [HarmonyPrefix]
    public static bool BeforeEnqueue(GameAction action)
    {
        if (ReplayController.Active is not { } c || c.IsIssuing) return true;
        if (ReplayController.Me is not { } me || action.OwnerId != me.NetId) return true;
        string name = action.GetType().Name;
        if (GameQueued.Contains(name)) return true;
        return !Refuse(name, replayUsesThisPath: name == nameof(VoteToMoveToNextActAction));
    }

    [HarmonyPatch(typeof(CardModel), nameof(CardModel.TryManualPlay))]
    [HarmonyPrefix]
    public static bool BeforeCardPlay(Creature? target, ref bool __result)
    {
        if (!Refuse("play a card")) return true;
        __result = false;
        return false;
    }

    [HarmonyPatch(typeof(PotionModel), nameof(PotionModel.EnqueueManualUse))]
    [HarmonyPrefix]
    public static bool BeforePotion() => !Refuse("use a potion");

    [HarmonyPatch(typeof(NPotionPopup), "OnDiscardButtonPressed")]
    [HarmonyPrefix]
    public static bool BeforeDiscard() => !Refuse("discard a potion");

    [HarmonyPatch(typeof(NEndTurnButton), nameof(NEndTurnButton.CallReleaseLogic))]
    [HarmonyPrefix]
    public static bool BeforeEndTurn() => !Refuse("end the turn");

#if !STS2_0113_OR_LATER
    // v0.111: the map screen queues the vote itself; the replay queues its own (GameBuild.VoteForMapCoord), so this
    // path is only the player's.
    [HarmonyPatch(typeof(MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen), nameof(MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen.OnMapPointSelectedLocally))]
    [HarmonyPrefix]
    public static bool BeforeMapVote() => !Refuse("vote on the map");
#else
    [HarmonyPatch(typeof(MapSelectionSynchronizer), nameof(MapSelectionSynchronizer.OnLocalPlayerVotedFor))]
    [HarmonyPrefix]
    public static bool BeforeMapVote() => !Refuse("vote on the map", replayUsesThisPath: true);
#endif

    [HarmonyPatch(typeof(TreasureRoomRelicSynchronizer), nameof(TreasureRoomRelicSynchronizer.PickRelicLocally))]
    [HarmonyPrefix]
    public static bool BeforeRelicPick() => !Refuse("pick a relic", replayUsesThisPath: true);

    [HarmonyPatch(typeof(RewardsSetSynchronizer), nameof(RewardsSetSynchronizer.SelectLocalReward))]
    [HarmonyPrefix]
    public static bool BeforeReward(Reward reward, ref Task<bool> __result)
    {
        if (!Refuse("take a reward", replayUsesThisPath: true)) return true;
        __result = Task.FromResult(false);
        return false;
    }

    // A card reward's screen: the replay answers it through the screen's completion source (UiDriver.ResolveCardReward),
    // never through these, so any call is the player's. Unguarded, a pick after Take over went through without handing
    // off (the recorder missed it).
    [HarmonyPatch(typeof(MegaCrit.Sts2.Core.Nodes.Screens.CardSelection.NCardRewardSelectionScreen), "SelectCard")]
    [HarmonyPrefix]
    public static bool BeforeCardRewardPick() => !Refuse("pick a card");

    [HarmonyPatch(typeof(MegaCrit.Sts2.Core.Nodes.Screens.CardSelection.NCardRewardSelectionScreen), "OnAlternateRewardSelected")]
    [HarmonyPrefix]
    public static bool BeforeCardRewardAlternative() => !Refuse("pick a card reward option");

    [HarmonyPatch(typeof(NRewardsScreen), "OnProceedButtonPressed")]
    [HarmonyPrefix]
    public static bool BeforeLeavingRewards() => !Refuse("leave the rewards", replayUsesThisPath: true);

    [HarmonyPatch(typeof(NEventRoom), nameof(NEventRoom.OptionButtonClicked))]
    [HarmonyPrefix]
    public static bool BeforeEventOption() => !Refuse("choose an event option", replayUsesThisPath: true);

    [HarmonyPatch(typeof(RestSiteSynchronizer), nameof(RestSiteSynchronizer.ChooseLocalOption))]
    [HarmonyPrefix]
    public static bool BeforeRestOption(int index, ref Task<bool> __result)
    {
        if (!Refuse("choose a rest site option", replayUsesThisPath: true)) return true;
        __result = Task.FromResult(false);
        return false;
    }

#if !STS2_0113_OR_LATER
    // v0.111: a shop slot's click buys through MerchantEntry.OnTryPurchaseWrapper, which the replay (GameBuild.PurchaseLocal)
    // and Lord's Parasol call too; the slot's own handler is only the player's.
    [HarmonyPatch(typeof(MegaCrit.Sts2.Core.Nodes.Screens.Shops.NMerchantSlot), "OnSelected")]
    [HarmonyPrefix]
    public static bool BeforePurchase(ref Task __result)
    {
        if (!Refuse("buy something")) return true;
        __result = Task.CompletedTask;
        return false;
    }
#else
    [HarmonyPatch(typeof(MerchantSynchronizer), nameof(MerchantSynchronizer.PurchaseLocalEntry))]
    [HarmonyPrefix]
    public static bool BeforePurchase(MerchantEntry entry, ref Task<bool> __result)
    {
        if (!Refuse("buy something", replayUsesThisPath: true)) return true;
        __result = Task.FromResult(false);
        return false;
    }
#endif

    [HarmonyPatch(typeof(NTreasureRoom), "OnChestButtonReleased")]
    [HarmonyPrefix]
    public static bool BeforeChest() => !Refuse("open the chest", replayUsesThisPath: true);
}
