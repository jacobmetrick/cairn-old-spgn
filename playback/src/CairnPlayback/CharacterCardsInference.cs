using System.Globalization;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Modifiers;
using MegaCrit.Sts2.Core.Random;
using Spgn;

namespace CairnPlayback;

/// <summary>
/// Works out whose cards the "character cards" modifier (<c>MODIFIER.CHARACTER_CARDS</c>) adds when the recording does
/// not say (Spirebird and Cairn Recorder tapes before E10, run params key 8). Two ways, tried in order:
/// <list type="number">
/// <item>A daily's modifiers come from the date alone. <c>NDailyRunScreen.SetupLobbyParams</c> (v0.111.0 and v0.114.0,
/// decompiled) seeds <c>new Rng(StringHelper.GetDeterministicHashCode(date))</c> with the canonical
/// <c>dd_MM_yyyy</c>, draws three child seeds with <c>NextUnsignedLong</c> (character, ascension, modifiers), and rolls
/// the modifiers with <c>ModifierModel.Pick2Good1Bad(rng4, the players' characters)</c>. The replay rolls them again
/// with the game's own code and takes the character only when the rolled modifier IDs equal the tape's, in order.
/// Spire Mentor's cairn-sim rolls the same way (<c>modifier_props.rs</c>) and matches all 80 of the game's dailies in
/// the user's run histories from v0.111 on (confirmed there; inferred to hold for the game's own code here).</item>
/// <item>Otherwise the tape is read ahead for cards that only the modifier can offer: claimed card rewards
/// (<see cref="RewardType.Card"/>) and character cards bought from the merchant, whose pool is another character's.
/// <c>CharacterCards</c> adds its character's pool to card rewards (<c>ModifyCardRewardCreationOptions</c>) and to the
/// merchant's character cards (<c>ModifyMerchantCardPool</c>). Exactly one other character is the answer. None (an
/// early death, every pick from the player's own pool) or more than one (a relic or event that widens the pools)
/// leaves the question open.</item>
/// </list>
/// </summary>
internal static class CharacterCardsInference
{
    public const string ModifierId = "MODIFIER.CHARACTER_CARDS";

    /// <summary>A modifier as a roll produced it: its ID and, for character cards, the character's ID.</summary>
    public readonly record struct Rolled(string Id, string? Character);

    /// <summary>A card the tape shows the player was offered and took, with the taker's character.</summary>
    public readonly record struct Offer(string Card, string OwnerCharacter, string Where);

    /// <summary>The answer (a character ID such as <c>CHARACTER.REGENT</c>) or null, and how it was found or why not.</summary>
    public readonly record struct Guess(string? Character, string Note);

    // ------------------------------------------------------------------------------------------------ daily roll

    /// <summary>The canonical <c>dd_MM_yyyy</c> a daily seed starts with (<c>DailyRunUtility.TryGetDailySeedDate</c>), or null.</summary>
    public static string? DailyDate(string seed)
    {
        if (seed.Length < 10) return null;
        string date = seed.Substring(0, 10);
        if (!DateTimeOffset.TryParseExact(date, "dd_MM_yyyy", CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out _))
            return null;
        return SeedHelper.CanonicalizeSeed(date);
    }

    /// <summary>
    /// The day's modifiers: the lobby's Rng steps for <paramref name="date"/>, then <paramref name="pick"/> with the
    /// fourth Rng (the game's <c>Pick2Good1Bad</c> in the mod; a copy of it in tests).
    /// </summary>
    public static IReadOnlyList<Rolled> RollDaily(string date, Func<Rng, IReadOnlyList<Rolled>> pick)
    {
        var rng = new Rng(StringHelper.GetDeterministicHashCode(date));
        _ = new Rng(rng.NextUnsignedLong()); // the daily's character
        _ = new Rng(rng.NextUnsignedLong()); // its ascension
        var modifiers = new Rng(rng.NextUnsignedLong());
        return pick(modifiers);
    }

