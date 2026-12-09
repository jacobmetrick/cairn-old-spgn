using System.Reflection;
using System.Text.Json.Nodes;
using MegaCrit.Sts2.Core.Models;

namespace CairnPlayback;

/// <summary>
/// Power internal data for the combat loader (docs/UNDO-VIA-SIMULATOR.md §8.12): what a power keeps beyond its amount
/// and applier, written from the engine's per-power <c>counter</c> and <c>skip_next_tick</c>.
/// <para>
/// The engine keeps one scratch counter per power instance; the game keeps the same fact in the power's internal data
/// (<c>PowerModel.InitInternalData</c>'s <c>Data</c> object), a private field, or a dynamic var. The table maps one to
/// the other, power by power (sts2-core's uses of <c>Power::counter</c> against the v0.114.0 decompile). Fields that
/// hold a reference (the attack or card being played, a card-to-amount map) are only set while a card resolves; a
/// combat decision is between plays, so they are empty there and not written. Everything goes through reflection by
/// name, so a game build without a field or power is skipped (a gap), not a build error.
/// </para>
/// </summary>
internal static class CombatLoadPowerData
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private static readonly FieldInfo? InternalDataField = typeof(PowerModel).GetField("_internalData", Any);

    /// <summary>Where a value goes: <c>data:</c> an internal-data field, <c>field:</c> a private field of the power,
    /// <c>var:</c> a dynamic var's base value.</summary>
    private sealed record Rule(string Target, Func<int, int, int, decimal> Value);

    /// <summary>The game power class → its rules; the function takes (counter, amount, turn number).</summary>
    private static readonly Dictionary<string, Rule[]> Rules = new()
    {
        ["HardenedShellPower"] = [new("data:damageReceivedThisTurn", (c, _, _) => c)],
        ["SlowPower"] = [new("var:SlowAmount", (c, _, _) => c), new("var:DisplayAmount", (c, _, _) => c * 10)],
        ["SurroundedPower"] = [new("field:_facing", (c, _, _) => c)],
        ["OrbitPower"] = [new("data:energySpent", (c, _, _) => c), new("data:triggerCount", (c, _, _) => c / 4)],
        ["AutomationPower"] = [new("data:cardsLeft", (c, _, _) => 10 - c)],
        ["CacophonyPower"] = [new("var:Cards", (c, _, _) => 33 - c)],
        ["WitheringPresencePower"] = [new("var:CardsLeft", (c, _, _) => 6 - c)],
        ["PanachePower"] =
        [
            new("data:alreadyApplied", (c, _, _) => c >= 0 ? 1 : 0),
            new("var:CardsLeft", (c, _, _) => c >= 0 ? c : 5),
        ],
        ["ToricToughnessPower"] = [new("var:Block", (c, _, _) => c)],
        ["TheBombPower"] = [new("var:Damage", (c, _, _) => c)],
        ["CrimsonMantlePower"] = [new("var:SelfDamage", (c, _, _) => c)],
        ["InfernoPower"] = [new("var:SelfDamage", (c, _, _) => c)],
        ["EnnuiPower"] = [new("var:Cards", (c, _, _) => c)],
        ["ThieveryPower"] = [new("var:Gold", (c, _, _) => c)],
        ["MonologuePower"] = [new("var:StrengthApplied", (c, _, _) => c)],
        ["DarkEmbracePower"] = [new("data:etherealCount", (c, _, _) => c)],
        ["JugglingPower"] = [new("data:attacksPlayedThisTurn", (c, _, _) => c)],
        ["PaleBlueDotPower"] = [new("data:alreadyActivatedThisTurn", (c, _, _) => c > 0 ? 1 : 0)],
        ["SkittishPower"] = [new("data:hasGainedBlockThisTurn", (c, _, _) => c > 0 ? 1 : 0)],
        ["HellraiserPower"] = [new("data:infiniteAutoPlaysThisTurn", (c, _, _) => c)],
        ["VoidFormPower"] = [new("data:cardsPlayedThisTurn", (c, _, _) => c)],
        ["TenderPower"] = [new("field:_cardsPlayedThisTurn", (c, _, _) => c)],
        ["YahPower"] = [new("data:triggeredThisTurn", (c, _, t) => c == t && c > 0 ? 1 : 0)],
        ["BeaconOfHopePower"] = [new("field:_hasAlreadyBeenGivenBlock", (c, _, _) => c > 0 ? 1 : 0)],
    };

    /// <summary>The engine's turn number at the state being loaded (Yah's counter holds the turn it fired in).</summary>
    private static int Turn;

    /// <summary>Power uids whose next duration tick is skipped (<c>load.skip_ticks</c>); null for an older engine.</summary>
    private static HashSet<int>? SkipTicks;

    /// <summary>Before a load's powers are written.</summary>
    internal static void Begin(JsonObject? load, int turn)
    {
        Turn = turn;
        SkipTicks = load?["skip_ticks"] is JsonArray a
            ? a.Select(x => x is JsonValue v && v.TryGetValue<long>(out long n) ? (int)n : 0).ToHashSet()
            : null;
    }

    /// <summary>
    /// The engine reuses <c>skip_next_tick</c> as a latch on these powers, inside a card play; the game has no field
    /// for it.
    /// </summary>
    private static readonly HashSet<string> SkipLatchOnly = ["MonologuePower", "SkittishPower"];

    /// <summary>Powers whose AfterApplied does nothing but give cards a keyword, run again after a load.</summary>
    private static readonly HashSet<string> KeywordOnApply = ["PhantomBladesPower"];

    /// <summary>Writes the engine power <paramref name="po"/>'s internal data (power uid <paramref name="uid"/>) into
    /// the game power <paramref name="p"/>.</summary>
    internal static void Write(PowerModel p, JsonObject po, int uid, List<string> gaps)
    {
        if (UndoMeasure.LoadNoPowerData) return;
        string cls = p.GetType().Name;
        if (SkipTicks != null && !SkipLatchOnly.Contains(cls))
        {
            bool skip = SkipTicks.Contains(uid);
            // Ritual keeps it as "just applied by an enemy" (RitualPower._wasJustAppliedByEnemy).
            if (cls == "RitualPower") { if (!Set(p, "field:_wasJustAppliedByEnemy", skip ? 1 : 0)) gaps.Add("power-data:RitualPower"); }
            else if (p.SkipNextDurationTick != skip) p.SkipNextDurationTick = skip;
        }
        // A power whose AfterApplied only gives cards a keyword (PhantomBladesPower: Retain on every Shiv, the exhausted
        // ones too). The engine keeps no such keyword on its cards, so the game's own hook writes it; the cards are
        // already loaded.
        if (KeywordOnApply.Contains(cls))
        {
            try { p.AfterApplied(null, null); }
            catch (Exception ex) { gaps.Add($"power-keywords:{cls}:{ex.GetType().Name}"); }
        }
        if (cls == "DampenPower") DampenData(p, gaps);
        if (!Rules.TryGetValue(cls, out var rules)) return;
        int counter = po["counter"] is JsonValue cv && cv.TryGetValue<long>(out long c) ? (int)c : 0;
        int amount = p.Amount;
        foreach (var r in rules)
        {
            decimal v = r.Value(counter, amount, Turn);
            if (!Set(p, r.Target, v)) gaps.Add($"power-data:{p.GetType().Name}.{r.Target}");
        }
    }

    private static bool Set(PowerModel p, string target, decimal v)
    {
        string kind = target[..target.IndexOf(':')], name = target[(target.IndexOf(':') + 1)..];
        switch (kind)
        {
            case "var":
                if (!p.DynamicVars.Keys.Contains(name)) return false;
                var dv = p.DynamicVars[name];
                if (dv.BaseValue != v) dv.BaseValue = v;
                return true;
            case "data":
            {
                var data = InternalDataField?.GetValue(p);
                var f = data?.GetType().GetField(name, Any);
                return f != null && SetField(f, data!, v);
            }
            case "field":
            {
                var f = FindField(p.GetType(), name);
                return f != null && SetField(f, p, v);
            }
        }
        return false;
    }

    /// <summary>
    /// DampenPower's internal data: the monsters that cast it (MagiKnight's DampenMove adds itself; the loader knows
    /// the Applier) and each card it downgraded with its old upgrade level, which it gives back when removed. A
    /// player card that is not upgraded while its deck card is was downgraded by it (the loader downgraded it as the
    /// engine has it); a card made upgraded in the fight and downgraded is not known.
    /// </summary>
    private static void DampenData(PowerModel p, List<string> gaps)
    {
        var data = InternalDataField?.GetValue(p);
        if (data?.GetType().GetField("casters", Any)?.GetValue(data) is HashSet<MegaCrit.Sts2.Core.Entities.Creatures.Creature> casters
            && data.GetType().GetField("downgradedCardsToOldUpgradeLevels", Any)?.GetValue(data) is Dictionary<CardModel, int> levels
            && p.Owner?.Player?.PlayerCombatState is { } pcs)
        {
            casters.Clear();
            if (p.Applier is { IsDead: false } applier) casters.Add(applier);
            else gaps.Add("power-data:DampenPower.casters");
            levels.Clear();
            foreach (var card in pcs.AllCards)
                if (CombatLoadRules.DampenedLevel(card.IsUpgraded, card.DeckVersion?.CurrentUpgradeLevel) is int old) levels[card] = old;
        }
        else gaps.Add("power-data:DampenPower");
    }

    private static FieldInfo? FindField(Type? t, string name)
    {
        for (; t != null; t = t.BaseType)
            if (t.GetField(name, Any | BindingFlags.DeclaredOnly) is { } f) return f;
        return null;
    }

    private static bool SetField(FieldInfo f, object owner, decimal v)
    {
        object value;
        var t = f.FieldType;
        if (t == typeof(bool)) value = v != 0;
        else if (t == typeof(int)) value = (int)v;
        else if (t == typeof(decimal)) value = v;
        else if (t.IsEnum) value = Enum.ToObject(t, (int)v);
        else return false;
        if (!Equals(f.GetValue(owner), value)) f.SetValue(owner, value);
        return true;
    }
}
