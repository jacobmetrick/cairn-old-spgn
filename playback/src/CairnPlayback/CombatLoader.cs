using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.FoolArrows;
using MegaCrit.Sts2.Core.Entities.Rngs;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.MonsterMoves.MonsterMoveStateMachine;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Random;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;

namespace CairnPlayback;

/// <summary>
/// Rewind prototype, stage 2 (docs/UNDO-VIA-SIMULATOR.md Â§8.8â€“8.9), off by default: writes Spire Mentor's engine
/// state for a combat decision (<c>cairn_sim_call("combat_states")</c>, one row) into the live single-player combat.
/// The game must be idle in the same fight (its player's turn, nothing executing). Existing <see cref="CardModel"/>s
/// are moved between piles by their combat card number; cards the fight made since are created and numbered as the
/// game would have numbered them. Creatures' HP, block and powers, energy, stars, gold, potions, the turn, each
/// monster's next move and move log, every RNG and the run's ID counters are set. Not written: per-card cost
/// modifiers, enchantments and afflictions, power internal data, relic counters, orbs, Fool arrows, the combat history
/// (cards played this turn), and monsters spawned since (a creature the game does not have yet).
/// Returns what it could not write; an empty list does not prove the state equal (the caller checks the checksum).
/// </summary>
internal static class CombatLoader
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private static readonly FieldInfo? DbNextId = typeof(NetCombatCardDb).GetField("_nextId", Any);
    private static readonly FieldInfo? DbIdToCard = typeof(NetCombatCardDb).GetField("_idToCard", Any);
    private static readonly FieldInfo? DbCardToId = typeof(NetCombatCardDb).GetField("_cardToId", Any);
    private static readonly PropertyInfo? TurnNumberProp = typeof(PlayerCombatState).GetProperty("TurnNumber", Any);
    private static readonly FieldInfo? StarsField = typeof(PlayerCombatState).GetField("_stars", Any);
    private static readonly PropertyInfo? BlockProp = typeof(Creature).GetProperty("Block", Any);
    private static readonly FieldInfo? PowersField = typeof(Creature).GetField("_powers", Any);
    private static readonly FieldInfo? PerformedFirstMove = typeof(MonsterMoveStateMachine).GetField("_performedFirstMove", Any);
    private static readonly PropertyInfo? GoldProp = typeof(Player).GetProperty("Gold", Any);

    private static Dictionary<string, AbstractModel>? _byKey;

    /// <summary>Upper-case letters and digits only: the engine's and the game's spellings of one name meet here.</summary>
    public static string Norm(string? s) => Regex.Replace((s ?? "").ToUpperInvariant(), "[^A-Z0-9]", "");

    private static string Key(string category, string entry) => category + ":" + Norm(entry);

    /// <summary>Canonical models by category and normalized entry; powers and potions also without their suffix.</summary>
    private static AbstractModel? Canonical(string category, string engineName)
    {
        if (_byKey == null)
        {
            _byKey = new Dictionary<string, AbstractModel>();
            foreach (var m in ModelDb.All)
            {
                string cat = m switch { CardModel => "CARD", PowerModel => "POWER", PotionModel => "POTION", MonsterModel => "MONSTER", AfflictionModel => "AFFLICTION", _ => "" };
                if (cat.Length == 0) continue;
                string entry = m.Id.Entry;
                _byKey.TryAdd(Key(cat, entry), m);
                if (cat == "POWER" && entry.EndsWith("_POWER")) _byKey.TryAdd(Key(cat, entry[..^6]), m);
                if (cat == "POTION" && entry.EndsWith("_POTION")) _byKey.TryAdd(Key(cat, entry[..^7]), m);
            }
            // Naming differences seen in stage 1 (Â§8.8).
            if (_byKey.TryGetValue(Key("POWER", "EXTRA_TURN"), out var extra)) _byKey.TryAdd(Key("POWER", "AMBERGRIS"), extra);
        }
        if (_byKey.TryGetValue(Key(category, engineName), out var hit)) return hit;
        // The engine names some cards CARD_NAME_CARD where the game has CARD_NAME (SONG_PATH_CARD, SONG_PATH).
        string suffix = "_" + category;
        return engineName.EndsWith(suffix) && _byKey.TryGetValue(Key(category, engineName[..^suffix.Length]), out hit) ? hit : null;
    }

    /// <summary>(game monster id, engine move) to the game's move state id, from stage 1's pairs (Â§8.8).</summary>
    public sealed class MoveTable
    {
        private readonly Dictionary<(string, string), string> _map = new();
        public static MoveTable Read(string? path)
        {
            var t = new MoveTable();
            if (path == null || !File.Exists(path)) return t;
            foreach (var line in File.ReadAllLines(path))
            {
                var c = line.Split('\t');
                if (c.Length >= 3) t._map[(c[0], c[1])] = c[2];
            }
            return t;
        }
        public int Count => _map.Count;
        public string? Game(string monsterId, string? engineMove) =>
            engineMove != null && _map.TryGetValue((monsterId, engineMove), out var g) ? g : null;
    }

    private static int I(JsonNode? n, int fallback = 0) => n is JsonValue v && v.TryGetValue<long>(out long x) ? (int)x : fallback;
    private static string? S(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    private static bool B(JsonNode? n) => n is JsonValue v && v.TryGetValue<bool>(out bool b) && b;

    public sealed class Result
    {
        public readonly List<string> Gaps = new();
        public double Ms;
        public List<CardModel> HandBefore = new();
    }

    /// <summary>Writes <paramref name="row"/> (<c>{s, state, load}</c>) into the live combat.</summary>
    public static Result Load(JsonObject row, Spgn.RunCounters counters, MoveTable moves)
    {
        var res = new Result();
        long t0 = Stopwatch.GetTimestamp();
        var run = RunManager.Instance.DebugOnlyGetState() ?? throw new InvalidOperationException("no run");
        var player = run.Players[0];
        var pcs = player.PlayerCombatState ?? throw new InvalidOperationException("no player combat state");
        var cs = player.Creature.CombatState as CombatState ?? throw new InvalidOperationException("no combat");
        var state = row["state"] as JsonObject ?? throw new InvalidDataException("row has no state");
        var load = row["load"] as JsonObject ?? throw new InvalidDataException("row has no load (engine older than b5c49f7a?)");
        res.HandBefore = pcs.Hand.Cards.ToList();

        LoadCards(state, load, player, cs, res.Gaps);
        LoadPlayer(state, player, pcs, cs, res.Gaps);
        LoadMonsters(state, cs, moves, res.Gaps);
        LoadRngs(load, run, player);
        RunSetup.FastForwardIdsForLoader(run, counters);
        try { pcs.RecalculateCardValues(); } catch (Exception ex) { res.Gaps.Add("recalc:" + ex.GetType().Name); }
        res.Ms = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
        return res;
    }

    private static readonly (string Engine, PileType Game)[] Piles =
    {
        ("hand", PileType.Hand), ("draw_pile", PileType.Draw), ("discard_pile", PileType.Discard),
        ("exhaust_pile", PileType.Exhaust), ("play_pile", PileType.Play),
    };

    private static void LoadCards(JsonObject state, JsonObject load, Player player, CombatState cs, List<string> gaps)
    {
        var db = NetCombatCardDb.Instance;
        var idToCard = DbIdToCard?.GetValue(db) as IDictionary;
        var cardToId = DbCardToId?.GetValue(db) as IDictionary;
        var ids = load["card_ids"] as JsonObject;
        if (idToCard == null || cardToId == null || ids == null) { gaps.Add("carddb"); return; }
        var deck = state["deck"] as JsonObject;
        var target = new Dictionary<PileType, List<CardModel>>();
        var used = new HashSet<CardModel>(ReferenceEqualityComparer.Instance);
        foreach (var (eng, type) in Piles)
        {
            var list = new List<CardModel>();
            target[type] = list;
            if (deck?[eng] is not JsonArray cards) continue;
            foreach (var node in cards)
            {
                if (node is not JsonObject c) continue;
                string id = S(c["id"]) ?? "";
                int sid = I(c["stable_idx"], -1);
                int? num = ids[sid.ToString()] is JsonNode n ? I(n) : null;
                CardModel? card = null;
                if (num is int k && db.TryGetCard((uint)k, out var have) && have != null && Norm(have.Id.Entry) == Norm(id) && !used.Contains(have))
                    card = have;
                if (card == null)
                {
                    if (Canonical("CARD", id) is not CardModel canon) { gaps.Add("card-unknown:" + id); continue; }
                    card = cs.CreateCard(canon, player);
                    if (num is int k2)
                    {
                        if (idToCard.Contains((uint)k2)) gaps.Add("card-number-taken:" + id);
                        idToCard[(uint)k2] = card;
                        cardToId[card] = (uint)k2;
                    }
                    else gaps.Add("card-no-number:" + id);
                }
                int level = c["upgrade_level"] is JsonNode ul ? I(ul) : (B(c["upgraded"]) ? 1 : 0);
                if (level > card.CurrentUpgradeLevel)
                {
                    while (card.CurrentUpgradeLevel < level) card.UpgradeInternal(silent: true);
                    card.FinalizeUpgradeInternal();
                }
                else if (level < card.CurrentUpgradeLevel) gaps.Add("card-downgrade:" + id);
                if (c["enchantment"] != null) gaps.Add("card-enchantment");
                SetAffliction(card, S(c["affliction"]), I(c["affliction_stacks"]), gaps);
                if (c["cost_mods"] != null) gaps.Add("card-cost-mods");
                used.Add(card);
                list.Add(card);
            }
        }
        foreach (var (_, type) in Piles)
        {
            var pile = CardPile.Get(type, player);
            if (pile == null) continue;
            foreach (var card in pile.Cards.ToList()) pile.RemoveInternal(card, silent: true);
        }
        foreach (var (_, type) in Piles)
        {
            var pile = CardPile.Get(type, player);
            if (pile == null) continue;
            foreach (var card in target[type]) pile.AddInternal(card, -1, silent: true);
        }
        if (load["next_card_id"] is JsonNode next) DbNextId?.SetValue(db, (uint)I(next));
    }

    private static void SetAffliction(CardModel card, string? name, int amount, List<string> gaps)
    {
        if (name == null)
        {
            if (card.Affliction != null) card.ClearAfflictionInternal();
            return;
        }
        if (Canonical("AFFLICTION", name) is not AfflictionModel canon) { gaps.Add("affliction-unknown:" + name); return; }
        if (card.Affliction?.Id == canon.Id)
        {
            if (card.Affliction.Amount != amount) card.Affliction.Amount = amount;
            return;
        }
        if (card.Affliction != null) card.ClearAfflictionInternal();
        card.AfflictInternal(canon.ToMutable(), amount);
    }

    private static void LoadPlayer(JsonObject state, Player player, PlayerCombatState pcs, CombatState cs, List<string> gaps)
    {
        if (state["player"] is not JsonObject p) { gaps.Add("player"); return; }
        var cr = player.Creature;
        SetHpBlock(cr, I(p["hp"]), I(p["max_hp"]), I(p["block"]));
        SetPowers(cr, p["powers"] as JsonArray, gaps);
        pcs.Energy = I(p["energy"]);
        StarsField?.SetValue(pcs, I(p["stars"]));
        if (GoldProp?.GetSetMethod(true) != null) GoldProp.SetValue(player, I(p["gold"]));
        int round = I(state["round"], 1);
        cs.RoundNumber = round;
        TurnNumberProp?.SetValue(pcs, round);
        // Potions: drop the ones the engine no longer has; add the ones it gained.
        var want = (p["potions"] as JsonArray)?.Select(x => Norm(S(x))).ToList() ?? new List<string>();
        var left = new List<string>(want);
        foreach (var potion in player.Potions.ToList())
        {
            string key = Norm(potion.Id.Entry);
            int i = left.FindIndex(w => w == key || w + "POTION" == key);
            if (i >= 0) left.RemoveAt(i);
            else player.DiscardPotionInternal(potion, silent: true);
        }
        foreach (string missing in left)
        {
            if (Canonical("POTION", missing) is PotionModel canon) player.AddPotionInternal(canon.ToMutable(), -1, silent: true);
            else gaps.Add("potion-unknown:" + missing);
        }
        if (p["fool"] is JsonObject fool) LoadArrows(fool, pcs, gaps);
        LoadRelics(p["relics"] as JsonArray, player, gaps);
    }

    private static readonly FieldInfo? ArrowsField = typeof(PlayerCombatState).GetField("_arrows", Any);

    /// <summary>The Fool's arrow slots: engine status 1 Retrieved, 2 Away, 3 Destroyed (no slot in the game).</summary>
    private static void LoadArrows(JsonObject fool, PlayerCombatState pcs, List<string> gaps)
    {
        if (ArrowsField?.GetValue(pcs) is not List<ArrowSlot> slots || fool["arrows"] is not JsonArray arrows) { gaps.Add("arrows"); return; }
        var want = arrows.OfType<JsonArray>().Select(a => I(a[0])).Where(st => st != 3).ToList();
        while (slots.Count > want.Count) slots.RemoveAt(slots.Count - 1);
        while (slots.Count < want.Count) pcs.GainArrow();
        for (int i = 0; i < want.Count; i++)
        {
            var st = want[i] == 2 ? ArrowStatus.Away : ArrowStatus.Retrieved;
            if (slots[i].Status != st) slots[i].Status = st;
        }
        if (fool["impaled"] is JsonArray imp && imp.Count > 0) gaps.Add("fool-impaled");
    }

    /// <summary>
    /// Relic counters: the engine's <c>counter</c> into the relic's one int saved property, for relics that have
    /// exactly one (Nunchaku's AttacksPlayed). Inferred mapping, checked only by the checksum.
    /// </summary>
    private static void LoadRelics(JsonArray? relics, Player player, List<string> gaps)
    {
        var byKey = new Dictionary<string, int>();
        foreach (var r in relics?.OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>())
            byKey[Norm(S(r["id"]))] = I(r["counter"]);
        foreach (var relic in player.Relics)
        {
            var props = relic.GetType().GetProperties(Any)
                .Where(pi => pi.PropertyType == typeof(int) && pi.GetCustomAttributes(true).Any(a => a.GetType().Name == "SavedPropertyAttribute"))
                .ToList();
            if (props.Count != 1) continue;
            if (!byKey.TryGetValue(Norm(relic.Id.Entry), out int counter)) continue;
            var pi = props[0];
            if (pi.GetSetMethod(true) == null) { gaps.Add("relic-readonly:" + relic.Id.Entry); continue; }
            try { if ((int)pi.GetValue(relic)! != counter) pi.SetValue(relic, counter); }
            catch (Exception) { gaps.Add("relic:" + relic.Id.Entry); }
        }
    }

    private static void SetHpBlock(Creature cr, int hp, int maxHp, int block)
    {
        if (cr.MaxHp != maxHp) cr.SetMaxHpInternal(maxHp);
        if (cr.CurrentHp != hp) cr.SetCurrentHpInternal(hp);
        if (cr.Block != block) BlockProp?.SetValue(cr, block);
    }

    private static void SetPowers(Creature cr, JsonArray? powers, List<string> gaps)
    {
        var want = new List<(PowerModel Canon, int Amount)>();
        foreach (var node in powers ?? new JsonArray())
        {
            if (node is not JsonObject po) continue;
            string name = S(po["name"]) ?? S(po["id"]) ?? "";
            if (Canonical("POWER", name) is PowerModel canon) want.Add((canon, I(po["amount"])));
            else gaps.Add("power-unknown:" + name);
        }
        var have = cr.Powers.ToList();
        var order = new List<PowerModel>();
        var kept = new HashSet<PowerModel>(ReferenceEqualityComparer.Instance);
        foreach (var (canon, amount) in want)
        {
            var match = have.FirstOrDefault(h => h.Id == canon.Id && !kept.Contains(h));
            if (match != null)
            {
                kept.Add(match);
                if (match.Amount != amount) match.SetAmount(amount, silent: true);
                order.Add(match);
            }
            else if (amount != 0)
            {
                var p = canon.ToMutable();
                p.ApplyInternal(cr, amount, silent: true);
                order.Add(p);
            }
            else gaps.Add("power-zero:" + canon.Id.Entry);
        }
        foreach (var h in have.Where(h => !kept.Contains(h))) h.RemoveInternal();
        // The checksum lists powers in the creature's order. The game appends a new power, and the engine's order
        // differs from the game's (stage 2): kept powers stay where they were, new ones follow.
    }

    private static void LoadMonsters(JsonObject state, CombatState cs, MoveTable moves, List<string> gaps)
    {
        var enc = (state["encounter"] as JsonArray)?.OfType<JsonObject>().ToList() ?? new List<JsonObject>();
        var game = cs.Enemies.ToList();
        // Pair each game monster with the engine's next one of the same kind, in order.
        int e = 0;
        foreach (var cr in game)
        {
            string mid = Norm(cr.Monster?.Id.Entry);
            while (e < enc.Count && Norm(S(enc[e]["kind"])) != mid) e++;
            if (e >= enc.Count) { gaps.Add("monster-unpaired:" + cr.Monster?.Id.Entry); continue; }
            var m = enc[e++];
            if (B(m["removed_after_death"]))
            {
                cs.RemoveCreature(cr);
                continue;
            }
            SetHpBlock(cr, I(m["hp"]), I(m["max_hp"]), I(m["block"]));
            SetPowers(cr, m["powers"] as JsonArray, gaps);
            SetMove(cr, m, moves, gaps);
        }
        int alive = enc.Count(m => !B(m["removed_after_death"]));
        if (alive != cs.Enemies.Count) gaps.Add("monster-count");
    }

    private static void SetMove(Creature cr, JsonObject m, MoveTable moves, List<string> gaps)
    {
        var monster = cr.Monster;
        var sm = monster?.MoveStateMachine;
        if (monster == null || sm == null) { gaps.Add("move-no-machine"); return; }
        string mid = monster.Id.ToString();
        MonsterState? Find(string? engineMove)
        {
            if (engineMove == null) return null;
            string? g = moves.Game(mid, engineMove);
            if (g != null && sm.States.TryGetValue(g, out var st)) return st;
            if (sm.States.TryGetValue(engineMove, out st)) return st;
            if (sm.States.TryGetValue(engineMove + "_MOVE", out st)) return st;
            string n = Norm(engineMove);
            return sm.States.Values.FirstOrDefault(s => Norm(s.Id) == n || Norm(s.Id) == n + "MOVE");
        }
        string? want = S(m["move_state"]);
        if (Find(want) is MoveState ms)
        {
            if (monster.NextMove?.Id != ms.Id) monster.SetMoveImmediate(ms, forceTransition: true);
        }
        else if (monster.NextMove?.Id != moves.Game(mid, want)) gaps.Add("move-unknown:" + monster.Id.Entry + "/" + want);
        if (m["ai"] is JsonObject ai)
        {
            if (ai["log"] is JsonArray log)
            {
                var states = log.Select(x => Find(S(x))).ToList();
                if (states.All(s => s != null))
                {
                    sm.StateLog.Clear();
                    sm.StateLog.AddRange(states!);
                }
                else gaps.Add("move-log");
            }
            PerformedFirstMove?.SetValue(sm, B(ai["performed_first_move"]));
        }
    }

    private static void LoadRngs(JsonObject load, IRunState run, Player player)
    {
        static SerializableRng R(JsonObject o) => new()
        {
            counter = I(o["counter"]),
            state0 = o["s0"]!.GetValue<ulong>(), state1 = o["s1"]!.GetValue<ulong>(),
            state2 = o["s2"]!.GetValue<ulong>(), state3 = o["s3"]!.GetValue<ulong>(),
        };
        if (load["rngs"] is JsonObject rngs)
        {
            var set = run.Rng;
            var save = set.ToSerializable();
            foreach (var (name, node) in rngs)
                if (node is JsonObject o && Enum.TryParse<RunRngType>(name, out var t) && save.Rngs.ContainsKey(t)) save.Rngs[t] = R(o);
            set.LoadFromSerializable(save);
        }
        if (load["player_rngs"] is JsonObject prngs)
        {
            var save = player.PlayerRng.ToSerializable();
            foreach (var (name, node) in prngs)
                if (node is JsonObject o && Enum.TryParse<PlayerRngType>(name, out var t) && save.Rngs.ContainsKey(t)) save.Rngs[t] = R(o);
            player.PlayerRng.LoadFromSerializable(save);
        }
    }

    /// <summary>
    /// Brings the combat screen in line with the model after <see cref="Load"/>: hand card nodes and pile counters.
    /// HP, block, energy and powers use the model's own change events; intents refresh in SetMoveImmediate.
    /// Returns what failed.
    /// </summary>
    public static List<string> RefreshScreen(Result loaded)
    {
        var fails = new List<string>();
        var player = RunManager.Instance.DebugOnlyGetState()?.Players[0];
        var pcs = player?.PlayerCombatState;
        if (player == null || pcs == null) { fails.Add("no combat"); return fails; }
        var room = NCombatRoom.Instance;
        var hand = NPlayerHand.Instance;
        if (room == null || hand == null) { fails.Add("no combat room node"); return fails; }
        var now = pcs.Hand.Cards.ToList();
        foreach (var card in loaded.HandBefore.Where(c => !now.Contains(c)))
        {
            try
            {
                var node = hand.GetCard(card);
                hand.Remove(card);
                node?.QueueFree();
            }
            catch (Exception ex) { fails.Add("hand-remove:" + ex.GetType().Name); }
        }
        for (int i = 0; i < now.Count; i++)
        {
            var card = now[i];
            if (hand.GetCard(card) != null) continue;
            try
            {
                var node = NCard.Create(card);
                if (node == null) { fails.Add("hand-add:null"); continue; }
                room.Ui.AddChild(node);
                node.UpdateVisuals(PileType.Hand, CardPreviewMode.Normal);
                hand.Add(node, i);
            }
            catch (Exception ex) { fails.Add("hand-add:" + ex.GetType().Name); }
        }
        try { hand.ForceRefreshCardIndices(); } catch (Exception ex) { fails.Add("hand-indices:" + ex.GetType().Name); }
        foreach (var (_, type) in Piles)
        {
            try { CardPile.Get(type, player)?.InvokeContentsChanged(); } catch (Exception ex) { fails.Add("pile-" + type + ":" + ex.GetType().Name); }
        }
        return fails;
    }
}
