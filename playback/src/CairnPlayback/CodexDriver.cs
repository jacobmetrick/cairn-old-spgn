using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Models;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Rngs;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;
using Spgn;
using Spgn.Codex;
using RewardType = Spgn.RewardType;

namespace CairnPlayback;

/// <summary>
/// Performs and checks steps built from a Spire Codex journal. The journal names cards and creatures by its own
/// instance IDs, so each step is resolved against the live game: hand cards by the deck card they were copied from
/// (or by card ID and upgrade), enemies by model ID and position among same-named enemies, choices by offered index
/// with the recorded card IDs as a check.
/// </summary>
internal static class CodexDriver
{
    public static async Task<bool> ExecuteAsync(ReplayController c, ReplayStep step, CodexRecord r)
    {
        switch (step.Role)
        {
            case StepRole.Checkpoint: return await CheckpointAsync(c, step, r);
            case StepRole.Choice: return await ChoiceAsync(c, step, r);
            case StepRole.Input: return await InputAsync(c, step, r);
            default: return true;
        }
    }

    // ---------------------------------------------------------------- checkpoints

    private static async Task<bool> CheckpointAsync(ReplayController c, ReplayStep step, CodexRecord r)
    {
        BoundaryType? type = r.Op switch
        {
            CodexOp.RoomEnter => BoundaryType.RoomEnter,
            CodexOp.CombatStart => BoundaryType.CombatStart,
            CodexOp.TurnStart => BoundaryType.TurnStart,
            CodexOp.CombatEnd => BoundaryType.CombatEnd,
            _ => null,
        };
        if (type == null) return true;
        string where = r.Describe();
        if (r.Op == CodexOp.CombatEnd && r.InPlayerTurn) await EndTurnIfCombatGoesOnAsync(c, step, where);
        var (reached, snapshot) = await c.ReachBoundaryAsync(step, type.Value, where);
        if (!reached) return false;
        if (snapshot == null) return true;
        if (r.Op == CodexOp.RoomEnter && r.Floor is { } floor && snapshot.Floor is { } actualFloor && floor != actualFloor)
            c.Diverge(step, where, $"floor {actualFloor}, recorded {floor}", pause: false);
        if (r.Op == CodexOp.CombatStart)
        {
            string? encounter = CombatManager.Instance.DebugOnlyGetState()?.Encounter?.Id.ToString();
            if (r.Model != null && encounter != null && encounter != r.Model)
                c.Diverge(step, where, $"encounter {encounter}, recorded {r.Model}", pause: false);
            // Spire Codex captured this at Hook.BeforeCombatStart, after the monsters' first intent rolls; compare
            // with the replay's state at that same point.
            var atStart = await c.BeforeCombatStartSnapshotAsync(10) ?? snapshot;
            foreach (string diff in CompareRng(r, atStart)) c.Diverge(step, where, diff, pause: false);
            if (r.DeckCrc is { } crc && crc != atStart.Local.DeckCrc)
                c.Diverge(step, where, $"deck checksum {atStart.Local.DeckCrc} ({atStart.Local.DeckCount} cards), recorded {crc} ({r.DeckCount} cards)", pause: false);
        }
        return true;
    }

    /// <summary>
    /// The journal won this combat in a player turn with no end_turn row. If the last input did not end it, the
    /// player ended the turn and end-of-turn effects won it (the end_turn row comes after those effects, so it was
    /// never written). After 3 seconds on an idle player turn, end the turn.
    /// </summary>
    private static async Task EndTurnIfCombatGoesOnAsync(ReplayController c, ReplayStep step, string where)
    {
        c.SetWaiting($"Waiting for the game to reach {where}");
        if (await c.WaitUntilAsync(() => c.HasObservedNext(BoundaryType.CombatEnd), 3)) return;
        if (!ReplayController.PlayerCanAct() || ReplayController.Me is not { } me) return;
        int turn = me.PlayerCombatState?.TurnNumber ?? 0;
        c.Diverge(step, where, "the journal has no end turn before this combat end; ending the turn (inferred: end-of-turn effects won it)", pause: false);
        await c.EnqueueAsync(step, new EndPlayerTurnAction(me, turn), nameof(NetEndPlayerTurnAction), $"end turn {turn} (inferred)");
    }