    /// <summary>The game's own roll: <c>ModifierModel.Pick2Good1Bad</c>, excluding the players' characters.</summary>
    public static IReadOnlyList<Rolled> GamePick(Rng rng, IEnumerable<CharacterModel> players) =>
        ModifierModel.Pick2Good1Bad(rng, players)
            .Select(m => new Rolled(m.Id.ToString(), m is CharacterCards c ? c.CharacterModel.ToString() : null))
            .ToList();

    /// <summary>The character cards' character in <paramref name="rolled"/> when its IDs are the tape's, in order.</summary>
    public static Guess FromDailyRoll(string date, IReadOnlyList<string> tapeModifiers, IReadOnlyList<Rolled> rolled)
    {
        string got = string.Join(", ", rolled.Select(r => r.Id));
        if (!rolled.Select(r => r.Id).SequenceEqual(tapeModifiers))
            return new Guess(null, $"the daily roll for {date} gives {got}, not the tape's modifiers");
        var character = rolled.FirstOrDefault(r => r.Id == ModifierId).Character;
        return character == null
            ? new Guess(null, $"the daily roll for {date} has no character for {ModifierId}")
            : new Guess(character, $"rolled for the daily of {date} as the game does ({got})");
    }

    // ------------------------------------------------------------------------------------------------ look-ahead

    /// <summary>
    /// Cards the tape shows were offered: claimed card rewards and merchant character cards bought, each with its
    /// taker's character (<paramref name="characterOf"/> maps a record's owner, null on tapes without one, to it).
    /// </summary>
    public static IEnumerable<Offer> Offers(IEnumerable<TapeRecord> records, Func<ulong?, string?> characterOf)
    {
        foreach (var r in records)
        {
            switch (r)
            {
                case RewardClaimRecord c when c.Type == RewardType.Card && !c.Skipped && c.Model != null:
                    if (characterOf(c.Owner) is { } a) yield return new Offer(c.Model, a, $"card reward #{r.Index}");
                    break;
                case ShopBuyRecord b when b.EntryKind == ShopEntryKind.CharacterCard && b.Model != null:
                    if (characterOf(b.Owner) is { } s) yield return new Offer(b.Model, s, $"merchant #{r.Index}");
                    break;
            }
        }
    }

