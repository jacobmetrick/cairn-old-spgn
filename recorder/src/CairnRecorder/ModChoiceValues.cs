using System.Collections;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using SpgnWriter;

namespace CairnRecorder;

/// <summary>
/// Encodes a screen task's result as a ModChoice result map (key 8). Game objects are reached through the delegates,
/// so the rules are tested outside the game.
/// </summary>
internal static class ModChoiceValues
{
    private const int MaxText = 200;

    /// <param name="modelId">A model's ID text (<c>RELIC.X</c>), or null for an object that is not a model.</param>
    /// <param name="deckIndex">A card's index in the owner's deck, or null.</param>
    /// <param name="combatCard">A card's combat pile type and index in that pile, or null.</param>
    internal static CMap Encode(object? value, Func<object, string?> modelId, Func<object, int?> deckIndex,
        Func<object, (int Pile, int Index)?> combatCard)
    {
        switch (value)
        {
            case null: return TapeRecords.ModChoiceResult(0);
            case bool b: return TapeRecords.ModChoiceResult(5, b);
            case string s: return TapeRecords.ModChoiceResult(6, s);
            case sbyte or byte or short or ushort or int or uint or long:
                return TapeRecords.ModChoiceResult(4, Convert.ToInt64(value));
        }
        List<object?> items;
        if (value is IEnumerable list) items = list.Cast<object?>().ToList();
        else if (modelId(value) != null) items = new List<object?> { value };
        else return Unsupported(value);

        if (items.Count == 0) return TapeRecords.ModChoiceResult(0);
        if (items.All(i => i is sbyte or byte or short or ushort or int or uint or long))
            return TapeRecords.ModChoiceResult(7, items.Select(i => Convert.ToInt64(i)).ToList());
        if (items.Any(i => i == null || modelId(i) == null)) return Unsupported(value);
        var deck = items.Select(i => deckIndex(i!)).ToList();
        if (deck.All(d => d != null)) return TapeRecords.ModChoiceResult(2, deck.Select(d => (long)d!.Value).ToList());
        var combat = items.Select(i => combatCard(i!)).ToList();
        if (combat.All(c => c != null))
            return TapeRecords.ModChoiceResult(3, combat.Select(c => new List<long> { c!.Value.Pile, c.Value.Index }).ToList());
        return TapeRecords.ModChoiceResult(1, items.Select(i => modelId(i!)!).ToList());
    }

    private static CMap Unsupported(object value)
    {
        string text;
        try { text = value.ToString() ?? ""; }
        catch { text = ""; }
        if (text.Length > MaxText) text = text[..MaxText];
        return TapeRecords.ModChoiceResult(99, value.GetType().FullName ?? value.GetType().Name, text);
    }

    /// <summary>The encoder's delegates for the live game: deck first, then combat piles, then the model ID.</summary>
    internal static CMap EncodeLive(object? value, Player? owner) => Encode(value,
        o => o is AbstractModel m ? m.Id.ToString() : null,
        o => o is CardModel c && owner?.Deck?.Cards is { } cards && IndexOf(cards, c) is var i and >= 0 ? i : null,
        o => o is CardModel { Pile: { IsCombatPile: true } pile } c && IndexOf(pile.Cards, c) is var i and >= 0
            ? ((int)pile.Type, i) : null);

    private static int IndexOf(IReadOnlyList<CardModel> cards, CardModel card)
    {
        for (int i = 0; i < cards.Count; i++)
            if (ReferenceEquals(cards[i], card)) return i;
        return -1;
    }
}