    /// <summary>
    /// Spire Codex names RNG streams in snake case (<c>monster_ai</c>, <c>player_rewards</c>); the game's
    /// <c>RunRngType</c> and <c>PlayerRngType</c> use the same words in Pascal case.
    /// </summary>
    private static IEnumerable<string> CompareRng(CodexRecord r, StateSnapshot actual)
    {
        if (r.Rng == null) yield break;
        foreach (var (name, expected) in r.Rng.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            bool player = name.StartsWith("player_", StringComparison.Ordinal);
            string pascal = string.Concat((player ? name["player_".Length..] : name).Split('_').Select(w => w.Length == 0 ? w : char.ToUpperInvariant(w[0]) + w[1..]));
            long? got = null;
            if (player && Enum.TryParse<PlayerRngType>(pascal, out var p)) got = actual.Local.Rng.GetValueOrDefault((int)p);
            else if (!player && Enum.TryParse<RunRngType>(pascal, out var run)) got = actual.RunRng.GetValueOrDefault((int)run);
            if (got == null) continue;
            if (got != expected) yield return $"RNG {name} counter {got}, recorded {expected}";
        }
    }

    // ---------------------------------------------------------------- inputs

    private static async Task<bool> InputAsync(ReplayController c, ReplayStep step, CodexRecord r)
    {
        var me = ReplayController.Me;
        if (me == null) return false;
        switch (r.Op)
        {
            case CodexOp.MapVote:
                return await MapVoteAsync(c, step, r);
            case CodexOp.NextAct:
            {
                await UiDriver.AdvanceToMapAsync(c);
                var state = RunManager.Instance.DebugOnlyGetState()!;
                var action = new NetVoteToMoveToNextActAction { currentActIndex = state.CurrentActIndex }.ToGameAction(me);
                return await c.EnqueueAsync(step, action, nameof(NetVoteToMoveToNextActAction), $"move to the next act ({r.Text})");
            }
            case CodexOp.EventOption:
                return await UiDriver.ChooseEventOptionAsync(c, step, r.Text, r.OptionIndex, r.Text?.Split('.')[0]);
            case CodexOp.RestOption:
                return await UiDriver.ChooseRestOptionAsync(c, step, r.Text ?? "");
            case CodexOp.ClaimReward:
                if (!Enum.TryParse<RewardType>(r.Text, out var rewardType))
                {
                    c.Diverge(step, "rewards", $"unknown reward kind {r.Text}");
                    return false;
                }
                return await UiDriver.ClaimRewardAsync(c, step, rewardType, r.Model);
            case CodexOp.TreasurePick:
                return await TreasureAsync(c, step, r);
            case CodexOp.PlayCard:
                return await PlayCardAsync(c, step, r);
            case CodexOp.EndTurn:
            {
                if (!await c.WaitUntilAsync(ReplayController.PlayerCanAct, 30))
                {
                    c.Diverge(step, "end turn", "combat never returned to the player's turn");
                    return false;
                }
                int turn = me.PlayerCombatState?.TurnNumber ?? 0;
                if (r.Turn is { } recorded && recorded != turn)
                    c.Diverge(step, "end turn", $"the game is on turn {turn}, recorded turn {recorded}", pause: false);
                return await c.EnqueueAsync(step, new EndPlayerTurnAction(me, turn), nameof(NetEndPlayerTurnAction), $"end turn {turn}");
            }
            case CodexOp.UsePotion:
                return await UsePotionAsync(c, step, r);
            case CodexOp.ShopBuy:
                return r.EntryId != null || r.EntryClass != null
                    ? await UiDriver.BuyEntryAsync(c, step, r.Line.Str("kind"), r.EntryId, r.EntryClass, r.Slot, r.Model, r.Price)
                    : await UiDriver.BuyByPriceAsync(c, step, r.Price, r.Model);
            case CodexOp.DiscardPotion:
            {
                bool inCombat = CombatManager.Instance.IsInProgress;
                int slot = me.PotionSlots.ToList().FindIndex(p => p != null && p.Id.ToString() == r.Model);
                if (slot < 0)
                {
                    c.Diverge(step, "discard " + r.Model, $"not in a potion slot (slots: {string.Join(", ", me.PotionSlots.Select(p => p?.Id.Entry ?? "empty"))})");
                    return false;
                }
                var action = new NetDiscardPotionGameAction { potionSlotIndex = (uint)slot, wasEnqueuedInCombat = inCombat }.ToGameAction(me);
                return await c.EnqueueAsync(step, action, nameof(NetDiscardPotionGameAction), $"discard {r.Model} from slot {slot}");
            }
            default:
                c.Diverge(step, r.Describe(), $"the Spire Codex importer cannot perform this decision ({r.Text}); do it by hand and press Skip");
                return false;
        }
    }

