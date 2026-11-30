using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Rewards;

namespace CairnPlayback;

/// <summary>
/// A replay has no Stop button: when the player acts in the run themselves, the replay stops and leaves the run to
/// them (<see cref="ReplayController.TakenOver"/>).
/// <list type="bullet">
/// <item>Actions: every action of the local player goes through <c>ActionQueueSynchronizer.RequestEnqueue</c>. The replay
/// marks its own (<see cref="ReplayController.IsIssuing"/>); the game queues three by itself (ready to begin the enemy
/// turn, the map move once every vote is in, and the next-act vote cast by the rewards screen's proceed button, which
/// the replay also clicks). Any other is the player's: a card, a potion, ending or un-ending the turn, a map or relic
/// vote, a console command.</item>
/// <item>Out of combat, the game's own entry points for the local player's decisions (taking or leaving rewards, an
/// event or rest-site option, a purchase, opening the chest) count as the player's when the replay is not performing
/// a step (<see cref="ReplayController.IsDriving"/>), since the replay makes those through the same screens.</item>
/// </list>
/// </summary>
[HarmonyPatch]
internal static class ReplayTakeover
{
    private static readonly HashSet<string> GameQueued = new(StringComparer.Ordinal)
    {
        nameof(ReadyToBeginEnemyTurnAction), nameof(MoveToMapCoordAction),
    };

    [HarmonyPatch(typeof(ActionQueueSynchronizer), nameof(ActionQueueSynchronizer.RequestEnqueue))]
    [HarmonyPrefix]
    public static void BeforeEnqueue(GameAction action)
    {
        if (ReplayController.Active is not { } c || c.IsIssuing) return;
        if (ReplayController.Me is not { } me || action.OwnerId != me.NetId) return;
        string name = action.GetType().Name;
        if (GameQueued.Contains(name)) return;
        if (name == nameof(VoteToMoveToNextActAction) && c.IsDriving) return;
        c.TakenOver(Describe(name));
    }

    private static string Describe(string actionType) => actionType switch
    {
        nameof(PlayCardAction) => "played a card",
        nameof(EndPlayerTurnAction) => "ended the turn",
        nameof(UndoEndPlayerTurnAction) => "took back the end of the turn",
        nameof(VoteForMapCoordAction) => "voted on the map",
        nameof(VoteToMoveToNextActAction) => "moved on to the next act",
        _ when actionType.Contains("Potion", StringComparison.Ordinal) => "used a potion",
        _ when actionType.Contains("Relic", StringComparison.Ordinal) => "picked a relic",
        _ => $"acted ({actionType})",
    };

    private static void OutOfCombat(string what)
    {
        if (ReplayController.Active is { } c && !c.IsDriving) c.TakenOver(what);
    }

    [HarmonyPatch(typeof(RewardsSetSynchronizer), nameof(RewardsSetSynchronizer.SelectLocalReward))]
    [HarmonyPrefix]
    public static void BeforeReward(Reward reward) => OutOfCombat("took a reward");

    [HarmonyPatch(typeof(RewardsSetSynchronizer), nameof(RewardsSetSynchronizer.SkipLocalRewardsSet))]
    [HarmonyPrefix]
    public static void BeforeLeavingRewards() => OutOfCombat("left the rewards");

    [HarmonyPatch(typeof(EventSynchronizer), nameof(EventSynchronizer.ChooseLocalOption))]
    [HarmonyPrefix]
    public static void BeforeEventOption() => OutOfCombat("chose an event option");

    [HarmonyPatch(typeof(RestSiteSynchronizer), nameof(RestSiteSynchronizer.ChooseLocalOption))]
    [HarmonyPrefix]
    public static void BeforeRestOption() => OutOfCombat("chose a rest site option");

    [HarmonyPatch(typeof(MerchantSynchronizer), nameof(MerchantSynchronizer.PurchaseLocalEntry))]
    [HarmonyPrefix]
    public static void BeforePurchase(MerchantEntry entry) => OutOfCombat("bought something");

    [HarmonyPatch(typeof(OneOffSynchronizer), nameof(OneOffSynchronizer.DoLocalTreasureRoomRewards))]
    [HarmonyPrefix]
    public static void BeforeChest() => OutOfCombat("opened the chest");
}
