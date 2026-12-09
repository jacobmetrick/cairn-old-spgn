using System.Collections;
using System.Reflection;
using System.Text.Json.Nodes;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Relics;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;

namespace CairnPlayback;

/// <summary>
/// The run's relics for the combat loader: a relic obtained or removed during the fight (a dev console <c>relic</c>
/// command; L865GRZWSP5A floor 7 adds Kunai and Shuriken mid-fight). The engine's fight rows hold only relics with a
/// combat side, so it also exports the run's relic list (<c>run_relics</c>) and its relic grab bags
/// (<c>relic_bags</c>). The loader makes the player's relics that list, as <c>RelicCmd.Obtain</c> and
/// <c>RelicCmd.Remove</c> leave them, without their obtain or remove effects (the engine's state already has what they
/// did):
/// <list type="bullet">
/// <item>a relic the engine has and the player doesn't is added at the engine's position and taken out of the player's
/// and the shared grab bag (unless stackable), and its floor is the run's current one;</item>
/// <item>a relic the player has and the engine doesn't is removed and goes back into each grab bag the engine has it
/// in, before the first relic that follows it there and is still in the game's bag.</item>
/// </list>
/// Not written: the map point history's relic entries (<c>RelicChoices</c>, <c>RelicsRemoved</c>).
/// </summary>
internal static class CombatLoadRunRelics
{
    private static readonly FieldInfo? DequesField = typeof(RelicGrabBag).GetField("_deques", BindingFlags.Instance | BindingFlags.NonPublic);

    public static void Load(JsonObject load, Player player, List<string> gaps)
    {
        if (load["run_relics"] is not JsonArray list) return;
        var want = list.Select(x => CombatLoader.Norm(x?.GetValue<string>())).ToList();
        var bags = load["relic_bags"] as JsonObject;
        IRunState run = player.RunState;

        // Removed: relics the player holds past the engine's list (count by id, stackable relics included).
        var left = new List<string>(want);
        foreach (var relic in player.Relics.ToList())
        {
            int i = left.IndexOf(CombatLoader.Norm(relic.Id.Entry));
            if (i >= 0) { left.RemoveAt(i); continue; }
            try
            {
                player.RemoveRelicInternal(relic);
                if (!relic.IsStackable)
                {
                    PutBack(player.RelicGrabBag, bags?["player"] as JsonObject, relic, gaps);
                    PutBack(run.SharedRelicGrabBag, bags?["shared"] as JsonObject, relic, gaps);
                }
            }
            catch (Exception ex) { gaps.Add($"run-relic-remove:{relic.Id.Entry}:{ex.GetType().Name}"); }
        }

        // Added: the engine's relics the player lacks, at the engine's position.
        var have = player.Relics.Select(r => CombatLoader.Norm(r.Id.Entry)).ToList();
        for (int pos = 0; pos < want.Count; pos++)
        {
            string key = want[pos];
            int at = have.IndexOf(key);
            if (at >= 0) { have[at] = ""; continue; }
            if (CombatLoader.Canonical("RELIC", key) is not RelicModel canon) { gaps.Add("run-relic-unknown:" + key); continue; }
            try
            {
                var relic = canon.ToMutable();
                player.AddRelicInternal(relic, Math.Min(pos, player.Relics.Count));
                have.Insert(Math.Min(pos, have.Count), "");
                if (!relic.IsStackable)
                {
                    player.RelicGrabBag.Remove(relic);
                    run.SharedRelicGrabBag.Remove(relic);
                }
                relic.FloorAddedToDeck = run.TotalFloor;
            }
            catch (Exception ex) { gaps.Add($"run-relic-add:{key}:{ex.GetType().Name}"); }
        }
    }

    /// <summary>
    /// Puts a removed relic back into a grab bag where the engine's bag of its rarity has it: before the first relic
    /// that follows it there and is still in the game's deque, else at the end. Nothing when the engine's bag lacks it.
    /// </summary>
    private static void PutBack(RelicGrabBag bag, JsonObject? engineBags, RelicModel relic, List<string> gaps)
    {
        if (engineBags?[relic.Rarity.ToString()] is not JsonArray engine) return;
        var order = engine.Select(x => CombatLoader.Norm(x?.GetValue<string>())).ToList();
        int idx = order.IndexOf(CombatLoader.Norm(relic.Id.Entry));
        if (idx < 0) return;
        if (DequesField?.GetValue(bag) is not IDictionary deques) { gaps.Add("run-relic-bag"); return; }
        if (!bag.IsPopulated) return;
        if (deques[relic.Rarity] is not List<RelicModel> deque)
        {
            deque = new List<RelicModel>();
            deques[relic.Rarity] = deque;
        }
        if (deque.Any(r => r.Id == relic.Id)) return;
        var canon = relic.CanonicalInstance;
        int insert = deque.Count;
        for (int j = idx + 1; j < order.Count; j++)
        {
            int k = deque.FindIndex(r => CombatLoader.Norm(r.Id.Entry) == order[j]);
            if (k >= 0) { insert = k; break; }
        }
        deque.Insert(insert, canon);
    }
}