    private static async Task<bool> MapVoteAsync(ReplayController c, ReplayStep step, CodexRecord r)
    {
        if (r.Coord is not { } coord) return true;
        await UiDriver.AdvanceToMapAsync(c);
        if (!await c.WaitUntilAsync(() => !RunManager.Instance.ActionExecutor.IsRunning, 10))
        {
            c.Diverge(step, "map", "the game stayed busy");
            return false;
        }
        c.Log.Line($"#{step.Record.Index} step {step.Number}: map vote {coord.Col},{coord.Row}");
        // The map screen's own path: the synchronizer fills in the source location and map generation count.
        RunManager.Instance.MapSelectionSynchronizer.OnLocalPlayerVotedFor(new MapCoord(coord.Col, coord.Row));
        if (await c.WaitForObservedActionAsync(step, nameof(NetVoteForMapCoordAction), 10)) return true;
        c.Diverge(step, "map", $"the game did not take the vote for {coord.Col},{coord.Row}");
        return false;
    }

    private static async Task<bool> TreasureAsync(ReplayController c, ReplayStep step, CodexRecord r)
    {
        await UiDriver.OpenTreasureChestAsync(c);
        var relics = RunManager.Instance.TreasureRoomRelicSynchronizer.CurrentRelics;
        int index = r.OptionIndex ?? 0;
        if (relics != null && r.Model != null)
        {
            if (index < relics.Count && relics[index].Id.ToString() != r.Model)
            {
                int byId = relics.ToList().FindIndex(x => x.Id.ToString() == r.Model);
                c.Diverge(step, "treasure", $"index {index} is {relics[index].Id}, recorded {r.Model}" + (byId >= 0 ? $"; taking index {byId}" : ""), pause: false);
                if (byId >= 0) index = byId;
            }
        }
        var action = new NetPickRelicAction { relicIndex = index, roundIndex = TapeDecoder.TreasureRound() }.ToGameAction(ReplayController.Me!);
        return await c.EnqueueAsync(step, action, nameof(NetPickRelicAction), $"treasure relic {index} {r.Model}");
    }

