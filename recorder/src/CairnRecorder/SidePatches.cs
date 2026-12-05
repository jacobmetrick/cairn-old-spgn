using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Game.PeerInput;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Game.Flavor;
using MegaCrit.Sts2.Core.Nodes.Multiplayer;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Nodes.Screens.Capstones;
using MegaCrit.Sts2.Core.Nodes.Screens.InspectScreens;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.Shops;
using MegaCrit.Sts2.Core.Nodes.Screens.TreasureRoomRelic;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Runs;
using SpgnWriter;

namespace CairnRecorder;

// spgn-spec E17. Every hook only observes and catches its own exceptions (RecordingSession.SideData).

// ---- The recording player's screens ----

[HarmonyPatch(typeof(NCardPileScreen), nameof(NCardPileScreen.ShowScreen))]
internal static class PileScreenPatch
{
    /// <summary>The pile of the pile screen being opened, read when the capstone opens.</summary>
    internal static PileType? Showing;
    private static void Prefix(CardPile pile) { try { Showing = pile?.Type; } catch { Showing = null; } }
    private static void Postfix() => Showing = null;
}

[HarmonyPatch(typeof(NMultiplayerPlayerExpandedState), nameof(NMultiplayerPlayerExpandedState.Create))]
internal static class PlayerStateScreenPatch
{
    internal static Player? Showing;
    private static void Prefix(Player player) => Showing = player;
}

[HarmonyPatch(typeof(NCapstoneContainer), nameof(NCapstoneContainer.Open))]
internal static class CapstoneOpenPatch
{
    private static void Postfix(ICapstoneScreen screen)
    {
        var session = RecordingSession.Current;
        if (session == null) return;
        object? detail = null;
        try
        {
            if (screen is NCardPileScreen && PileScreenPatch.Showing is { } pile)
                detail = SideCodes.Code(SideCodes.Piles, pile.ToString());
            else if (screen is NMultiplayerPlayerExpandedState) detail = session.PlayerDetail(PlayerStateScreenPatch.Showing);
        }
        catch { detail = null; }
        PlayerStateScreenPatch.Showing = null;
        session.OnCapstoneOpened(screen, detail);
    }
}

[HarmonyPatch(typeof(NCapstoneContainer), nameof(NCapstoneContainer.Close))]
internal static class CapstoneClosePatch
{
    private static void Postfix() => RecordingSession.Current?.OnCapstoneClosed();
}

[HarmonyPatch(typeof(NMapScreen), nameof(NMapScreen.Open))]
internal static class MapOpenPatch
{
    private static void Postfix() => RecordingSession.Current?.OnMapVisible(true);
}

[HarmonyPatch(typeof(NMapScreen), nameof(NMapScreen.Close))]
internal static class MapClosePatch
{
    private static void Postfix() => RecordingSession.Current?.OnMapVisible(false);
}

[HarmonyPatch(typeof(NInspectCardScreen), nameof(NInspectCardScreen.Open))]
internal static class InspectCardOpenPatch
{
    private static void Postfix(List<CardModel> cards, int index) =>
        RecordingSession.Current?.OnInspect(SideCodes.InspectCard, cards != null && index >= 0 && index < cards.Count ? cards[index] : null);
}

[HarmonyPatch(typeof(NInspectCardScreen), nameof(NInspectCardScreen.Close))]
internal static class InspectCardClosePatch
{
    private static void Postfix() => RecordingSession.Current?.OnInspect(SideCodes.InspectCard, null);
}

[HarmonyPatch(typeof(NInspectRelicScreen), nameof(NInspectRelicScreen.Open))]
internal static class InspectRelicOpenPatch
{
    private static void Postfix(RelicModel relic) => RecordingSession.Current?.OnInspect(SideCodes.InspectRelic, relic);
}

[HarmonyPatch(typeof(NInspectRelicScreen), nameof(NInspectRelicScreen.Close))]
internal static class InspectRelicClosePatch
{
    private static void Postfix() => RecordingSession.Current?.OnInspect(SideCodes.InspectRelic, null);
}

// ---- Emotes and pings ----

[HarmonyPatch(typeof(ReactionSynchronizer), nameof(ReactionSynchronizer.SendLocalReaction))]
internal static class LocalReactionPatch
{
    private static readonly FieldInfo? Container = AccessTools.Field(typeof(ReactionSynchronizer), "_container");

