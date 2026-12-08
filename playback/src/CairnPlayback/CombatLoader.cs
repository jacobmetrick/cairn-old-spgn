using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
#if STS2_0113_OR_LATER // v0.111 has no Fool
using MegaCrit.Sts2.Core.Entities.FoolArrows;
#endif
using MegaCrit.Sts2.Core.Entities.Orbs;
using MegaCrit.Sts2.Core.Entities.Rngs;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Hooks;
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
/// Rewind prototype, stage 2 (docs/UNDO-VIA-SIMULATOR.md §8.8–8.9), off by default: writes Spire Mentor's engine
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
    private static readonly FieldInfo? PileShownCount = typeof(NCombatCardPile).GetField("_currentCount", Any);
    private static readonly FieldInfo? PileCountLabel = typeof(NCombatCardPile).GetField("_countLabel", Any);
    private static readonly MethodInfo? EndTurnUnended = typeof(NEndTurnButton).GetMethod("AfterPlayerUnendedTurn", Any);
    private static readonly FieldInfo? PerformedFirstMove = typeof(MonsterMoveStateMachine).GetField("_performedFirstMove", Any);
    private static readonly PropertyInfo? GoldProp = typeof(Player).GetProperty("Gold", Any);

    private static Dictionary<string, AbstractModel>? _byKey;
    [ThreadStatic] private static JsonObject? PowerUids;
    [ThreadStatic] private static JsonObject? LoadInfo;
    [ThreadStatic] private static Creature? PlayerCreature;
    /// <summary>The engine's power uids at the decision the game is at now (<c>liveRow</c>), if given.</summary>
    [ThreadStatic] private static JsonObject? LivePowerUids;
    /// <summary>The loaded powers with their engine uids, for their appliers once the monsters are loaded.</summary>
    private static readonly List<(PowerModel Power, int Uid)> PendingAppliers = new();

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
                string cat = m switch { CardModel => "CARD", PowerModel => "POWER", PotionModel => "POTION", MonsterModel => "MONSTER", AfflictionModel => "AFFLICTION", EnchantmentModel => "ENCHANTMENT", OrbModel => "ORB", _ => "" };
                if (cat.Length == 0) continue;
                string entry = m.Id.Entry;
                _byKey.TryAdd(Key(cat, entry), m);
                if (cat == "POWER" && entry.EndsWith("_POWER")) _byKey.TryAdd(Key(cat, entry[..^6]), m);
                if (cat == "POTION" && entry.EndsWith("_POTION")) _byKey.TryAdd(Key(cat, entry[..^7]), m);
                if (cat == "ORB" && entry.EndsWith("_ORB")) _byKey.TryAdd(Key(cat, entry[..^4]), m);
            }
            // Naming differences seen in stage 1 (§8.8).
            if (_byKey.TryGetValue(Key("POWER", "EXTRA_TURN"), out var extra)) _byKey.TryAdd(Key("POWER", "AMBERGRIS"), extra);
        }
        if (_byKey.TryGetValue(Key(category, engineName), out var hit)) return hit;
        // The engine names some cards CARD_NAME_CARD where the game has CARD_NAME (SONG_PATH_CARD, SONG_PATH).
        string suffix = "_" + category;
        return engineName.EndsWith(suffix) && _byKey.TryGetValue(Key(category, engineName[..^suffix.Length]), out hit) ? hit : null;
    }

    /// <summary>(game monster id, engine move) to the game's move state id, from stage 1's pairs (§8.8).</summary>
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

        /// <summary>
        /// The engine-to-game move table: Playback's working folder's <c>undo-load-moves.tsv</c> when there is one (a
        /// measurement's own), else the one the mod ships (<c>engine-moves.tsv</c> next to CairnPlayback.dll). Without
        /// it the moves whose names differ (EXOSKELETON's MANDIBLE is MANDIBLES_MOVE) are unknown after a load and the
        /// monster's turn never runs (a sweep without the working-folder copy hung in all three Exoskeleton rooms).
        /// </summary>
        public static MoveTable Default()
        {
            string work = Path.Combine(TapeBrowser.WorkDir, "undo-load-moves.tsv");
            if (File.Exists(work)) return Read(work);
            string? dir = Path.GetDirectoryName(typeof(MoveTable).Assembly.Location);
            return Read(dir == null ? null : Path.Combine(dir, "engine-moves.tsv"));
        }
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
        /// <summary>History entries written from the engine (forward loads).</summary>
        public int HistoryRows;
        public List<CardModel> HandBefore = new();
        /// <summary>Monsters the loader created (spawned after the live decision); the screen gets their nodes.</summary>
        public readonly List<Creature> Spawned = new();
        /// <summary>Monsters the loader took out (not in the engine's encounter at the target).</summary>
        public readonly List<Creature> Removed = new();
    }

    /// <summary>Writes <paramref name="row"/> (<c>{s, state, load}</c>) into the live combat.</summary>
    public static Result Load(JsonObject row, Spgn.RunCounters countersFrom, Spgn.RunCounters countersTo, MoveTable moves,
        IReadOnlyList<uint>? choiceIdsAtTarget = null, JsonObject? liveRow = null, Logged? logged = null)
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
        PowerUids = load["power_uids"] as JsonObject;
        LoadInfo = load;
        LivePowerUids = liveRow?["load"]?["power_uids"] as JsonObject;

        PendingFits.Clear();
        PendingEntered.Clear();
        PendingAppliers.Clear();
        LoadCards(state, load, player, cs, res.Gaps);
        LoadPlayer(state, player, pcs, cs, res.Gaps);
        PlayerCreature = player.Creature;
        LoadMonsters(state, cs, moves, res);
        SetAppliers(load, res.Gaps);
        CombatLoadRoomState.Write(load, state, player, cs, MonstersByUid, Canonical, res.Gaps);
        LoadImpaled(load, state, pcs, res);
        LoadRngs(load, run, player);
        if (logged != null) SetLogged(logged, res.Gaps);
        else AdvanceIds(countersFrom, countersTo, choiceIdsAtTarget, res.Gaps);
        // A rewind to a passed decision cut the game's own history back (above); a forward load writes the engine's.
        if (logged == null && !UndoMeasure.LoadNoHistory)
            res.HistoryRows = CombatLoadHistory.Write(load, player, cs, Canonical, MonstersByUid, moves, res.Gaps);
        foreach (var card in PendingEntered) CardEntered(cs, card, res.Gaps);
        PendingEntered.Clear();
        foreach (var (card, c) in PendingFits)
        {
            // After the powers: a keyword a power gives while it lasts (HexPower's Ethereal on Hexed cards) is
            // already there, and is not made the card's own.
            SetKeywords(card, c["flags"] as JsonArray, res.Gaps);
            FitCost(card, c, res.Gaps);
        }
        PendingFits.Clear();
        try { pcs.RecalculateCardValues(); } catch (Exception ex) { res.Gaps.Add("recalc:" + ex.GetType().Name); }
        res.Ms = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
        return res;
    }

    /// <summary>
    /// What a rewind logs as the run passes each combat decision: the length of the fight's history (it only grows
    /// within a fight, so the history at an earlier decision is a prefix of the live one) and the run's ID counters.
    /// </summary>
    public sealed record Logged(int HistoryCount, List<uint> ChoiceIds, List<int> RewardIds, uint? ActionId, uint? HookId);

    private static readonly FieldInfo? HistoryEntriesField =
        typeof(MegaCrit.Sts2.Core.Combat.History.CombatHistory).GetField("_entries", Any);
    private static readonly FieldInfo? HistoryChangedField =
        typeof(MegaCrit.Sts2.Core.Combat.History.CombatHistory).GetField("Changed", Any);

    public static Logged Snapshot()
    {
        var rm = RunManager.Instance;
        int history = (HistoryEntriesField?.GetValue(CombatManager.Instance.History) as IList)?.Count ?? -1;
        return new Logged(history, rm.PlayerChoiceSynchronizer.ChoiceIds.ToList(), rm.RewardsSetSynchronizer.GetNextRewardIds().ToList(),
            NextActionIdField?.GetValue(rm.ActionQueueSet) as uint?, NextHookIdField?.GetValue(rm.ActionQueueSynchronizer) as uint?);
    }

    /// <summary>A rewind to a decision the run passed: the history cut back to its length there, the counters as logged.</summary>
    private static void SetLogged(Logged l, List<string> gaps)
    {
        var rm = RunManager.Instance;
        var history = CombatManager.Instance.History;
        if (HistoryEntriesField?.GetValue(history) is IList entries && l.HistoryCount >= 0 && l.HistoryCount <= entries.Count)
        {
            while (entries.Count > l.HistoryCount) entries.RemoveAt(entries.Count - 1);
            (HistoryChangedField?.GetValue(history) as Action)?.Invoke();
        }
        else gaps.Add("history");
        rm.PlayerChoiceSynchronizer.FastForwardChoiceIds(l.ChoiceIds.ToList());
        rm.RewardsSetSynchronizer.FastForwardRewardIds(l.RewardIds.ToList());
        if (l.ActionId is uint a) rm.ActionQueueSet.FastForwardNextActionId(a); else gaps.Add("action-id");
        if (l.HookId is uint h) rm.ActionQueueSynchronizer.FastForwardHookId(h); else gaps.Add("hook-id");
    }

    private static readonly Dictionary<int, Creature> MonstersByUid = new();
    private static readonly FieldInfo? EnemiesField = typeof(CombatState).GetField("_enemies", Any);

    private static readonly FieldInfo? NextActionIdField =
        typeof(MegaCrit.Sts2.Core.GameActions.Multiplayer.ActionQueueSet).GetField("_nextId", Any);
    private static readonly FieldInfo? NextHookIdField =
        typeof(MegaCrit.Sts2.Core.GameActions.Multiplayer.ActionQueueSynchronizer).GetField("_nextHookId", Any);

    /// <summary>
    /// The run's ID counters (choice, reward set, action, hook) moved on by what the tape counts between the live
    /// decision and the target. <see cref="Spgn.RunCounters.Before"/> counts from the tape's last resume, while a
    /// replay that went through a resume counts from the run's start, so only the difference is used.
    /// Choice IDs logged when the game was last at the target (<paramref name="choiceIdsAtTarget"/>, a rewind to a
    /// decision the run has passed) are set as they were: the tape can't tell which card play reserved a choice the
    /// game settled by itself (§8.9), so the difference can be one short inside such a fight.
    /// </summary>
    private static void AdvanceIds(Spgn.RunCounters from, Spgn.RunCounters to, IReadOnlyList<uint>? choiceIdsAtTarget,
        List<string> gaps)
    {
        var rm = RunManager.Instance;
        long dChoice = (long)(to.NextChoiceIds.Values.DefaultIfEmpty(0u).Max()) - from.NextChoiceIds.Values.DefaultIfEmpty(0u).Max();
        long dReward = (long)to.NextRewardIds.Values.Sum() - from.NextRewardIds.Values.Sum();
        long dAction = (long)to.NextActionId - from.NextActionId;
        long dHook = (long)to.NextHookId - from.NextHookId;
        if (dChoice < 0 || dReward < 0 || dAction < 0 || dHook < 0) { gaps.Add("ids-resume-between"); return; }
        if (choiceIdsAtTarget is { Count: > 0 })
            rm.PlayerChoiceSynchronizer.FastForwardChoiceIds(choiceIdsAtTarget.ToList());
        // The engine's count (cairn-sim: the tape's last choice ID, then the IDs the game reserves for choices it
        // settles by itself, which the tape doesn't record). Single player only.
        else if (!UndoMeasure.LoadNoEngineChoiceIds && LoadInfo?["next_choice_id"] is JsonValue nc && nc.TryGetValue<long>(out long next)
            && rm.PlayerChoiceSynchronizer.ChoiceIds.Count() <= 1)
            rm.PlayerChoiceSynchronizer.FastForwardChoiceIds(new List<uint> { (uint)next });
        else if (dChoice > 0)
        {
            var ids = rm.PlayerChoiceSynchronizer.ChoiceIds.ToList();
            if (ids.Count == 0) ids.Add(0);
            ids[0] = (uint)(ids[0] + dChoice);
            rm.PlayerChoiceSynchronizer.FastForwardChoiceIds(ids);
        }
        if (dReward > 0)
        {
            var ids = rm.RewardsSetSynchronizer.GetNextRewardIds().ToList();
            if (ids.Count == 0) ids.Add(0);
            ids[0] = (int)(ids[0] + dReward);
            rm.RewardsSetSynchronizer.FastForwardRewardIds(ids);
        }
        if (dAction > 0 && NextActionIdField?.GetValue(rm.ActionQueueSet) is uint a) rm.ActionQueueSet.FastForwardNextActionId((uint)(a + dAction));
        if (dHook > 0 && NextHookIdField?.GetValue(rm.ActionQueueSynchronizer) is uint h) rm.ActionQueueSynchronizer.FastForwardHookId((uint)(h + dHook));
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
                if (Canonical("CARD", id) is not CardModel canon) { gaps.Add("card-unknown:" + id); continue; }
                if (num is int k && db.TryGetCard((uint)k, out var have) && have != null && have.Id == canon.Id && !used.Contains(have))
                    card = have;
                if (card == null)
                {
                    card = cs.CreateCard(canon, player);
                    PendingEntered.Add(card);
                    if (num is int k2)
                    {
                        if (idToCard.Contains((uint)k2)) gaps.Add("card-number-taken:" + id);
                        idToCard[(uint)k2] = card;
                        cardToId[card] = (uint)k2;
                    }
                    else gaps.Add("card-no-number:" + id);
                    // generated_in_combat 2: a clone (the engine's GENERATED_AS_CLONE, C# IsClone); 1: generated fresh.
                    if (c["combat_vars"]?["generated_in_combat"] is JsonNode g && I(g) == 2) CloneFloor(card, player, gaps);
                }
                int level = c["upgrade_level"] is JsonNode ul ? I(ul) : (B(c["upgraded"]) ? 1 : 0);
                if (level > card.CurrentUpgradeLevel)
                {
                    while (card.CurrentUpgradeLevel < level) GameBuild.UpgradeSilently(card);
                    card.FinalizeUpgradeInternal();
                }
                else if (level < card.CurrentUpgradeLevel)
                {
                    // Downgraded in the fight (DampenPower: CardCmd.Downgrade -> DowngradeInternal, to level 0).
                    card.DowngradeInternal();
                    while (card.CurrentUpgradeLevel < level) GameBuild.UpgradeSilently(card);
                    if (level > 0) card.FinalizeUpgradeInternal();
                }
                SetEnchantment(card, S(c["enchantment"]), I(c["enchantment_amount"]), gaps);
                SetAffliction(card, S(c["affliction"]), I(c["affliction_stacks"]), gaps);
                SetCostMods(card, c["cost_mods"] as JsonObject, gaps);
                SetSavedProps(card, load["card_props"]?[sid.ToString()] as JsonObject, gaps);
                PendingFits.Add((card, c));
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

    /// <summary>
    /// A card's saved properties as the engine's save writes them (<c>load.card_props</c>, by stable_idx; the
    /// <c>ints</c> of a <c>SerializableCard.Props</c>: Genetic Algorithm's CurrentBlock and IncreasedBlock, The
    /// Scythe's damage...), set by name on the combat card and on its deck card, which a play grows alike
    /// (GeneticAlgorithm.OnPlay buffs its DeckVersion too).
    /// </summary>
    private static void SetSavedProps(CardModel card, JsonObject? props, List<string> gaps)
    {
        if (props?["ints"] is not JsonArray ints) return;
        foreach (var target in new[] { card, card.DeckVersion })
        {
            if (target == null) continue;
            foreach (var node in ints)
            {
                string? name = S(node?["name"]);
                if (name == null) continue;
                var prop = target.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (prop?.SetMethod == null || prop.PropertyType != typeof(int)) { gaps.Add($"card-prop:{card.Id.Entry}.{name}"); continue; }
                int v = I(node?["value"]);
                if ((int)prop.GetValue(target)! != v) prop.SetValue(target, v);
            }
        }
    }

    /// <summary>
    /// A card made in the fight that the loader creates again. The game's copies (CardModel.CreateClone: Anger, Dual
    /// Wield, Heirloom Hammer, Adaptive Strike, Undeath) keep their source's floor added to deck. The engine marks a
    /// clone but doesn't say which card it came from, so the floor is taken from the deck's cards with that id when
    /// they all agree (a gap when they don't). Cards generated fresh keep no floor, as the game's (a generated Punch of
    /// Joy took the deck's one's floor when every generated card was treated as a copy: 0VSKKWZQY9D2 f46).
    /// </summary>
    private static void CloneFloor(CardModel card, Player player, List<string> gaps)
    {
        var floors = player.Deck.Cards.Where(d => d.Id == card.Id).Select(d => d.FloorAddedToDeck).Distinct().ToList();
        if (floors.Count == 1) { if (card.FloorAddedToDeck != floors[0]) card.FloorAddedToDeck = floors[0]; }
        else if (floors.Count > 1) gaps.Add("card-clone-floor-ambiguous:" + card.Id.Entry);
    }

    private static readonly FieldInfo? LocalCostMods =typeof(CardEnergyCost).GetField("_localModifiers", Any);

    /// <summary>
    /// The card's own cost modifiers (engine <c>cost_mods</c>: [amount, flags], flags 1 absolute, 2 reduce-only,
    /// 4 end of turn, 8 when played), replayed through the game's setters in order on a cleared list.
    /// </summary>
    private static void SetCostMods(CardModel card, JsonObject? mods, List<string> gaps)
    {
        var cost = card.EnergyCost;
        var list = LocalCostMods?.GetValue(cost) as IList;
        if (list == null) { if (mods != null) gaps.Add("cost-mods"); return; }
        if (mods == null && list.Count == 0) return;
        list.Clear();
        foreach (var m in (mods?["mods"] as JsonArray)?.OfType<JsonArray>() ?? Enumerable.Empty<JsonArray>())
        {
            int amount = I(m[0]), flags = I(m[1]);
            bool abs = (flags & 1) != 0, reduce = (flags & 2) != 0, turn = (flags & 4) != 0, played = (flags & 8) != 0;
            if (abs)
            {
                if (turn && played) cost.SetThisTurnOrUntilPlayed(amount, reduce);
                else if (turn) cost.SetThisTurn(amount, reduce);
                else if (played) cost.SetUntilPlayed(amount, reduce);
                else cost.SetThisCombat(amount, reduce);
            }
            else
            {
                if (turn && played) cost.AddThisTurnOrUntilPlayed(amount, reduce);
                else if (turn) cost.AddThisTurn(amount, reduce);
                else if (played) cost.AddUntilPlayed(amount, reduce);
                else cost.AddThisCombat(amount, reduce);
            }
        }
    }

    /// <summary>
    /// The engine keeps some cost changes as riders outside <c>cost_mods</c> (a generated card made free this turn).
    /// When the game's cost (with every modifier) still differs from the engine's effective <c>cost_override</c>,
    /// set it for this turn or until played. Inferred: the expiry may not be the game's.
    /// </summary>
    /// <summary>Cost fits wait until the history is written: a card's cost can read it (Coda's melodies).</summary>
    [ThreadStatic] private static List<(CardModel Card, JsonObject C)>? _pendingFits;
    private static List<(CardModel Card, JsonObject C)> PendingFits => _pendingFits ??= new();

    /// <summary>Cards the loader created (the fight made them after the live state), for <see cref="CardEntered"/>.</summary>
    [ThreadStatic] private static List<CardModel>? _pendingEntered;
    private static List<CardModel> PendingEntered => _pendingEntered ??= new();

    /// <summary>
    /// The game runs <c>Hook.AfterCardEnteredCombat</c> on a card generated into a combat pile (<c>CardPileCmd.Add</c>,
    /// <c>CardCmd.Transform</c>); the loader's own <c>CreateCard</c> doesn't, so it runs it once the powers, relics and
    /// history are written. v0.111.0's <c>PhantomBladesPower</c> gives a Shiv Retain there (§8.26), and Ghost Seed
    /// Ethereal on every build. The cost a listener changes (Stomp, Midnight, Pinpoint) is then fitted to the engine's.
    /// Every listener in the game returns a finished task; one that doesn't (a mod's) is left running and noted.
    /// </summary>
    private static void CardEntered(CombatState cs, CardModel card, List<string> gaps)
    {
        try
        {
            var t = Hook.AfterCardEnteredCombat(cs, card);
            if (!t.IsCompleted) gaps.Add("card-entered-pending");
            else if (t.IsFaulted) gaps.Add("card-entered:" + t.Exception?.InnerException?.GetType().Name);
        }
        catch (Exception ex) { gaps.Add("card-entered:" + ex.GetType().Name); }
    }

    private static void FitCost(CardModel card, JsonObject c, List<string> gaps)
    {
        if (c["cost_override"] is not JsonNode o || card.EnergyCost.CostsX) return;
        // An unplayable card (Ascender's Bane): the engine's base cost is -1 and its cost_override 0; the game's cost
        // stays -1 whatever is set, so there is nothing to fit.
        if (c["base_cost"] is JsonNode bc && I(bc) < 0) return;
        int want = I(o);
        if (want < 0) return;
        int have = card.EnergyCost.GetWithModifiers(CostModifiers.All);
        if (have == want) return;
        card.EnergyCost.SetThisTurnOrUntilPlayed(want);
        gaps.Add(card.EnergyCost.GetWithModifiers(CostModifiers.All) == want ? "cost-fit" : "cost-fit-failed");
    }

    private static void SetEnchantment(CardModel card, string? name, int amount, List<string> gaps)
    {
        if (name == null)
        {
            if (card.Enchantment != null) card.ClearEnchantmentInternal();
            return;
        }
        if (Canonical("ENCHANTMENT", name) is not EnchantmentModel canon) { gaps.Add("enchantment-unknown:" + name); return; }
        if (card.Enchantment?.Id == canon.Id && card.Enchantment.Amount == amount) return;
        if (card.Enchantment != null) card.ClearEnchantmentInternal();
        card.EnchantInternal(canon.ToMutable(), amount);
    }

    /// <summary>Ethereal granted to a card (engine flag on hand cards only); other keywords are not written.</summary>
    private static void SetKeywords(CardModel card, JsonArray? flags, List<string> gaps)
    {
        if (flags == null) return;
        bool ethereal = flags.Any(f => S(f) == "ethereal");
        if (ethereal && !card.Keywords.Contains(CardKeyword.Ethereal)) card.AddKeyword(CardKeyword.Ethereal);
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
        CombatLoadPowerData.Begin(LoadInfo, I(state["round"], 1) + I(LoadInfo?["extra_turns"]));
        SetPowers(cr, p["powers"] as JsonArray, PowerUids?["player"] as JsonArray, LivePowerUids?["player"] as JsonArray, gaps);
        pcs.Energy = I(p["energy"]);
        StarsField?.SetValue(pcs, I(p["stars"]));
        if (GoldProp?.GetSetMethod(true) != null) GoldProp.SetValue(player, I(p["gold"]));
        int round = I(state["round"], 1);
        cs.RoundNumber = round;
        // The game counts an extra turn (one the player takes again before the enemies) as a turn; the engine's round
        // doesn't, and exports how many it gave (<c>extra_turns</c>).
        TurnNumberProp?.SetValue(pcs, round + I(LoadInfo?["extra_turns"]));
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
        // Orb slots first (a capacity below the orbs written would drop them): Capacitor and others add slots.
        if (p["orb_slots"] is JsonValue os && os.TryGetValue<long>(out long slots) && pcs.OrbQueue.Capacity != (int)slots)
        {
            gaps.Add("orb-slots");
            if (slots > pcs.OrbQueue.Capacity) pcs.OrbQueue.AddCapacity((int)slots - pcs.OrbQueue.Capacity);
            else pcs.OrbQueue.RemoveCapacity(pcs.OrbQueue.Capacity - (int)slots);
        }
        LoadOrbs(p["orbs"] as JsonArray, pcs, gaps);
        CombatLoadOrbNodes.Sync(player, gaps);
        LoadRelics(p["relics"] as JsonArray, player, gaps);
    }

    private static readonly FieldInfo? OrbsField = typeof(OrbQueue).GetField("_orbs", Any);

    /// <summary>Orbs by type, in order (engine <c>type</c>: Plasma, Lightning, ...). Glass orb state is not written.</summary>
    private static void LoadOrbs(JsonArray? orbs, PlayerCombatState pcs, List<string> gaps)
    {
        var q = pcs.OrbQueue;
        if (OrbsField?.GetValue(q) is not IList list) { if (orbs?.Count > 0) gaps.Add("orbs"); return; }
        var rows = orbs?.OfType<JsonObject>().ToList() ?? new List<JsonObject>();
        var want = rows.Select(o => S(o["type"]) ?? "").ToList();
        var have = q.Orbs.ToList();
        if (have.Select(o => Norm(o.Id.Entry)).SequenceEqual(want.Select(w => Norm(w) + "ORB"))) { SetOrbValues(have, rows, gaps); return; }
        var pool = new List<OrbModel>(have);
        var next = new List<OrbModel>();
        foreach (string w in want)
        {
            var hit = pool.FirstOrDefault(o => Norm(o.Id.Entry) == Norm(w) + "ORB");
            if (hit != null) { pool.Remove(hit); next.Add(hit); continue; }
            if (Canonical("ORB", w) is not OrbModel canon) { gaps.Add("orb-unknown:" + w); continue; }
            var orb = canon.ToMutable();
            orb.Owner = pcs.OrbQueue.Orbs.FirstOrDefault()?.Owner ?? RunManager.Instance.DebugOnlyGetState()!.Players[0];
            next.Add(orb);
        }
        list.Clear();
        foreach (var o in next) list.Add(o);
        SetOrbValues(next, rows, gaps);
    }

    /// <summary>
    /// An orb whose value changes as it works keeps that in a private backing field (<c>_passiveVal</c>,
    /// <c>_evokeVal</c>) under the modified value the game shows: move the field by the difference to the engine's.
    /// </summary>
    private static void SetOrbValues(List<OrbModel> live, List<JsonObject> rows, List<string> gaps)
    {
        for (int i = 0; i < live.Count && i < rows.Count; i++)
        {
            var o = live[i];
            Fit(o, "_passiveVal", () => o.PassiveVal, rows[i]["passive"]);
            Fit(o, "_evokeVal", () => o.EvokeVal, rows[i]["evoke"]);
        }

        void Fit(OrbModel o, string field, Func<decimal> shown, JsonNode? engine)
        {
            if (engine == null) return;
            decimal want = I(engine);
            decimal now;
            try { now = shown(); } catch { return; }
            if (now == want) return;
            var f = o.GetType().GetField(field, Any);
            if (f?.FieldType != typeof(decimal)) return;
            decimal before = (decimal)f.GetValue(o)!;
            f.SetValue(o, Math.Max(0m, before + (want - now)));
            try { if (shown() != want) { f.SetValue(o, before); gaps.Add($"orb-value:{o.Id.Entry}{field}"); } }
            catch { f.SetValue(o, before); }
        }
    }

    private static readonly FieldInfo? ArrowsField = typeof(PlayerCombatState).GetField("_arrows", Any);

    /// <summary>The Fool's arrow slots: engine status 1 Retrieved, 2 Away, 3 Destroyed (no slot in the game).</summary>
    private static void LoadArrows(JsonObject fool, PlayerCombatState pcs, List<string> gaps)
    {
#if !STS2_0113_OR_LATER
        gaps.Add("arrows");
#else
        if (ArrowsField?.GetValue(pcs) is not List<ArrowSlot> slots || fool["arrows"] is not JsonArray arrows) { gaps.Add("arrows"); return; }
        var want = arrows.OfType<JsonArray>().Select(a => I(a[0])).Where(st => st != 3).ToList();
        while (slots.Count > want.Count) slots.RemoveAt(slots.Count - 1);
        while (slots.Count < want.Count) pcs.GainArrow();
        for (int i = 0; i < want.Count; i++)
        {
            var st = want[i] == 2 ? ArrowStatus.Away : ArrowStatus.Retrieved;
            if (slots[i].Status != st) slots[i].Status = st;
        }
#endif
    }

    private static readonly FieldInfo? InternalDataField = typeof(PowerModel).GetField("_internalData", Any);

    /// <summary>
    /// The Fool's impaled arrows: each impaled monster's Impaled power holds the player's arrow slots stuck in it
    /// (<c>arrowSources</c>, in order) and a hit counter. The engine's slot indices count destroyed arrows, which have
    /// no slot in the game.
    /// </summary>
    private static void LoadImpaled(JsonObject load, JsonObject state, PlayerCombatState pcs, Result res)
    {
#if STS2_0113_OR_LATER
        if (load["impaled"] is not JsonObject imp) { if (state["player"]?["fool"]?["impaled"] is JsonArray a && a.Count > 0) res.Gaps.Add("fool-impaled"); return; }
        if (ArrowsField?.GetValue(pcs) is not List<ArrowSlot> slots) return;
        var engineArrows = (state["player"]?["fool"]?["arrows"] as JsonArray)?.OfType<JsonArray>().Select(x => I(x[0])).ToList() ?? new List<int>();
        int GameSlot(int engineIndex)
        {
            int g = 0;
            for (int i = 0; i < engineIndex && i < engineArrows.Count; i++) if (engineArrows[i] != 3) g++;
            return g;
        }
        foreach (var (uid, cr) in MonstersByUid)
        {
            var power = cr.Powers.FirstOrDefault(p => p is MegaCrit.Sts2.Core.Models.Powers.ImpaledPower) as MegaCrit.Sts2.Core.Models.Powers.ImpaledPower;
            if (power == null) continue;
            if (imp[uid.ToString()] is not JsonObject e) { res.Gaps.Add("fool-impaled-missing"); continue; }
            var data = InternalDataField?.GetValue(power);
            if (data?.GetType().GetField("arrowSources", Any)?.GetValue(data) is not List<ArrowSlot> sources) { res.Gaps.Add("fool-impaled-data"); continue; }
            sources.Clear();
            foreach (var ix in (e["slots"] as JsonArray ?? new JsonArray()).Select(x => GameSlot(I(x))))
                if (ix < slots.Count) sources.Add(slots[ix]); else res.Gaps.Add("fool-impaled-slot");
            if (e["hit_counter"] is JsonNode hc && power.HitCounter != I(hc)) power.HitCounter = I(hc);
        }
#endif
    }

    /// <summary>
    /// Relic counters: the engine's <c>counter</c> into the relic's one int saved property, for relics that have
    /// exactly one (Nunchaku's AttacksPlayed). Inferred mapping, checked only by the checksum.
    /// </summary>
    /// <summary>
    /// The engine's relic counter as the game's saved property, and the modulo the game applies on each increment.
    /// Taken from Spire Mentor's cairn-sim (<c>save.rs</c> <c>relic_prop</c>, jacobmetrick/spire-mentor fork, MIT).
    /// </summary>
    /// <summary>The engine's counter → a saved bool (nonzero = true), also from cairn-sim <c>save.rs</c>.</summary>
    private static readonly Dictionary<string, string> RelicBools = new()
    {
        ["LIZARD_TAIL"] = "WasUsed", ["MAW_BANK"] = "HasItemBeenBought", ["LAVA_ROCK"] = "HasTriggered",
        ["SILKEN_TRESS"] = "IsUsed",
    };

    private static readonly Dictionary<string, (string Prop, int? Mod)> RelicProps = new()
    {
        ["HAPPY_FLOWER"] = ("TurnsSeen", 3), ["FAKE_HAPPY_FLOWER"] = ("TurnsSeen", 5),
        ["PENDULUM"] = ("TurnsSeen", null), ["POLLINOUS_CORE"] = ("TurnsSeen", null),
        ["JOSS_PAPER"] = ("CardsExhausted", 5), ["NUNCHAKU"] = ("AttacksPlayed", null), ["PEN_NIB"] = ("AttacksPlayed", null),
        ["IRON_CLUB"] = ("CardsPlayed", null), ["TUNING_FORK"] = ("SkillsPlayed", 10), ["GALACTIC_DUST"] = ("StarsSpent", 10),
        ["BOOK_OF_FIVE_RINGS"] = ("CardsAdded", null), ["LASTING_CANDY"] = ("CombatRewardsSeen", null),
        ["FISHING_ROD"] = ("CombatsSeen", null), ["TOY_BOX"] = ("CombatsSeen", null), ["GIRYA"] = ("TimesLifted", null),
        ["PUMPKIN_CANDLE"] = ("KindleCount", null), ["EMBER_TEA"] = ("CombatsLeft", null), ["BONE_TEA"] = ("CombatsLeft", null),
    };

    private static void LoadRelics(JsonArray? relics, Player player, List<string> gaps)
    {
        var byKey = new Dictionary<string, int>();
        var rows = new Dictionary<string, JsonObject>();
        foreach (var r in relics?.OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>())
        {
            byKey[Norm(S(r["id"]))] = I(r["counter"]);
            rows[Norm(S(r["id"]))] = r;
        }
        foreach (var relic in player.Relics)
        {
            CombatLoadRelicData.Write(relic, rows.GetValueOrDefault(Norm(relic.Id.Entry)), gaps);
            if (RelicBools.TryGetValue(relic.Id.Entry, out string? bp))
            {
                byKey.TryGetValue(Norm(relic.Id.Entry), out int c);
                var bi = relic.GetType().GetProperty(bp, Any);
                if (bi == null || bi.PropertyType != typeof(bool) || bi.GetSetMethod(true) == null) { gaps.Add("relic-prop:" + relic.Id.Entry); continue; }
                try { if ((bool)bi.GetValue(relic)! != (c != 0)) bi.SetValue(relic, c != 0); }
                catch (Exception) { gaps.Add("relic:" + relic.Id.Entry); }
                continue;
            }
            if (!RelicProps.TryGetValue(relic.Id.Entry, out var rp)) continue;
            byKey.TryGetValue(Norm(relic.Id.Entry), out int counter);
            if (rp.Mod is int mod) counter = ((counter % mod) + mod) % mod;
            var pi = relic.GetType().GetProperty(rp.Prop, Any);
            if (pi == null || pi.PropertyType != typeof(int)) { gaps.Add("relic-prop:" + relic.Id.Entry); continue; }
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

    private static void SetPowers(Creature cr, JsonArray? powers, JsonArray? uids, JsonArray? liveUids, List<string> gaps)
    {
        var want = new List<(PowerModel Canon, int Amount, int Uid, JsonObject Po)>();
        int i = 0;
        foreach (var node in powers ?? new JsonArray())
        {
            int uid = uids != null && i < uids.Count ? I(uids[i]) : i;
            i++;
            if (node is not JsonObject po) continue;
            string name = S(po["name"]) ?? S(po["id"]) ?? "";
            if (Canonical("POWER", name) is PowerModel canon) want.Add((canon, I(po["amount"]), uid, po));
            else gaps.Add("power-unknown:" + name);
        }
        if (uids == null || uids.Count != (powers?.Count ?? 0)) gaps.Add("power-uids");
        // The game lists a creature's powers in the order they were applied; the engine hands out power uids in
        // that order. A power the creature has had since the live decision (the same uid there) keeps the game's own
        // place, which the engine's uids can't always tell apart (powers applied together at the fight's start); those
        // all come before the ones applied since.
        var have = cr.Powers.ToList();
        var since = new HashSet<int>((liveUids ?? new JsonArray()).Select(u => I(u)));
        want = want.OrderBy(w => w.Uid).ToList();
        // Among the powers that are the same instances as live ones, the game's live order wins; they keep the places
        // the uid order gives that group.
        var slots = Enumerable.Range(0, want.Count).Where(k => since.Contains(want[k].Uid) && have.Any(h => h.Id == want[k].Canon.Id)).ToList();
        var liveOrder = slots.Select(k => want[k]).OrderBy(w => have.FindIndex(h => h.Id == w.Canon.Id)).ToList();
        for (int k = 0; k < slots.Count; k++) want[slots[k]] = liveOrder[k];
        var order = new List<PowerModel>();
        var kept = new HashSet<PowerModel>(ReferenceEqualityComparer.Instance);
        foreach (var (canon, amount, uid, po) in want)
        {
            var match = have.FirstOrDefault(h => h.Id == canon.Id && !kept.Contains(h));
            if (match != null)
            {
                kept.Add(match);
                if (match.Amount != amount) match.SetAmount(amount, silent: true);
                CombatLoadPowerData.Write(match, po, uid, gaps);
                PendingAppliers.Add((match, uid));
                order.Add(match);
            }
            else if (amount != 0)
            {
                var p = canon.ToMutable();
                // A power kept per applier on a monster was put there by the player (single player: the only other
                // side); the game reads its Applier (whose hits count, whose arrows).
                if (cr.IsMonster && p.InstanceType == MegaCrit.Sts2.Core.Entities.Powers.PowerInstanceType.InstancedPerApplier && PlayerCreature != null)
                    p.Applier = PlayerCreature;
                // An instanced power on a monster targets a player (PowerModel.Target: "used on instanced powers that
                // each target a player"); the game sets it when the monster applies it, and a power that reads it
                // fails at the next turn without it (an act 3 fight's turn loop died at the enemy turn, §8.11 step 4).
                if (cr.IsMonster && p.InstanceType == MegaCrit.Sts2.Core.Entities.Powers.PowerInstanceType.Instanced && PlayerCreature != null)
                    p.Target = PlayerCreature;
                p.ApplyInternal(cr, amount, silent: true);
                CombatLoadPowerData.Write(p, po, uid, gaps);
                PendingAppliers.Add((p, uid));
                order.Add(p);
            }
            else gaps.Add("power-zero:" + canon.Id.Entry);
        }
        foreach (var h in have.Where(h => !kept.Contains(h))) h.RemoveInternal();
        if (PowersField?.GetValue(cr) is IList list && list.Count == order.Count)
        {
            list.Clear();
            foreach (var p in order) list.Add(p);
        }
    }

    /// <summary>
    /// Each power's applier (<c>load.power_appliers</c>: power uid -> the applier's creature uid, or "player"), which
    /// the game reads: HexPower ends when its applier dies (<c>HexPower.AfterDeath</c>), and a power the loader made
    /// had none. Powers the engine gives no applier keep theirs.
    /// </summary>
    private static void SetAppliers(JsonObject load, List<string> gaps)
    {
        if (load["power_appliers"] is not JsonObject ap) return;
        foreach (var (p, uid) in PendingAppliers)
        {
            if (ap[uid.ToString()] is not JsonNode a) continue;
            Creature? who = S(a) == "player" ? PlayerCreature
                : a is JsonValue v && v.TryGetValue<int>(out int cu) && MonstersByUid.TryGetValue(cu, out var m) ? m : null;
            if (who == null) { gaps.Add("power-applier-unknown:" + p.Id.Entry); continue; }
            if (!ReferenceEquals(p.Applier, who)) p.Applier = who;
        }
    }

    private static void LoadMonsters(JsonObject state, CombatState cs, MoveTable moves, Result res)
    {
        var gaps = res.Gaps;
        var paired = new HashSet<int>();
        var byEngine = new Dictionary<int, Creature>();
        MonstersByUid.Clear();
        var enc = (state["encounter"] as JsonArray)?.OfType<JsonObject>().ToList() ?? new List<JsonObject>();
        var game = cs.Enemies.ToList();
        // Pair each game monster with the engine's next one of the same kind, in order.
        int e = 0;
        foreach (var cr in game)
        {
            string mid = Norm(cr.Monster?.Id.Entry);
            while (e < enc.Count && Norm(S(enc[e]["kind"])) != mid) e++;
            if (e >= enc.Count)
            {
                // Not in the engine's encounter at the target: it came in after the target (a rewind past a spawn).
                cs.RemoveCreature(cr);
                res.Removed.Add(cr);
                continue;
            }
            paired.Add(e);
            byEngine[e] = cr;
            MonstersByUid[I(enc[e]["uid"])] = cr;
            var m = enc[e++];
            if (B(m["removed_after_death"]))
            {
                cs.RemoveCreature(cr);
                continue;
            }
            SetHpBlock(cr, I(m["hp"]), I(m["max_hp"]), I(m["block"]));
            SetPowers(cr, m["powers"] as JsonArray, PowerUids?[I(m["uid"]).ToString()] as JsonArray,
                LivePowerUids?[I(m["uid"]).ToString()] as JsonArray, gaps);
            SetMove(cr, m, moves, gaps);
        }
        // The engine's monsters with no game creature: spawned after the live decision. Create them as the game's
        // spawn does (CombatState.CreateCreature, then into the combat), without its hooks: their state is set below.
        // In the order the game made them, which is the engine's uid order: a creature's combat ID (the tape's card
        // targets) comes from that order, not from its place in the fight (Surprise makes the Fat Gremlin before it
        // adds the Sneaky Gremlin first; 2Q8ER2S6B9XM floor 6).
        foreach (int k in Enumerable.Range(0, enc.Count).OrderBy(i => I(enc[i]["uid"], int.MaxValue)))
        {
            var m = enc[k];
            if (paired.Contains(k)) continue;
            if (Canonical("MONSTER", S(m["kind"]) ?? "") is not MonsterModel canon) { gaps.Add("monster-unknown:" + S(m["kind"])); continue; }
            if (B(m["removed_after_death"]) || B(m["is_dead"]))
            {
                // Spawned and dead since the live decision: the game made it, so it took a combat ID; make it too
                // (CreateCreature numbers it) but leave it out of the fight, or every later creature's ID is one low.
                try { cs.CreateCreature(canon.ToMutable(), CombatSide.Enemy, null); }
                catch (Exception ex) { gaps.Add($"monster-id:{S(m["kind"])}:{ex.GetType().Name}"); }
                continue;
            }
            try
            {
                // The encounter's next free slot, as a spawn takes it; CombatManager.AddCreature then sorts the
                // enemies by slot.
                string? slot = cs.Encounter?.GetNextSlot(cs);
                var cr = cs.CreateCreature(canon.ToMutable(), CombatSide.Enemy, string.IsNullOrEmpty(slot) ? null : slot);
                cs.AddCreature(cr);
                CombatManager.Instance.AddCreature(cr);
                res.Spawned.Add(cr);
                byEngine[k] = cr;
                MonstersByUid[I(m["uid"])] = cr;
                SetHpBlock(cr, I(m["hp"]), I(m["max_hp"]), I(m["block"]));
                SetPowers(cr, m["powers"] as JsonArray, PowerUids?[I(m["uid"]).ToString()] as JsonArray, null, gaps);
                SetMove(cr, m, moves, gaps);
            }
            catch (Exception ex) { gaps.Add($"monster-spawn:{S(m["kind"])}:{ex.GetType().Name}"); }
        }
        // The game's enemy order is the engine's encounter order (a monster called in can go first, 2026-12-06
        // LHDBKP9JATAT floor 12): reorder the live list when it holds the same creatures.
        if (EnemiesField?.GetValue(cs) is List<Creature> list)
        {
            var want = byEngine.OrderBy(kv => kv.Key).Select(kv => kv.Value).Where(list.Contains).ToList();
            if (want.Count == list.Count && !want.SequenceEqual(list)) { list.Clear(); list.AddRange(want); }
        }
        int alive = enc.Count(m => !B(m["removed_after_death"]));
        if (alive != cs.Enemies.Count) gaps.Add("monster-count");
    }

    /// <summary>The monster's move state for an engine move name (the moves table, else the name itself).</summary>
    internal static MonsterState? FindMoveState(Creature cr, string? engineMove, MoveTable moves)
    {
        var sm = cr.Monster?.MoveStateMachine;
        if (sm == null || engineMove == null) return null;
        string? g = moves.Game(cr.Monster!.Id.ToString(), engineMove);
        if (g != null && sm.States.TryGetValue(g, out var st)) return st;
        if (sm.States.TryGetValue(engineMove, out st)) return st;
        if (sm.States.TryGetValue(engineMove + "_MOVE", out st)) return st;
        string n = Norm(engineMove);
        return sm.States.Values.FirstOrDefault(s => Norm(s.Id) == n || Norm(s.Id) == n + "MOVE");
    }

    private static void SetMove(Creature cr, JsonObject m, MoveTable moves, List<string> gaps)
    {
        var monster = cr.Monster;
        var sm = monster?.MoveStateMachine;
        if (monster == null || sm == null) { gaps.Add("move-no-machine"); return; }
        string mid = monster.Id.ToString();
        MonsterState? Find(string? engineMove) => FindMoveState(cr, engineMove, moves);
        string? want = S(m["move_state"]);
        if (Norm(want) is "STUNNED" or "STUN")
        {
            // The game's stun is a move made on the spot (Creature.StunInternal), not a state of the machine.
            if (monster.NextMove?.Id != "STUNNED") cr.StunInternal(_ => Task.CompletedTask, null);
        }
        else if (Find(want) is MoveState ms)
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
    private static void SetPileCount(NCombatCardPile button, Player player)
    {
        var pile = CardPile.Get(button switch
        {
            NDrawPileButton => PileType.Draw,
            NDiscardPileButton => PileType.Discard,
            _ => PileType.Exhaust,
        }, player);
        if (pile == null || PileShownCount == null || PileCountLabel?.GetValue(button) is not MegaLabel label)
            throw new MissingMemberException("NCombatCardPile count");
        PileShownCount.SetValue(button, pile.Cards.Count);
        label.SetTextAutoSize(pile.Cards.Count.ToString());
    }

    public static List<string> RefreshScreen(Result loaded)
    {
        var fails = new List<string>();
        var player = RunManager.Instance.DebugOnlyGetState()?.Players[0];
        var pcs = player?.PlayerCombatState;
        if (player == null || pcs == null) { fails.Add("no combat"); return fails; }
        var room = NCombatRoom.Instance;
        var hand = NPlayerHand.Instance;
        if (room == null || hand == null) { fails.Add("no combat room node"); return fails; }
        foreach (var cr in loaded.Removed)
            try { if (GameBuild.CreatureNodeIncludingDying(room, cr) is { } node) room.RemoveCreatureNode(node); }
            catch (Exception ex) { fails.Add("remove-node:" + ex.GetType().Name); }
        foreach (var cr in loaded.Spawned)
            try { room.AddCreature(cr); }
            catch (Exception ex) { fails.Add("spawn-node:" + ex.GetType().Name); }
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
        // The pile buttons count cards one by one as the game's add/remove animations finish, and the end-turn label
        // is set only when a turn starts: neither sees a load, so both are set from the loaded state here.
        foreach (var button in new NCombatCardPile?[] { room.Ui?.DrawPile, room.Ui?.DiscardPile, room.Ui?.ExhaustPile })
        {
            if (button == null) continue;
            try { SetPileCount(button, player); }
            catch (Exception ex) { fails.Add("pile-count:" + ex.GetType().Name); }
        }
        try
        {
            if (room.Ui?.EndTurnButton is { } endTurn && EndTurnUnended != null) EndTurnUnended.Invoke(endTurn, new object[] { player });
            else fails.Add("end-turn:missing");
        }
        catch (Exception ex) { fails.Add("end-turn:" + (ex.InnerException ?? ex).GetType().Name); }
        return fails;
    }
}