    private static async Task<bool> PlayCardAsync(ReplayController c, ReplayStep step, CodexRecord r)
    {
        var me = ReplayController.Me!;
        c.SetWaiting($"Waiting to play {r.Model}");
        if (!await c.WaitUntilAsync(ReplayController.PlayerCanAct, 30))
        {
            c.Diverge(step, "play " + r.Model, "combat never returned to the player's turn");
            return false;
        }
        var hand = me.PlayerCombatState?.Hand.Cards.ToList() ?? new List<CardModel>();
        CardModel? deckCard = r.DeckIndex is { } di && di < me.Deck.Cards.Count ? me.Deck.Cards[di] : null;
        if (deckCard != null && deckCard.Id.ToString() != r.Model)
        {
            c.Log.Line($"#{step.Record.Index}: deck position {r.DeckIndex} holds {deckCard.Id}, the journal has {r.Model}; matching by card ID.");
            deckCard = null;
        }
        var candidates = hand.Where(x => x.Id.ToString() == r.Model).ToList();
        var card = candidates.FirstOrDefault(x => deckCard != null && ReferenceEquals(x.DeckVersion, deckCard))
            ?? candidates.FirstOrDefault(x => x.CurrentUpgradeLevel == (r.Upgrade ?? 0) && (r.DeckIndex == null) == (x.DeckVersion == null))
            ?? candidates.FirstOrDefault(x => x.CurrentUpgradeLevel == (r.Upgrade ?? 0))
            ?? candidates.FirstOrDefault();
        if (card == null)
        {
            c.Diverge(step, "play " + r.Model, $"not in hand (hand: {string.Join(", ", hand.Select(x => x.Id.Entry + (x.CurrentUpgradeLevel > 0 ? "+" : "")))})");
            return false;
        }
        Creature? target = null;
        if (r.Target is { } t)
        {
            target = FindEnemy(t);
            if (target == null)
            {
                c.Diverge(step, "play " + r.Model, $"target {t.ModelId} #{t.Ordinal} is not in the combat ({DescribeEnemies()})");
                return false;
            }
        }
        else if (r.TargetsSelf && card.IsValidTarget(me.Creature))
        {
            target = me.Creature;
        }
        GameAction action;
        try { action = new PlayCardAction(card, target); }
        catch (Exception ex)
        {
            c.Diverge(step, "play " + r.Model, ex.Message);
            return false;
        }
        return await c.EnqueueAsync(step, action, nameof(NetPlayCardAction), $"play {r.Model}" + (target != null && r.Target != null ? $" on {target.ModelId.Entry}" : ""));
    }

    private static async Task<bool> UsePotionAsync(ReplayController c, ReplayStep step, CodexRecord r)
    {
        var me = ReplayController.Me!;
        bool inCombat = CombatManager.Instance.IsInProgress;
        if (inCombat && !await c.WaitUntilAsync(ReplayController.PlayerCanAct, 30))
        {
            c.Diverge(step, "potion " + r.Model, "combat never returned to the player's turn");
            return false;
        }
        var potion = me.PotionSlots.FirstOrDefault(p => p != null && p.Id.ToString() == r.Model);
        if (potion == null)
        {
            c.Diverge(step, "potion " + r.Model, $"not in a potion slot (slots: {string.Join(", ", me.PotionSlots.Select(p => p?.Id.Entry ?? "empty"))})");
            return false;
        }
        Creature? target = null;
        if (r.Target is { } t)
        {
            target = FindEnemy(t);
            if (target == null)
            {
                c.Diverge(step, "potion " + r.Model, $"target {t.ModelId} #{t.Ordinal} is not in the combat ({DescribeEnemies()})");
                return false;
            }
        }
        // As the game's own manual use: a potion that may target its user does so when no target is given.
        if (target == null && potion.IsValidTarget(me.Creature)) target = me.Creature;
        var action = new UsePotionAction(potion, target, inCombat);
        return await c.EnqueueAsync(step, action, nameof(NetUsePotionAction), $"use {r.Model}" + (r.Target != null && target != null ? $" on {target.ModelId.Entry}" : ""));
    }

    // ---------------------------------------------------------------- enemies

    private static CombatState? _combat;
    private static readonly List<Creature> SeenEnemies = new();

    /// <summary>
    /// The enemy at the recorded position among enemies with the same model, counting every enemy seen in this
    /// combat in creation order (combat ID), so a dead or removed enemy keeps its place.
    /// </summary>
    private static Creature? FindEnemy(CodexTarget target)
    {
        var combat = CombatManager.Instance.DebugOnlyGetState();
        if (combat == null) return null;
        if (!ReferenceEquals(combat, _combat)) { _combat = combat; SeenEnemies.Clear(); }
        foreach (var e in combat.Enemies)
            if (!SeenEnemies.Contains(e)) SeenEnemies.Add(e);
        SeenEnemies.Sort((a, b) => (a.CombatId ?? uint.MaxValue).CompareTo(b.CombatId ?? uint.MaxValue));
        string entry = target.ModelId.Contains('.') ? target.ModelId[(target.ModelId.IndexOf('.') + 1)..] : target.ModelId;
        var same = SeenEnemies.Where(e => e.ModelId.Entry == entry).ToList();
        var found = target.Ordinal < same.Count ? same[target.Ordinal] : null;
        return found != null && combat.Enemies.Contains(found) ? found : same.FirstOrDefault(e => e.IsAlive && combat.Enemies.Contains(e));
    }

