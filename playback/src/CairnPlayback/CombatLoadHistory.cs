using System.Collections;
using System.Reflection;
using System.Text.Json.Nodes;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Combat.History;
using MegaCrit.Sts2.Core.Combat.History.Entries;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.MonsterMoves.MonsterMoveStateMachine;
using MegaCrit.Sts2.Core.ValueProps;

namespace CairnPlayback;

/// <summary>
/// The fight's combat history for the combat loader (docs/UNDO-VIA-SIMULATOR.md §8.12): the game's
/// <c>CombatManager.History</c>, which cards, powers and relics read ("cards played this turn", "attacks played this
/// turn", "drawn this turn", "block gained from cards this turn", whole-combat counts), rebuilt from the engine's
/// event log (<c>load.history</c>, cairn-sim <c>combat_dump.rs</c>).
/// <para>
/// The engine logs a fight from the moment it is installed, after its start-of-combat and turn-1 effects; the game's
/// history at the fight's first player action holds exactly those. So the live entries before the live history's
/// first card play, energy spend or potion (the fight's opening) are kept, and the engine's rows follow them. The log
/// names a card by its id, not its instance, so an entry points at a live card of that id (preferring one in the pile
/// the event would leave it in); readers that compare a card with itself (Fetch, Bolas) can be wrong. Monster moves,
/// orbs and potions with no live model, and afflictions and arrows (not in the engine's log) are left out and counted
/// as gaps. A history entry copies every player's turn number when it is made; it is set from the row's round.
/// </para>
/// </summary>
internal static class CombatLoadHistory
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private static readonly FieldInfo? EntriesField = typeof(CombatHistory).GetField("_entries", Any);
    private static readonly FieldInfo? ChangedField = typeof(CombatHistory).GetField("Changed", Any);
    private static readonly FieldInfo? TurnNumbersField = typeof(CombatHistoryEntry).GetField("_playerTurnNumbers", Any);
    private static readonly FieldInfo? PowerOwnerField = typeof(PowerModel).GetField("_owner", Any);

    private static int I(JsonNode? n, int fallback = 0) => n is JsonValue v && v.TryGetValue<long>(out long x) ? (int)x : fallback;
    private static string? S(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    private static bool B(JsonNode? n) => n is JsonValue v && v.TryGetValue<bool>(out bool b) && b;

    /// <summary>Replaces the live history with the fight's opening plus the engine's rows. Returns the rows written.</summary>
    internal static int Write(JsonObject load, Player player, CombatState cs, Func<string, string, AbstractModel?> canonical,
        IReadOnlyDictionary<int, Creature> monsters, CombatLoader.MoveTable moves, List<string> gaps)
    {
        if (load["history"] is not JsonArray rows) { gaps.Add("history-export"); return 0; }
        var history = CombatManager.Instance.History;
        if (EntriesField?.GetValue(history) is not IList entries || TurnNumbersField == null) { gaps.Add("history-field"); return 0; }
        int opening = 0;
        while (opening < entries.Count && entries[opening] is not (CardPlayStartedEntry or EnergySpentEntry or PotionUsedEntry)) opening++;
        while (entries.Count > opening) entries.RemoveAt(entries.Count - 1);

        var pcs = player.PlayerCombatState!;
        int round = cs.RoundNumber, turn = pcs.TurnNumber;
        Creature? Who(JsonNode? n) => n is null ? null : S(n) == "player" ? player.Creature : monsters.GetValueOrDefault(I(n, -1));
        // A live card of that id: in the pile the event leaves it in if there is one, else anywhere in the fight, else a
        // detached copy the player owns (a card the fight made and has since lost).
        var detached = new Dictionary<string, CardModel>();
        CardModel? Card(string? id, CardPile? prefer)
        {
            if (id == null || canonical("CARD", id) is not CardModel canon) return null;
            var live = prefer?.Cards.FirstOrDefault(c => c.Id == canon.Id) ?? pcs.AllCards.FirstOrDefault(c => c.Id == canon.Id);
            if (live != null) return live;
            if (!detached.TryGetValue(id, out var copy))
            {
                copy = canon.ToMutable();
                copy.Owner = player;
                detached[id] = copy;
            }
            return copy;
        }
        var plays = new Stack<CardPlay>();
        int written = 0, playIndex = 0;
        foreach (var node in rows)
        {
            if (node is not JsonArray r || r.Count < 4 || r[3] is not JsonObject f) continue;
            int rRound = I(r[0], 1);
            var side = S(r[1]) == "E" ? CombatSide.Enemy : CombatSide.Player;
            string kind = S(r[2]) ?? "";
            CombatHistoryEntry? e = null;
            try
            {
                switch (kind)
                {
                    case "CardPlayStartedEntry":
                    {
                        var card = Card(S(f["card"]), pcs.PlayPile) ?? Card(S(f["card"]), null);
                        if (card == null) break;
                        int energy = I(f["energy"]);
                        var play = new CardPlay
                        {
                            Card = card, Player = player, Target = f["target"] is JsonNode t ? Who(t) : null,
                            ResultPile = PileType.Discard,
                            Resources = new ResourceInfo { EnergySpent = B(f["auto"]) ? 0 : energy, EnergyValue = energy, StarsSpent = 0, StarValue = 0 },
                            IsAutoPlay = B(f["auto"]), PlayIndex = plays.Count == 0 ? 0 : ++playIndex, PlayCount = 1,
                        };
                        if (plays.Count == 0) playIndex = 0;
                        plays.Push(play);
                        e = new CardPlayStartedEntry(play, rRound, side, history, []);
                        break;
                    }
                    case "CardPlayFinishedEntry":
                    {
                        var play = plays.Count > 0 ? plays.Pop() : null;
                        if (play == null) break;
                        e = new CardPlayFinishedEntry(play, rRound, side, history, []);
                        break;
                    }
                    case "CardDrawnEntry":
                        if (Card(S(f["card"]), pcs.Hand) is { } drawn) e = new CardDrawnEntry(drawn, rRound, side, B(f["hand_draw"]), history, []);
                        break;
                    case "CardDiscardedEntry":
                        if (Card(S(f["card"]), pcs.DiscardPile) is { } disc) e = new CardDiscardedEntry(disc, rRound, side, history, []);
                        break;
                    case "CardExhaustedEntry":
                        if (Card(S(f["card"]), pcs.ExhaustPile) is { } ex) e = new CardExhaustedEntry(ex, rRound, side, history, []);
                        break;
                    case "CardGeneratedEntry":
                        if (Card(S(f["card"]), null) is { } gen) e = new CardGeneratedEntry(gen, B(f["by_player"]) ? player : null, rRound, side, history, []);
                        break;
                    case "BlockGainedEntry":
                    {
                        if (Who(f["receiver"]) is not { } rec) break;
                        var play = plays.Count > 0 ? plays.Peek() : null;
                        e = new BlockGainedEntry(I(f["amount"]), play != null ? ValueProp.Move : ValueProp.Unpowered, play, rec, rRound, side, history, []);
                        break;
                    }
                    case "DamageReceivedEntry":
                    {
                        if (Who(f["receiver"]) is not { } rec) break;
                        var dealer = Who(f["dealer"]);
                        var play = plays.Count > 0 ? plays.Peek() : null;
                        // Inferred: a hit dealt by a creature inside a card play or a monster's move is a move.
                        var props = dealer != null && (play != null || side == CombatSide.Enemy) ? ValueProp.Move : ValueProp.Unpowered;
                        int unblocked = I(f["unblocked"]), blocked = I(f["blocked"]);
                        var result = new DamageResult(rec, props)
                        {
                            UnblockedDamage = unblocked, BlockedDamage = blocked, WasFullyBlocked = unblocked == 0 && blocked > 0,
                        };
                        e = new DamageReceivedEntry(result, rec, dealer, play?.Card, rRound, side, history, []);
                        break;
                    }
                    case "PowerReceivedEntry":
                    {
                        if (Who(f["receiver"]) is not { } rec || canonical("POWER", S(f["power"]) ?? "") is not PowerModel canon) break;
                        var power = rec.Powers.FirstOrDefault(p => p.Id == canon.Id);
                        if (power == null && PowerOwnerField != null)
                        {
                            // The power is gone by now (worn off, removed): a detached copy that names its owner.
                            power = canon.ToMutable();
                            PowerOwnerField.SetValue(power, rec);
                        }
                        if (power != null) e = new PowerReceivedEntry(power, I(f["amount"]), Who(f["applier"]), rRound, side, history, []);
                        break;
                    }
                    case "EnergySpentEntry":
                        e = new EnergySpentEntry(I(f["amount"]), player, rRound, side, history, []);
                        break;
                    case "PotionUsedEntry":
                    {
                        // The potion is used up: a detached copy the player owns.
                        if (canonical("POTION", S(f["potion"]) ?? "") is not PotionModel pc) break;
                        var potion = pc.ToMutable();
                        potion.Owner = player;
                        e = new PotionUsedEntry(potion, f["target"] is JsonNode pt ? Who(pt) : null, rRound, side, history, []);
                        break;
                    }
                    case "MonsterPerformedMoveEntry":
                    {
                        if (Who(f["monster"]) is not { Monster: { } monster } mc) break;
                        if (CombatLoader.FindMoveState(mc, S(f["move"]), moves) is MoveState move)
                            e = new MonsterPerformedMoveEntry(monster, move, null, rRound, side, history, []);
                        break;
                    }
                    case "OrbChanneledEntry":
                    {
                        string orb = S(f["orb"]) ?? "";
                        if (canonical("ORB", orb) is OrbModel oc && pcs.OrbQueue.Orbs.FirstOrDefault(o => o.Id == oc.Id) is { } live)
                            e = new OrbChanneledEntry(live, rRound, side, history, []);
                        break;
                    }
                }
            }
            catch (Exception ex) { gaps.Add($"history-{kind}:{ex.GetType().Name}"); continue; }
            if (e == null) { gaps.Add("history-skip:" + kind); continue; }
            // The entry's turn numbers, as the game copies them when it makes one: this turn's for this round.
            if (TurnNumbersField.GetValue(e) is Dictionary<ulong, int> turns) turns[player.NetId] = turn - (round - rRound);
            entries.Add(e);
            written++;
        }
        (ChangedField?.GetValue(history) as Action)?.Invoke();
        RelicTurnFlags(player, cs, gaps);
        return written;
    }

    /// <summary>
    /// Relics that keep "this turn" as their own flags instead of reading the history, set from the history just
    /// written. Art of War: <c>_anyAttacksPlayedThisTurn</c> (an attack played this turn; both flags are cleared at the
    /// player's energy reset, so "last turn" is false at a player decision).
    /// </summary>
    private static void RelicTurnFlags(Player player, CombatState cs, List<string> gaps)
    {
        foreach (var relic in player.Relics)
        {
            if (relic.GetType().Name != "ArtOfWar") continue;
            bool attacked = CombatManager.Instance.History.CardPlaysStarted.Any(e =>
                e.HappenedThisTurn(cs) && e.CardPlay.Card.Owner == player && e.CardPlay.Card.Type == CardType.Attack);
            var t = relic.GetType();
            var thisTurn = t.GetField("_anyAttacksPlayedThisTurn", Any);
            var lastTurn = t.GetField("_anyAttacksPlayedLastTurn", Any);
            if (thisTurn == null || lastTurn == null) { gaps.Add("relic-flags:ArtOfWar"); continue; }
            thisTurn.SetValue(relic, attacked);
            lastTurn.SetValue(relic, false);
        }
    }
}
