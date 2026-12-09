using System.Collections.Generic;
using System.Linq;

namespace CairnPlayback;

/// <summary>What a card reward alternative (a button beside the cards) does once chosen.</summary>
public enum CardRewardAltKind
{
    /// <summary>Ends the selection without completing the reward: Skip. The reward can be opened again.</summary>
    Close,
    /// <summary>Ends the selection and completes the reward: Pael's Wing's Sacrifice.</summary>
    Complete,
    /// <summary>Leaves the screen up with new cards: Reroll.</summary>
    Stay,
}

/// <summary>A card reward on the rewards screen: the cards it offers (model IDs, in screen order) and its alternatives.</summary>
public sealed record CardRewardOffer(IReadOnlyList<string> Cards, IReadOnlyList<CardRewardAltKind> Alternatives);

/// <summary>A tape record on a rewards screen: a card reward choice (an index, null for none) or a card reward claim.</summary>
public sealed record CardRewardEvent(bool IsClaim, int? Index = null, string? Model = null, bool Skipped = false)
{
    public static CardRewardEvent Choice(int? index) => new(false, Index: index);
    public static CardRewardEvent Claim(string? model, bool skipped = false) => new(true, Model: model, Skipped: skipped);
}

/// <summary>
/// Works out which card reward the next choice belongs to when a rewards screen holds several. The game records each
/// card reward screen's result as an index choice (a card, an alternative at <c>cardCount + i</c>, or none) and writes
/// a reward's claim only when the reward completes, so the choices before a claim can belong to other rewards that
/// were opened and skipped: Q2KTXBGM3L8N floor 46 (Prayer Wheel's second card reward, Lasting Candy's extra card) has
/// choices 77-79 then the CLOAK_OF_STARS claim, then choice 80 and the BLACK_HOLE claim.
/// </summary>
public static class CardRewardPlan
{
    /// <summary>
    /// The offer to open for <paramref name="events"/>' first event (a choice): the first, in priority order, from
    /// which every event can be explained. Offers that hold the next claimed card come first, then screen order.
    /// Null when no assignment explains them (the caller then falls back on the claimed card).
    /// <paramref name="leftOpen"/>, when known, is how many card rewards were still incomplete when the player left
    /// the room: the game writes a skipped claim for each after the map vote, and none for a reward completed by a
    /// card or a Sacrifice. An assignment that leaves that many incomplete comes first; when none does, any fit is
    /// taken. 04_10_2026_1P floor 35 (v0.111.0, Pael's Wing): three card rewards, choices [4] [3] [4] [3] [5] [4], no
    /// card claim and no skipped claim, so all three were sacrificed; without the count the plan sacrificed two.
    /// </summary>
    public static int? RewardToOpen(IReadOnlyList<CardRewardOffer> offers, IReadOnlyList<CardRewardEvent> events, int? leftOpen = null)
    {
        if (events.Count == 0 || events[0].IsClaim || offers.Count == 0) return null;
        if (leftOpen != null && Plan(offers, events, leftOpen) is { } counted) return counted;
        return Plan(offers, events, null);
    }

    private static int? Plan(IReadOnlyList<CardRewardOffer> offers, IReadOnlyList<CardRewardEvent> events, int? leftOpen)
    {
        string? nextClaim = events.FirstOrDefault(e => e.IsClaim && !e.Skipped)?.Model;
        var order = Enumerable.Range(0, offers.Count)
            .OrderBy(i => nextClaim != null && offers[i].Cards.Contains(nextClaim) ? 0 : 1).ToList();
        foreach (int first in order)
        {
            var state = new State(offers.Count, leftOpen);
            if (Explains(offers, events, 0, first, state)) return first;
        }
        return null;
    }

    private sealed class State
    {
        public State(int n, int? leftOpen) { Done = new bool[n]; Rerolled = new bool[n]; LeftOpen = leftOpen; }
        private State(State s) { Done = (bool[])s.Done.Clone(); Rerolled = (bool[])s.Rerolled.Clone(); Pending = new List<string?>(s.Pending); LeftOpen = s.LeftOpen; }
        public bool[] Done { get; }
        public bool[] Rerolled { get; }
        /// <summary>Card rewards incomplete at the room's exit, when known.</summary>
        public int? LeftOpen { get; }
        /// <summary>Completed rewards whose claim is still to come: the card taken (null when not known).</summary>
        public List<string?> Pending { get; } = new();
        public State Copy() => new(this);
    }

    // open: the reward whose screen is up, or -1 when the rewards screen is showing.
    private static bool Explains(IReadOnlyList<CardRewardOffer> offers, IReadOnlyList<CardRewardEvent> events, int pos, int open, State s)
    {
        if (pos == events.Count) return s.LeftOpen is not { } left || s.Done.Count(d => !d) == left;
        var e = events[pos];
        if (e.IsClaim)
        {
            if (e.Skipped) return Explains(offers, events, pos + 1, open, s);
            if (s.Pending.Count == 0) return false;
            if (s.Pending[0] != null && e.Model != null && s.Pending[0] != e.Model) return false;
            var next = s.Copy();
            next.Pending.RemoveAt(0);
            return Explains(offers, events, pos + 1, open, next);
        }
        // A completed reward's claim is written before another screen can be answered.
        if (s.Pending.Count > 0) return false;
        if (open < 0)
        {
            for (int r = 0; r < offers.Count; r++)
                if (!s.Done[r] && Apply(offers, events, pos, r, s)) return true;
            return false;
        }
        return Apply(offers, events, pos, open, s);
    }

    private static bool Apply(IReadOnlyList<CardRewardOffer> offers, IReadOnlyList<CardRewardEvent> events, int pos, int r, State s)
    {
        var offer = offers[r];
        int? index = events[pos].Index;
        var next = s.Copy();
        if (index == null) return Explains(offers, events, pos + 1, -1, next);
        int i = index.Value, n = offer.Cards.Count;
        if (i < 0) return false;
        if (i < n)
        {
            next.Done[r] = true;
            next.Pending.Add(s.Rerolled[r] ? null : offer.Cards[i]);
            return Explains(offers, events, pos + 1, -1, next);
        }
        if (i - n >= offer.Alternatives.Count) return false;
        switch (offer.Alternatives[i - n])
        {
            case CardRewardAltKind.Close:
                return Explains(offers, events, pos + 1, -1, next);
            case CardRewardAltKind.Complete:
                // Pael's Wing's Sacrifice completes the reward without taking a card, and the tapes have no claim for
                // it: LB8XDS1UKDKM (v0.111.0) sacrifices with [4] nine times and never writes one, and 04_10_2026_1P
                // floor 19 sacrifices one of two card rewards ([4]), then takes SIDESTEP from the other. A claim after
                // it is still accepted, for a recorder that writes one.
                next.Done[r] = true;
                if (Explains(offers, events, pos + 1, -1, next)) return true;
                var claimed = next.Copy();
                claimed.Pending.Add(null);
                return Explains(offers, events, pos + 1, -1, claimed);
            default:
                next.Rerolled[r] = true;
                return Explains(offers, events, pos + 1, r, next);
        }
    }
}