    private static string DescribeEnemies() =>
        string.Join(", ", CombatManager.Instance.DebugOnlyGetState()?.Enemies.Select(e => $"{e.ModelId.Entry}#{e.CombatId}{(e.IsAlive ? "" : " dead")}") ?? Array.Empty<string>());

    // ---------------------------------------------------------------- choices

    private static async Task<bool> ChoiceAsync(ReplayController c, ReplayStep step, CodexRecord r)
    {
        c.SetWaiting("Waiting for the game to ask for this choice");
        bool Asking() => c.Broker.HasPending || UiDriver.FindPendingCardReward() != null || UiDriver.FindPendingRelicSelection() != null;
        if (r.Op == CodexOp.CardReward && !Asking())
            await UiDriver.OpenCardRewardAsync(c);
        if (!await c.WaitUntilAsync(Asking, 10))
        {
            c.Diverge(step, "choice", $"the journal has a choice ({r.Describe()}) but the game is not asking for one");
            return false;
        }

        if (r.Op == CodexOp.CardReward)
        {
            if (UiDriver.FindPendingCardReward() is not { } screen)
            {
                c.Diverge(step, "card reward", "the game asks for a different choice than a card reward");
                return false;
            }
            var result = IndexResult(r.Indexes ?? Array.Empty<int>());
            string? error = UiDriver.ResolveCardReward(screen, result);
            c.Log.Line($"#{step.Record.Index} step {step.Number}: card reward {(r.Text == "skip" ? "skip" : $"index {r.Indexes?.FirstOrDefault()} {r.CardIds?.FirstOrDefault()}")}" + (error != null ? $" FAILED: {error}" : ""));
            if (error != null) { c.Diverge(step, "card reward", error); return false; }
            return true;
        }

        if (!c.Broker.HasPending)
        {
            c.Diverge(step, "card choice", "the game asks for a card reward or relic choice, the journal has a card selection");
            return false;
        }
        var request = c.Broker.Dequeue();
        var options = request.Options;
        var indexes = new List<int>();
        var used = new HashSet<int>();
        var wanted = r.CardIds ?? Array.Empty<string>();
        for (int k = 0; k < wanted.Count; k++)
        {
            int index = r.Op == CodexOp.DeckSelect && r.Indexes is { } rec && k < rec.Count ? rec[k] : -1;
            bool fits = index >= 0 && index < options.Count && options[index].Id.ToString() == wanted[k] && !used.Contains(index);
            if (!fits)
            {
                int byId = Enumerable.Range(0, options.Count).FirstOrDefault(i => !used.Contains(i) && options[i].Id.ToString() == wanted[k], -1);
                if (r.Op == CodexOp.DeckSelect)
                    c.Diverge(step, request.Description, $"offered index {index} is {(index >= 0 && index < options.Count ? options[index].Id.ToString() : "out of range")}, recorded {wanted[k]}" + (byId >= 0 ? $"; taking index {byId}" : ""), pause: false);
                index = byId;
            }
            if (index < 0)
            {
                c.Diverge(step, request.Description, $"{wanted[k]} is not among the {options.Count} cards offered ({string.Join(", ", options.Select(o => o.Id.Entry))})");
                return false;
            }
            used.Add(index);
            indexes.Add(index);
        }
        string? fulfilError = request.Fulfil(IndexResult(indexes));
        c.Log.Line($"#{step.Record.Index} step {step.Number}: {request.Description}: [{string.Join(",", indexes)}] {string.Join(",", wanted)}" + (fulfilError != null ? $" FAILED: {fulfilError}" : ""));
        if (fulfilError != null) { c.Diverge(step, request.Description, fulfilError); return false; }
        return true;
    }

    private static NetPlayerChoiceResult IndexResult(IEnumerable<int> indexes) =>
        new() { type = PlayerChoiceType.Index, indexes = indexes.ToList() };
}
