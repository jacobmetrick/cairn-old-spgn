using System.Collections;
using System.Reflection;
using System.Text.Json.Nodes;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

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
/// </list>
/// Not written: The Hunt's extra card rewards and Swipe's returned card, which the room's extra rewards can't tell
/// apart from an event fight's own.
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
        Escapes(load, state, cs, monsters, canonical, gaps);
        GoldStolen(state, room);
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
