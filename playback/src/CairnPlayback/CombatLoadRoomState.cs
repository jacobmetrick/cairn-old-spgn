using System.Collections;
using System.Reflection;
using System.Text.Json.Nodes;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves.Runs;

namespace CairnPlayback;

/// <summary>
/// What a fight keeps for its rewards, for the combat loader (docs/UNDO-VIA-SIMULATOR.md §8.15). A load that jumps
/// past a monster's death or escape skips the game's own death and escape code, which records it:
/// <list type="bullet">
/// <item>The stolen gold a killed Heist carrier hands back: <c>HeistPower.BeforeDeath</c> adds a gold reward to the
/// room (<c>CombatRoom.AddExtraReward</c>, marked stolen back). Written from the engine's
/// <c>heist_recovered_gold</c>: the room's stolen-back gold rewards are replaced by one of that amount.</item>
/// <item>The monsters that escaped (<c>CombatState.EscapedCreatures</c>), which set the share of the room's gold
/// (<c>EncounterModel.CalculateGoldProportion</c>). Written from the engine's <c>escaped</c> uids; one with no live
/// creature (it came and went after the live decision) gets a detached creature of its kind.</item>
/// <item>An encounter's "gold was stolen" flag (the Gremlin Merc fight's, set when the merc dies with stolen gold, read
/// with an escape): set from the engine's state, a dead monster still holding Thievery gold.</item>
/// <item>A Swipe thief's stolen card, out of the run deck while the thief holds it.</item>
/// <item>The Hunt's card rewards: <c>TheHunt.OnPlay</c> adds one per Fatal kill (<c>CombatRoom.AddExtraReward</c>,
/// a 3-card <c>CardReward</c> for the room). Written from the engine's <c>hunt_card_rewards</c> (§8.23).</item>
/// </list>
/// </summary>
internal static class CombatLoadRoomState
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private static readonly FieldInfo? ExtraRewardsField = typeof(CombatRoom).GetField("_extraRewards", Any);
    private static readonly FieldInfo? StolenBackField = typeof(GoldReward).GetField("_wasGoldStolenBack", Any);
    private static readonly FieldInfo? EscapedField = typeof(CombatState).GetField("_escapedCreatures", Any);

    private static int I(JsonNode? n, int fallback = 0) => n is JsonValue v && v.TryGetValue<long>(out long x) ? (int)x : fallback;
    private static string? S(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    internal static void Write(JsonObject load, JsonObject state, Player player, CombatState cs,
        IReadOnlyDictionary<int, Creature> monsters, Func<string, string, AbstractModel?> canonical, List<string> gaps)
    {
        if (UndoMeasure.LoadNoRoomState) return;
        var room = RunManager.Instance.DebugOnlyGetState()?.CurrentRoom as CombatRoom;
        if (room == null) { gaps.Add("room-state:no-combat-room"); return; }
        HeistGold(load, player, room, gaps);
        HuntCards(load, player, room, gaps);
        Escapes(load, state, cs, monsters, canonical, gaps);
        GoldStolen(state, room);
        Swipe(load, player, cs, monsters, gaps);
    }

    /// <summary>
    /// A Swipe thief's stolen card (<c>SwipePower.Steal</c>: the card leaves the run deck and the power keeps it until
    /// the thief dies, when <c>BeforeDeath</c> puts it back and offers it as a reward). From the engine's <c>swipe</c>
    /// (thief uid, the stolen combat card's uid as in <c>card_ids</c>): the thief's Swipe power holds that card and its
    /// deck card leaves the deck. A thief the engine has stolen nothing for holds nothing, and a card the game had
    /// taken goes back to the deck (at its end: the place it left is not known).
    /// </summary>
    private static void Swipe(JsonObject load, Player player, CombatState cs, IReadOnlyDictionary<int, Creature> monsters, List<string> gaps)
    {
        if (load["swipe"] is not JsonArray entries) return;
        var ids = load["card_ids"] as JsonObject;
        var deck = PileType.Deck.GetPile(player);
        var db = NetCombatCardDb.Instance;
        foreach (var (uid, cr) in monsters)
        {
            if (!cs.Enemies.Contains(cr) || cr.Powers.OfType<SwipePower>().FirstOrDefault() is not { } swipe) continue;
            var held = entries.OfType<JsonObject>().FirstOrDefault(e => I(e["thief"], -1) == uid && e["reclaimed"] is JsonValue r && !r.GetValue<bool>());
            CardModel? want = null;
            if (held != null)
            {
                int? number = held["card"] is JsonValue c && ids?[c.ToString()] is JsonValue n && n.TryGetValue<long>(out long k) ? (int)k : null;
                if (number is not int no || !db.TryGetCard((uint)no, out want) || want == null) { gaps.Add("swipe-card"); continue; }
            }
            if (swipe.StolenCard == want) continue;
            if (swipe.StolenCard?.DeckVersion is { } back && !deck.Cards.Contains(back))
            {
                back.HasBeenRemovedFromState = false;
                deck.AddInternal(back, -1, silent: true);
                gaps.Add("swipe-returned-at-deck-end");
            }
            swipe.StolenCard = want;
            if (want == null) continue;
            swipe.Target = player.Creature;
            // As the steal does: the combat card leaves the fight (CardPileCmd.RemoveFromCombat) and its deck card the
            // deck (CardPileCmd.RemoveFromDeck), both through RemoveFromState.
            if (!want.HasBeenRemovedFromState) want.RemoveFromState();
            if (want.DeckVersion is { } taken && deck.Cards.Contains(taken)) taken.RemoveFromState();
        }
    }

    private static void HeistGold(JsonObject load, Player player, CombatRoom room, List<string> gaps)
    {
        if (load["heist_recovered_gold"] is not JsonValue) return;
        int gold = I(load["heist_recovered_gold"]);
        if (ExtraRewardsField?.GetValue(room) is not IDictionary extra || StolenBackField == null) { gaps.Add("room-state:extra-rewards"); return; }
        if (extra.Contains(player) && extra[player] is List<Reward> list)
            list.RemoveAll(r => r is GoldReward g && StolenBackField.GetValue(g) is true);
        if (gold > 0) room.AddExtraReward(player, new GoldReward(gold, player, wasGoldStolenBack: true));
    }

    /// <summary>
    /// The Hunt's card rewards (§8.23). The room's extra rewards of the form <c>TheHunt.OnPlay</c> adds (a plain
    /// <c>CardReward</c> made with <c>CardCreationOptions.ForRoom</c>, 3 cards) are brought to the engine's count:
    /// missing ones are added at the end, as the kill adds them, and extra ones (a rewind past a kill the live fight
    /// played) are taken from the end. No event fight's own extra rewards have this form: the events that start a fight
    /// (<c>EventModel.EnterCombatWithoutExitingEvent</c>) add relic, potion and special-card rewards.
    /// </summary>
    private static void HuntCards(JsonObject load, Player player, CombatRoom room, List<string> gaps)
    {
        if (load["hunt_card_rewards"] is not JsonValue) return;
        int want = I(load["hunt_card_rewards"]);
        if (ExtraRewardsField?.GetValue(room) is not IDictionary extra) { gaps.Add("room-state:extra-rewards"); return; }
        if (room.RoomType == RoomType.Event) { if (want > 0) gaps.Add("room-state:hunt-in-event-room"); return; }
        var list = extra.Contains(player) ? extra[player] as List<Reward> : null;
        // The form CardReward.ToSerializable gives The Hunt's reward, made from the options alone: a CardReward made
        // only to compare would stay subscribed to the player's RelicObtained.
        var options = CardCreationOptions.ForRoom(player, room.RoomType);
        var form = new SerializableReward
        {
            RewardType = RewardType.Card, Source = options.Source, RarityOdds = options.RarityOdds, OptionCount = HuntCardCount,
            CardPoolIds = options.CardPools.Select(p => p.Id).ToList(),
        };
        var (remove, add) = HuntPlan((list ?? new List<Reward>()).Select(r => IsHuntReward(r, form)).ToList(), want);
        foreach (int i in remove.OrderByDescending(i => i))
        {
            Unsubscribe(list![i], player, gaps);
            list.RemoveAt(i);
        }
        for (int k = 0; k < add; k++) room.AddExtraReward(player, new CardReward(options, HuntCardCount, player));
    }

    private const int HuntCardCount = 3;
    private static readonly EventInfo? RelicObtainedEvent = typeof(Player).GetEvent("RelicObtained", Any);
    private static readonly MethodInfo? OnRelicObtained = typeof(CardReward).GetMethod("OnRelicObtained", Any);

    /// <summary>A card reward taken out of the room leaves the player's RelicObtained, as a claimed one does.</summary>
    private static void Unsubscribe(Reward r, Player player, List<string> gaps)
    {
        if (RelicObtainedEvent?.EventHandlerType is not { } type || OnRelicObtained == null) { gaps.Add("room-state:hunt-unsubscribe"); return; }
        RelicObtainedEvent.RemoveEventHandler(player, Delegate.CreateDelegate(type, r, OnRelicObtained));
    }

    private static bool IsHuntReward(Reward r, SerializableReward form)
    {
        if (r.GetType() != typeof(CardReward)) return false;
        try { return SameCardReward(r.ToSerializable(), form); }
        catch (NotImplementedException) { return false; } // set cards, a pool filter or flags: not The Hunt's
    }

    /// <summary>Two card rewards made from the same options: pools, source, rarity odds and number of cards.</summary>
    internal static bool SameCardReward(SerializableReward a, SerializableReward b) =>
        a.RewardType == RewardType.Card && b.RewardType == RewardType.Card && a.Source == b.Source &&
        a.RarityOdds == b.RarityOdds && a.OptionCount == b.OptionCount &&
        a.CardPoolIds.Select(p => p.ToString()).SequenceEqual(b.CardPoolIds.Select(p => p.ToString()));

    /// <summary>
    /// Which of the room's rewards to take out (indices of the last Hunt rewards) and how many Hunt rewards to add, for
    /// the room to hold <paramref name="want"/> of them.
    /// </summary>
    internal static (List<int> Remove, int Add) HuntPlan(IReadOnlyList<bool> isHunt, int want)
    {
        var at = Enumerable.Range(0, isHunt.Count).Where(i => isHunt[i]).ToList();
        want = Math.Max(0, want);
        return at.Count <= want ? (new List<int>(), want - at.Count) : (at.Skip(want).ToList(), 0);
    }

    private static void Escapes(JsonObject load, JsonObject state, CombatState cs, IReadOnlyDictionary<int, Creature> monsters,
        Func<string, string, AbstractModel?> canonical, List<string> gaps)
    {
        if (load["escaped"] is not JsonArray uids) return;
        if (EscapedField?.GetValue(cs) is not IList escaped) { gaps.Add("room-state:escaped"); return; }
        var enc = (state["encounter"] as JsonArray)?.OfType<JsonObject>().ToList() ?? new List<JsonObject>();
        escaped.Clear();
        foreach (int uid in uids.Select(u => I(u, -1)))
        {
            if (!monsters.TryGetValue(uid, out var cr))
            {
                string kind = S(enc.FirstOrDefault(m => I(m["uid"], -1) == uid)?["kind"]) ?? "";
                if (canonical("MONSTER", kind) is not MonsterModel canon) { gaps.Add("room-state:escaped-kind:" + kind); continue; }
                cr = cs.CreateCreature(canon.ToMutable(), CombatSide.Enemy, null);
            }
            if (cs.Enemies.Contains(cr)) cs.RemoveCreature(cr);
            escaped.Add(cr);
        }
    }

    private static void GoldStolen(JsonObject state, CombatRoom room)
    {
        var field = room.Encounter.GetType().GetField("_goldWasStolen", Any);
        if (field == null) return;
        bool stolen = (state["encounter"] as JsonArray)?.OfType<JsonObject>().Any(m =>
            I(m["hp"]) <= 0 && (m["powers"] as JsonArray)?.OfType<JsonObject>().Any(p =>
                CombatLoader.Norm(S(p["name"])) == "THIEVERY" && I(p["counter"]) > 0) == true) == true;
        if (field.GetValue(room.Encounter) is bool have && have != stolen) field.SetValue(room.Encounter, stolen);
    }
}
