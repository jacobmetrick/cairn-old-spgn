namespace Spgn;

/// <summary>
/// One entry of spgn-spec E17 key 34: something a player looked at or signalled in the gap before the record that
/// carries it. <see cref="AgoMs"/> is how long before that record it started.
/// </summary>
/// <param name="Type">1 screen, 2 hover, 3 reaction (emote), 4 end-turn ping, 5 map ping, 0 overflow; others unknown.</param>
/// <param name="Slot">The player's slot, or null for the recording player.</param>
/// <param name="Detail">The values after the slot, as written (codes are ints, names the code tables lack are text).</param>
public sealed record AttentionEntry(int Type, long AgoMs, long? DurationMs, int? Slot, IReadOnlyList<object?> Detail)
{
    public const int Overflow = 0, Screen = 1, Hover = 2, Reaction = 3, EndTurnPing = 4, MapPing = 5;

    /// <summary>Types with a duration after <c>ago</c>.</summary>
    public static bool HasDuration(int type) => type is Screen or Hover;

    public int? Code(int i) => i < Detail.Count && Detail[i] is long l ? (int)l : null;

    public string Describe() => Type switch
    {
        Screen => $"{Who} viewed {Name(SideCodeNames.Screens, 0)}{(Detail.Count > 1 ? $" ({DetailText(1)})" : "")} for {DurationMs} ms",
        Hover => $"{Who} hovered {HoverKind} {DetailText(1)} for {DurationMs} ms",
        Reaction => $"{Who} reacted {Name(SideCodeNames.Reactions, 0)}",
        EndTurnPing => $"{Who} pinged to end the turn",
        MapPing => $"{Who} pinged map node {DetailText(0)},{DetailText(1)}",
        Overflow => $"{AgoMs} more entries not kept",
        _ => $"attention type {Type}",
    };

    private string Who => Slot is { } s ? $"player {s}" : "the recording player";

    private string HoverKind => Code(0) switch { 1 => "card", 2 => "relic", 3 => "potion", 4 => "rest option", _ => $"kind {DetailText(0)}" };

    private string Name(IReadOnlyList<string> table, int i) =>
        i < Detail.Count ? Detail[i] switch { long l when l >= 0 && l < table.Count => table[(int)l], var v => $"{v}" } : "?";

    private string DetailText(int i) => i < Detail.Count ? $"{Detail[i]}" : "?";
}

/// <summary>One entry of spgn-spec E17 key 35: an offer shown in the gap before the record that carries it.</summary>
/// <param name="Type">1 card reward, 2 choose-a-card, 3 choose-a-relic, 4 treasure relics, 5 rewards, 6 shop, 7 event options.</param>
/// <param name="Items">The values after the type, as written.</param>
public sealed record OfferEntry(int Type, IReadOnlyList<object?> Items)
{
    public const int CardReward = 1, ChooseACard = 2, ChooseARelic = 3, TreasureRelics = 4, Rewards = 5, Shop = 6, EventOptions = 7;
}

/// <summary>The E17 code tables (the game's names in v0.114.0 order).</summary>
public static class SideCodeNames
{
    public static readonly IReadOnlyList<string> Screens = new[]
    {
        "None", "Room", "Map", "Settings", "Compendium", "DeckView", "CardPile", "SimpleCardsView", "CardSelection",
        "GameOver", "PauseMenu", "Rewards", "Feedback", "SharedRelicPicking", "RemotePlayerExpandedState",
        "", "", "", "", "", "InspectCard", "InspectRelic",
    };

    public static readonly IReadOnlyList<string> Piles = new[] { "None", "Draw", "Hand", "Discard", "Exhaust", "Play", "Deck" };

    public static readonly IReadOnlyList<string> Reactions = new[]
    {
        "None", "Exclamation", "Skull", "ThumbDown", "SadSlime", "QuestionMark", "Heart", "ThumbUp", "HappyCultist",
    };
}

/// <summary>
/// Reads spgn-spec E17: attention (record key 34) and offers (record key 35). Both describe the gap before the record
/// that carries them and are read only on tapes from our recorder. None of it is an input: a replay is correct
/// without it.
/// </summary>
public static class TapeSideData
{
    public const long AttentionKey = 34;
    public const long OffersKey = 35;

    public static IReadOnlyList<AttentionEntry> Attention(this TapeRecord r)
    {
        if (r.Producer != TapeProducer.Ours || r.Raw.List(AttentionKey) is not { } list) return Array.Empty<AttentionEntry>();
        var entries = new List<AttentionEntry>();
        foreach (var item in list)
        {
            if (item is not List<object?> a || a.Count < 2 || a[0] is not long type || a[1] is not long ago) continue;
            int i = 2;
            long? duration = null;
            if (AttentionEntry.HasDuration((int)type)) duration = i < a.Count ? a[i++] as long? : null;
            int? slot = null;
            if (type == AttentionEntry.Overflow) { entries.Add(new AttentionEntry(0, a.Count > 2 && a[2] is long n ? n : 0, null, null, Array.Empty<object?>())); continue; }
            if (i < a.Count) { slot = a[i] is long s ? (int)s : null; i++; }
            entries.Add(new AttentionEntry((int)type, ago, duration, slot, a.Skip(i).ToList()));
        }
        return entries;
    }

    public static IReadOnlyList<OfferEntry> Offers(this TapeRecord r)
    {
        if (r.Producer != TapeProducer.Ours || r.Raw.List(OffersKey) is not { } list) return Array.Empty<OfferEntry>();
        return list.OfType<List<object?>>().Where(a => a.Count >= 1 && a[0] is long)
            .Select(a => new OfferEntry((int)(long)a[0]!, a.Skip(1).ToList())).ToList();
    }

    /// <summary>
    /// A model reference in an offer or attention entry: an entry net ID resolved against the tape's net-ID table, or
    /// the entry name written as text. A card with upgrades is <c>[model, upgrades]</c>; its upgrades are returned too.
    /// </summary>
    /// <summary>An event option key as written (<c>PAGE.OPTION</c> or a whole key) back to the game's text key.</summary>
    public static string EventOptionKey(string eventId, string written)
    {
        var parts = written.Split('.');
        return parts.Length == 2 ? $"{eventId}.pages.{parts[0]}.options.{parts[1]}" : written;
    }

    public static (string? Entry, int Upgrades) Model(object? value, NetIdTable? table) => value switch
    {
        long id when table != null && id >= 0 && id < table.Entries.Count => (table.Entries[(int)id], 0),
        long id => ($"#{id}", 0),
        string s => (s, 0),
        List<object?> { Count: >= 1 } a => (Model(a[0], table).Entry, a.Count > 1 && a[1] is long u ? (int)u : 0),
        _ => (null, 0),
    };
}
