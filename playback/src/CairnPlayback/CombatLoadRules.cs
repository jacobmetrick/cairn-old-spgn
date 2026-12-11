using System.Reflection;
using System.Text.Json.Nodes;

namespace CairnPlayback;

/// <summary>
/// The combat loader's decisions that need no game objects (docs/UNDO-VIA-SIMULATOR.md §8.27), apart from the code
/// that applies them so the unit tests can check them: which loaded cards are clones and what floor they get, how a
/// card's upgrade level is reached, which cards DampenPower downgraded, a power's applier, and the cards' saved
/// properties.
/// </summary>
internal static class CombatLoadRules
{
    /// <summary>The engine's <c>generated_in_combat</c> for a <c>CardModel.CreateClone</c> copy (GENERATED_AS_CLONE,
    /// C# <c>IsClone</c>); 1 is a card generated fresh.</summary>
    internal const int GeneratedAsClone = 2;

    /// <summary>Whether the engine's card <paramref name="c"/> is a clone.</summary>
    internal static bool IsClone(JsonObject c) => Int(c["combat_vars"]?["generated_in_combat"]) == GeneratedAsClone;

    /// <summary>A JSON integer, parsed (a long) or built in code (an int); null for anything else.</summary>
    private static long? Int(JsonNode? n) =>
        n is not JsonValue v ? null : v.TryGetValue<long>(out long l) ? l : v.TryGetValue<int>(out int i) ? i : null;

    /// <summary>
    /// A clone's floor added to deck (<c>CardModel.FloorAddedToDeck</c>, null for none) from the floors of the deck's
    /// cards with its id: <c>Found</c> with the one floor they agree on; else not found, <c>Ambiguous</c> when they
    /// disagree (nothing to go on when there is no such deck card).
    /// </summary>
    internal static (bool Found, int? Floor, bool Ambiguous) CloneFloor(IEnumerable<int?> deckFloors)
    {
        var floors = deckFloors.Distinct().Take(2).ToList();
        return floors.Count switch
        {
            1 => (true, floors[0], false),
            0 => (false, null, false),
            _ => (false, null, true),
        };
    }

    /// <summary>
    /// How a card at upgrade level <paramref name="current"/> gets to <paramref name="target"/>: whether to downgrade
    /// it first (to level 0, as <c>DowngradeInternal</c> does; DampenPower's downgrade), and, after upgrading it to
    /// the target, whether to finalize the upgrade (whenever an upgrade was made).
    /// </summary>
    internal static (bool Downgrade, bool Finalize) UpgradePlan(int current, int target)
    {
        if (target > current) return (false, true);
        if (target < current) return (true, target > 0);
        return (false, false);
    }

    /// <summary>
    /// The old upgrade level DampenPower keeps for a player card (<c>downgradedCardsToOldUpgradeLevels</c>): a card
    /// that is not upgraded while its deck card is, at the deck card's level; else none.
    /// </summary>
    internal static int? DampenedLevel(bool upgraded, int? deckLevel) =>
        !upgraded && deckLevel is > 0 ? deckLevel : null;

    /// <summary>A power's applier in <c>load.power_appliers</c>: the player, a monster's creature uid, or unknown
    /// (neither).</summary>
    internal static (bool Player, int? MonsterUid) Applier(JsonNode? a)
    {
        if (a is not JsonValue v) return (false, null);
        if (v.TryGetValue<string>(out var s)) return (s == "player", null);
        return v.TryGetValue<int>(out int uid) ? (false, uid) : (false, null);
    }

    /// <summary>
    /// Sets the <c>ints</c> of an engine <c>card_props</c> entry ({name, value}) by name on <paramref name="target"/>'s
    /// int properties, public or not, and returns the names it has no settable int property for.
    /// </summary>
    internal static List<string> SetIntProps(object target, JsonArray ints)
    {
        var missing = new List<string>();
        foreach (var node in ints)
        {
            if (node?["name"] is not JsonValue nv || !nv.TryGetValue<string>(out var name)) continue;
            var prop = target.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (prop?.SetMethod == null || prop.PropertyType != typeof(int)) { missing.Add(name); continue; }
            int v = (int)(Int(node["value"]) ?? 0);
            if ((int)prop.GetValue(target)! != v) prop.SetValue(target, v);
        }
        return missing;
    }

    /// <summary>
    /// Which engine monster each of the game's live monsters is (§8.39): the index into <paramref name="engine"/>, or
    /// null for a game monster the engine doesn't have at the target. First by combat ID: the engine's creature uids
    /// follow the game's combat IDs one up (the player's creature first; cairn-sim <c>driver.rs</c>
    /// <c>enemy_index</c>), so a game monster with combat ID c is the engine's one of its kind with uid c + 1. The
    /// rest are paired with the engine's next unpaired monster of their kind, in order. Without the first pass, a
    /// load after another load that already took out a dead monster paired the survivor with the dead one: two Corpse
    /// Slugs, the first killed (L865GRZWSP5A floor 4), and the survivor was taken out and made again under a new
    /// combat ID, which the tape's card targets don't name.
    /// </summary>
    internal static int?[] PairMonsters(IReadOnlyList<(string Kind, uint? CombatId)> game, IReadOnlyList<(string Kind, int Uid)> engine)
    {
        var pairs = new int?[game.Count];
        var taken = new bool[engine.Count];
        for (int i = 0; i < game.Count; i++)
        {
            if (game[i].CombatId is not uint c) continue;
            var match = Enumerable.Range(0, engine.Count)
                .Where(j => !taken[j] && engine[j].Kind == game[i].Kind && engine[j].Uid == c + 1).Take(2).ToList();
            if (match.Count != 1) continue;
            pairs[i] = match[0];
            taken[match[0]] = true;
        }
        int e = 0;
        for (int i = 0; i < game.Count; i++)
        {
            if (pairs[i] != null) continue;
            while (e < engine.Count && (taken[e] || engine[e].Kind != game[i].Kind)) e++;
            if (e >= engine.Count) continue;
            pairs[i] = e;
            taken[e++] = true;
        }
        return pairs;
    }
}