    /// <summary>
    /// The one other character whose cards <paramref name="offers"/> include. <paramref name="poolCharacterOf"/> gives
    /// the character whose card pool a card is in, or null for colorless, curse, status, event and unknown cards.
    /// </summary>
    public static Guess FromOffers(IEnumerable<Offer> offers, Func<string, string?> poolCharacterOf)
    {
        var seen = new Dictionary<string, List<Offer>>();
        int count = 0;
        foreach (var o in offers)
        {
            count++;
            if (poolCharacterOf(o.Card) is not { } pool || pool == o.OwnerCharacter) continue;
            if (!seen.TryGetValue(pool, out var list)) seen[pool] = list = new List<Offer>();
            list.Add(o);
        }
        static string Cards(List<Offer> l) => string.Join(", ", l.Take(3).Select(o => $"{o.Card} ({o.Where})")) + (l.Count > 3 ? $" and {l.Count - 3} more" : "");
        if (seen.Count == 1)
        {
            var (character, list) = seen.First();
            return new Guess(character, $"read ahead in the tape: {list.Count} card(s) from {character}'s pool were taken ({Cards(list)})");
        }
        if (seen.Count == 0)
            return new Guess(null, count == 0
                ? "the tape has no claimed card rewards or merchant cards to read it from"
                : $"none of the {count} card(s) taken from rewards and merchants is another character's");
        return new Guess(null, "the tape's cards come from more than one other character's pool (a relic or event can add pools): " +
            string.Join("; ", seen.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}: {Cards(kv.Value)}")));
    }

    /// <summary>The character whose card pool holds card <paramref name="cardId"/>, from the game's models, or null.</summary>
    public static string? GamePoolCharacter(string cardId)
    {
        CardModel? card;
        try { card = ModelDb.GetByIdOrNull<CardModel>(ModelId.Deserialize(cardId)); }
        catch (Exception ex) when (ex is ArgumentException or FormatException or InvalidOperationException) { return null; }
        if (card == null) return null;
        var pool = card.Pool;
        return ModelDb.AllCharacters.FirstOrDefault(c => c.CardPool.Id == pool.Id)?.Id.ToString();
    }

    // ------------------------------------------------------------------------------------------------ both

    /// <summary>
    /// Whose cards the character cards modifier adds in this recording, by the daily roll and then by reading ahead.
    /// <paramref name="characters"/> are the players' characters in slot order; <paramref name="playerIds"/> their net
    /// IDs (empty in single player).
    /// </summary>
    public static Guess Infer(string seed, IReadOnlyList<string> modifiers, IReadOnlyList<CharacterModel> characters,
        IReadOnlyList<ulong> playerIds, SpgnTape? tape)
    {
        var why = new List<string>();
        if (DailyDate(seed) is { } date)
        {
            var daily = FromDailyRoll(date, modifiers, RollDaily(date, rng => GamePick(rng, characters)));
            if (daily.Character != null) return daily;
            why.Add(daily.Note);
        }
        if (tape == null)
        {
            why.Add("there are no tape records to read ahead");
            return new Guess(null, string.Join("; ", why));
        }
        string? CharacterOf(ulong? owner)
        {
            if (owner == null || playerIds.Count == 0) return characters.Count > 0 ? characters[0].Id.ToString() : null;
            int slot = playerIds.ToList().IndexOf(owner.Value);
            return slot >= 0 && slot < characters.Count ? characters[slot].Id.ToString() : null;
        }
        var ahead = FromOffers(Offers(tape.Records, CharacterOf), GamePoolCharacter);
        if (ahead.Character != null) return ahead;
        why.Add(ahead.Note);
        return new Guess(null, string.Join("; ", why));
    }

    /// <summary>
    /// The recording's modifier settings with the character cards' character filled in where the recording leaves it
    /// out and <see cref="Infer"/> finds it; the recorded list itself when nothing is missing or nothing is found.
    /// The second value is the note for each filled-in or unresolved modifier.
    /// </summary>
    public static (IReadOnlyList<TapeModifierProps?> Props, List<string> Notes) Complete(string seed, IReadOnlyList<string> modifiers,
        IReadOnlyList<TapeModifierProps?> recorded, IReadOnlyList<CharacterModel> characters, IReadOnlyList<ulong> playerIds, SpgnTape? tape)
    {
        var notes = new List<string>();
        List<TapeModifierProps?>? result = null;
        Guess? guess = null;
        for (int i = 0; i < modifiers.Count; i++)
        {
            if (modifiers[i] != ModifierId) continue;
            var p = i < recorded.Count ? recorded[i] : null;
            if (p != null && p.ModelIds.ContainsKey("CharacterModel")) continue;
            guess ??= Infer(seed, modifiers, characters, playerIds, tape);
            if (guess.Value.Character is not { } character)
            {
                notes.Add($"Modifier {ModifierId}: the recording does not say whose cards it adds, and it could not be inferred: {guess.Value.Note}.");
                continue;
            }
            result ??= Enumerable.Range(0, modifiers.Count).Select(k => k < recorded.Count ? recorded[k] : null).ToList();
            result[i] = WithCharacter(p, character);
            notes.Add($"Modifier {ModifierId}: {character}, inferred because the recording does not say: {guess.Value.Note}.");
        }
        return ((IReadOnlyList<TapeModifierProps?>?)result ?? recorded, notes);
    }

    /// <summary><paramref name="p"/> (or no settings) with <c>CharacterModel</c> set.</summary>
    internal static TapeModifierProps WithCharacter(TapeModifierProps? p, string character)
    {
        var ids = new Dictionary<string, string>(p?.ModelIds ?? new Dictionary<string, string>()) { ["CharacterModel"] = character };
        return new TapeModifierProps
        {
            Ints = p?.Ints ?? new Dictionary<string, int>(),
            Bools = p?.Bools ?? new Dictionary<string, bool>(),
            Strings = p?.Strings ?? new Dictionary<string, string>(),
            IntArrays = p?.IntArrays ?? new Dictionary<string, IReadOnlyList<int>>(),
            ModelIds = ids,
            Omitted = p?.Omitted ?? Array.Empty<string>(),
        };
    }
}
