using System.Text.Json.Nodes;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Saves.Runs;

namespace CairnPlayback;

/// <summary>
/// The run's deck for the combat loader: a card added to or removed from the deck during the fight (a dev console
/// <c>card ... deck</c> or <c>remove_card ... deck</c>; L865GRZWSP5A floor 19 removes a Survivor at #724, which a
/// jump from #715 to #736 skipped). The fight's piles don't hold the deck, so the engine also exports it
/// (<c>run_deck</c>: each card as <c>SerializableCard</c>, in order, a card a thief holds left out). The loader makes
/// the player's deck that list, its cards keyed by id, upgrade level and enchantment and the two lists aligned by
/// position (difflib's matching blocks, as the engine's save writer aligns deck floors): a deck card the engine lacks is
/// removed, and a card the engine has that the deck lacks is made from its saved form
/// (<c>CardModel.FromSerializable</c>) with the run's floor and put at the engine's position. Silently, as the
/// loader's other writes: no "card added to the deck" hooks run (the engine's state already has what they did,
/// §8.32). Runs after the room state's Swipe step: the engine's deck leaves out a card a thief holds, and Swipe has
/// already taken that card's deck copy out, so the two agree on it.
/// </summary>
internal static class CombatLoadRunDeck
{
    public static void Load(JsonObject load, Player player, List<string> gaps)
    {
        if (load["run_deck"] is not JsonArray list) return;
        var want = list.OfType<JsonObject>().ToList();
        var wantKeys = want.Select(EngineKey).ToList();
        var deck = PileType.Deck.GetPile(player);
        var cards = deck.Cards.ToList();
        var haveKeys = cards.Select(GameKey).ToList();
        if (haveKeys.SequenceEqual(wantKeys)) return;

        // Align the two decks by position, as the engine's save writer does (difflib's matching blocks): the deck keeps
        // its order (an add appends or goes where the engine put it, a removal leaves the rest in place), so of two
        // equal copies the one the game's removal took is the one left unmatched (console `remove_card X deck` takes
        // the first copy in deck order; their floors differ).
        var matched = new int[wantKeys.Count];
        Array.Fill(matched, -1);
        var kept = new bool[cards.Count];
        foreach (var (a, b, n) in MatchingBlocks(haveKeys, 0, haveKeys.Count, wantKeys, 0, wantKeys.Count))
            for (int k = 0; k < n; k++) { matched[b + k] = a + k; kept[a + k] = true; }

        for (int i = 0; i < cards.Count; i++)
        {
            if (kept[i]) continue;
            try { deck.RemoveInternal(cards[i], silent: true); gaps.Add("run-deck-removed:" + haveKeys[i]); }
            catch (Exception ex) { gaps.Add($"run-deck-remove:{cards[i].Id.Entry}:{ex.GetType().Name}"); }
        }
        // The kept cards are in the engine's order now; each card the engine has that the deck lacks goes at its place.
        for (int pos = 0; pos < want.Count; pos++)
        {
            if (matched[pos] >= 0) continue;
            try
            {
                var card = Make(want[pos], player, gaps);
                if (card == null) continue;
                deck.AddInternal(card, Math.Min(pos, deck.Cards.Count), silent: true);
                gaps.Add("run-deck-added:" + wantKeys[pos]);
            }
            catch (Exception ex) { gaps.Add($"run-deck-add:{S(want[pos]["id"])}:{ex.GetType().Name}"); }
        }
    }

    /// <summary>Python difflib's matching blocks of a[alo..ahi) and b[blo..bhi): the longest run of equal items, then the
    /// same on each side of it. (start in a, start in b, length), in order.</summary>
    private static IEnumerable<(int, int, int)> MatchingBlocks(List<string> a, int alo, int ahi, List<string> b, int blo, int bhi)
    {
        int bi = alo, bj = blo, size = 0;
        for (int i = alo; i < ahi; i++)
            for (int j = blo; j < bhi; j++)
            {
                int k = 0;
                while (i + k < ahi && j + k < bhi && a[i + k] == b[j + k]) k++;
                if (k > size) { bi = i; bj = j; size = k; }
            }
        if (size == 0) yield break;
        foreach (var m in MatchingBlocks(a, alo, bi, b, blo, bj)) yield return m;
        yield return (bi, bj, size);
        foreach (var m in MatchingBlocks(a, bi + size, ahi, b, bj + size, bhi)) yield return m;
    }

    private static CardModel? Make(JsonObject engine, Player player, List<string> gaps)
    {
        if (CombatLoader.Canonical("CARD", Entry(S(engine["id"]), "CARD.")) is not CardModel canon)
        {
            gaps.Add("run-deck-unknown:" + S(engine["id"]));
            return null;
        }
        var save = new SerializableCard
        {
            Id = canon.Id,
            CurrentUpgradeLevel = I(engine["current_upgrade_level"]),
            FloorAddedToDeck = player.RunState.TotalFloor,
        };
        if (engine["enchantment"] is JsonObject e)
        {
            if (CombatLoader.Canonical("ENCHANTMENT", Entry(S(e["id"]), "ENCHANTMENT.")) is EnchantmentModel ench)
                save.Enchantment = new SerializableEnchantment { Id = ench.Id, Amount = I(e["amount"]) };
            else gaps.Add("run-deck-enchantment:" + S(e["id"]));
        }
        var card = CardModel.FromSerializable(save);
        card.Owner = player;
        CombatLoader.SetSavedProps(card, engine["props"] as JsonObject, gaps);
        return card;
    }

    private static string EngineKey(JsonObject c)
    {
        var e = c["enchantment"] as JsonObject;
        return Key(Entry(S(c["id"]), "CARD."), I(c["current_upgrade_level"]), e == null ? "" : Entry(S(e["id"]), "ENCHANTMENT."), e == null ? 0 : I(e["amount"]));
    }

    private static string GameKey(CardModel c) =>
        Key(c.Id.Entry, c.CurrentUpgradeLevel, c.Enchantment?.Id.Entry ?? "", c.Enchantment?.Amount ?? 0);

    private static string Key(string id, int level, string enchantment, int amount) =>
        $"{CombatLoader.Norm(id)}/{level}/{CombatLoader.Norm(enchantment)}/{(enchantment.Length > 0 ? amount : 0)}";

    private static string Entry(string s, string prefix) => s.StartsWith(prefix, StringComparison.Ordinal) ? s[prefix.Length..] : s;
    private static string S(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
    private static int I(JsonNode? n) => n is JsonValue v && v.TryGetValue<long>(out long x) ? (int)x : 0;
}
