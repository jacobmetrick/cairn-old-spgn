using System.Reflection;
using System.Text.Json.Nodes;
using MegaCrit.Sts2.Core.Models;

namespace CairnPlayback;

/// <summary>
/// Relic state kept for a turn or a combat, for the combat loader (docs/UNDO-VIA-SIMULATOR.md §8.13): the relics whose
/// in-combat state is a private field (or a property with a private setter) rather than the one saved property
/// <see cref="CombatLoader"/>'s relic tables write. Each comes from the engine's relic <c>counter</c> (the wire's relic
/// object; left out when 0), unpacked as sts2-core packs it (Pocketwatch: low byte this turn, next byte last turn;
/// Rainbow Ring: a bit per card type and one for "activated"). Mapping from sts2-core's relic code against the v0.114.0
/// decompile. A field that holds the card or play being resolved is set only mid-play and is left alone.
/// A property of the field's name (without the underscore, capitalized) is set when it has a setter, so the relic's
/// own display update runs; otherwise the field.
/// </summary>
internal static class CombatLoadRelicData
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    /// <summary>The game relic class → (member, value from the engine counter).</summary>
    private static readonly Dictionary<string, (string Member, Func<int, decimal> Value)[]> Rules = new()
    {
        ["Kunai"] = [("_attacksPlayedThisTurn", c => c)],
        ["Shuriken"] = [("_attacksPlayedThisTurn", c => c)],
        ["OrnamentalFan"] = [("_attacksPlayedThisTurn", c => c)],
        ["Kusarigama"] = [("_attacksPlayedThisTurn", c => c)],
        ["LetterOpener"] = [("_skillsPlayedThisTurn", c => c)],
        ["BrilliantScarf"] = [("_cardsPlayedThisTurn", c => c)],
        ["Pocketwatch"] = [("_cardsPlayedThisTurn", c => c & 0xff), ("_cardsPlayedLastTurn", c => (c >> 8) & 0xff)],
        ["RainbowRing"] =
        [
            ("_attacksPlayedThisTurn", c => c & 1), ("_skillsPlayedThisTurn", c => (c >> 1) & 1),
            ("_powersPlayedThisTurn", c => (c >> 2) & 1), ("_activationCountThisTurn", c => (c >> 3) & 1),
        ],
        ["MiniRegent"] = [("_usedThisTurn", c => c)],
        ["Regalite"] = [("_usedThisTurn", c => c)],
        ["MusicBox"] = [("_wasUsedThisTurn", c => c & 1)],
        ["ConductorsBaton"] = [("_triggeredThisTurn", c => c)],
        ["DemonTongue"] = [("_triggeredThisTurn", c => c)],
        ["BeatingRemnant"] = [("_damageReceivedThisTurn", c => c)],
        ["CentennialPuzzle"] = [("_usedThisCombat", c => c)],
        ["BurningSticks"] = [("_wasUsedThisCombat", c => c)],
        ["Permafrost"] = [("_activatedThisCombat", c => c)],
        ["ThrowingAxe"] = [("_usedThisCombat", c => c)],
        ["RuinedHelmet"] = [("_usedThisCombat", c => c)],
        // 1 = used; 0 = armed; below 0 = waiting on a card mid-play.
        ["Vambrace"] = [("_blockGainedThisCombat", c => c == 1 ? 1 : 0)],
        // 0 = armed, 1 = captured mid-play, 2 = finished.
        ["UnsettlingLamp"] = [("_isFinishedTriggering", c => c == 2 ? 1 : 0)],
        ["PaelsEye"] = [("_usedThisCombat", c => c & 1)],
        // Above 0 = turns of cooldown left; below 0 = waiting on a card mid-play.
        ["PaelsLegion"] = [("_cooldown", c => Math.Max(c, 0))],
        ["RedSkull"] = [("_strengthApplied", c => c)],
        ["BeltBuckle"] = [("_dexterityApplied", c => c)],
        ["Metronome"] = [("_orbsChanneled", c => c)],
        ["LavaLamp"] = [("_tookDamageThisCombat", c => c)],
        ["Byrdpip"] = [("_swoopsPlayed", c => c)],
    };

    /// <summary>Writes the engine relic <paramref name="r"/>'s counter into the game relic.</summary>
    internal static void Write(RelicModel relic, JsonObject? r, List<string> gaps)
    {
        if (UndoMeasure.LoadNoRelicData) return;
        var t = relic.GetType();
        if (!Rules.TryGetValue(t.Name, out var rules)) return;
        int counter = r?["counter"] is JsonValue v && v.TryGetValue<long>(out long n) ? (int)n : 0;
        foreach (var (member, value) in rules)
            if (!Set(relic, t, member, value(counter))) gaps.Add($"relic-data:{t.Name}.{member}");
    }

    private static bool Set(object owner, Type t, string field, decimal v)
    {
        string propName = char.ToUpperInvariant(field[1]) + field[2..];
        var prop = t.GetProperty(propName, Any);
        if (prop != null && prop.GetSetMethod(true) != null && Convert(prop.PropertyType, v) is { } pv)
        {
            if (!Equals(prop.GetValue(owner), pv)) prop.SetValue(owner, pv);
            return true;
        }
        for (var b = t; b != null; b = b.BaseType)
            if (b.GetField(field, Any | BindingFlags.DeclaredOnly) is { } f && Convert(f.FieldType, v) is { } fv)
            {
                if (!Equals(f.GetValue(owner), fv)) f.SetValue(owner, fv);
                return true;
            }
        return false;
    }

    private static object? Convert(Type t, decimal v) =>
        t == typeof(bool) ? v != 0 : t == typeof(int) ? (int)v : t == typeof(decimal) ? v : null;
}