    private static void Postfix(ReactionSynchronizer __instance, ReactionType type, Vector2 mouseScreenPos)
    {
        var session = RecordingSession.Current;
        if (session == null) return;
        Vector2 normalized;
        try { normalized = NetCursorHelper.GetNormalizedPosition(mouseScreenPos, Container?.GetValue(__instance) as Control); }
        catch { normalized = Vector2.Zero; }
        session.OnReaction(null, type, normalized);
    }
}

[HarmonyPatch]
internal static class RemoteReactionPatch
{
    private static MethodBase? TargetMethod() => AccessTools.Method(typeof(ReactionSynchronizer), "HandleReactionMessage");
    private static bool Prepare() => TargetMethod() != null;
    private static void Postfix(ReactionMessage message, ulong senderId) =>
        RecordingSession.Current?.OnReaction(senderId, message.type, message.normalizedPosition);
}

[HarmonyPatch(typeof(FlavorSynchronizer), nameof(FlavorSynchronizer.SendEndTurnPing))]
internal static class LocalEndTurnPingPatch
{
    private static readonly FieldInfo? NextAllowed = AccessTools.Field(typeof(FlavorSynchronizer), "_nextAllowedPingTime");

    // The game drops a ping sent within a second of the last; only a ping it sends is recorded.
    private static void Prefix(FlavorSynchronizer __instance, out ulong __state)
    {
        try { __state = NextAllowed?.GetValue(__instance) is ulong v ? v : 0; }
        catch { __state = 0; }
    }

    private static void Postfix(FlavorSynchronizer __instance, ulong __state)
    {
        try
        {
            if (NextAllowed?.GetValue(__instance) is ulong after && after != __state) RecordingSession.Current?.OnLocalEndTurnPing();
        }
        catch { /* side data only */ }
    }
}

// ---- Offers ----

[HarmonyPatch(typeof(NCardRewardSelectionScreen), nameof(NCardRewardSelectionScreen.ShowScreen))]
internal static class CardRewardOfferPatch
{
    private static void Postfix(IReadOnlyList<CardCreationResult> options) =>
        RecordingSession.Current?.OfferCards(OfferType.CardReward, options?.Select(o => o?.Card) ?? Enumerable.Empty<CardModel?>());
}

[HarmonyPatch(typeof(NChooseACardSelectionScreen), nameof(NChooseACardSelectionScreen.ShowScreen))]
internal static class ChooseACardOfferPatch
{
    private static void Postfix(IReadOnlyList<CardModel> cards, bool canSkip) =>
        RecordingSession.Current?.OfferCards(OfferType.ChooseACard, cards ?? (IReadOnlyList<CardModel?>)Array.Empty<CardModel?>(), canSkip);
}

[HarmonyPatch(typeof(NChooseARelicSelection), nameof(NChooseARelicSelection.ShowScreen))]
internal static class ChooseARelicOfferPatch
{
    private static void Postfix(IReadOnlyList<RelicModel> relics) => RecordingSession.Current?.OfferRelics(OfferType.ChooseARelic, relics);
}

[HarmonyPatch(typeof(NTreasureRoomRelicCollection), nameof(NTreasureRoomRelicCollection.InitializeRelics))]
internal static class TreasureOfferPatch
{
    private static void Postfix() =>
        RecordingSession.Current?.OfferRelics(OfferType.TreasureRelics, RunManager.Instance.TreasureRoomRelicSynchronizer?.CurrentRelics);
}

[HarmonyPatch(typeof(NRewardsScreen), nameof(NRewardsScreen.ShowScreen))]
internal static class RewardsOfferPatch
{
    private static void Postfix(RewardsSet set)
    {
        if (set != null) RecordingSession.Current?.OfferRewards(set);
    }
}

[HarmonyPatch(typeof(NMerchantInventory), nameof(NMerchantInventory.Initialize))]
internal static class ShopOfferPatch
{
    private static void Postfix(MerchantInventory inventory)
    {
        if (inventory != null) RecordingSession.Current?.OfferShop(inventory);
    }
}

[HarmonyPatch(typeof(EventModel), "SetEventState", typeof(LocString), typeof(IEnumerable<EventOption>))]
internal static class EventOptionsOfferPatch
{
    private static void Postfix(EventModel __instance, IEnumerable<EventOption> eventOptions) =>
        RecordingSession.Current?.OfferEventOptions(__instance, eventOptions?.ToList());
}
