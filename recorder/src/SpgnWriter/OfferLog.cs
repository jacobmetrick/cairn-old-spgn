namespace SpgnWriter;

/// <summary>
/// spgn-spec E17, key 35: what the game offered the recording player, shown since the record before, whether or not
/// it was taken. Like key 34 it rides on the next record written, so it adds no records.
/// </summary>
/// <remarks>
/// A model is its entry net ID (resolved against the tape's own net-ID table, kind 11, section ENTRIES), or its entry
/// name as text when the table lacks it. A card with upgrades is <c>[model, upgrades]</c>.
/// </remarks>
public sealed class OfferLog
{
    public const long Key = 35;
    public const int MaxPerRecord = 16;

    private readonly List<CArray> _pending = new();

    public int PendingCount => _pending.Count;

    public void Add(OfferType type, params object?[] items)
    {
        if (_pending.Count >= MaxPerRecord) return;
        var a = new CArray { (int)type };
        foreach (var item in items) a.Add(item);
        _pending.Add(a);
    }

    public void Attach(CMap record)
    {
        if (_pending.Count == 0) return;
        var list = new CArray();
        foreach (var offer in _pending) list.Add(offer);
        record.Add(Key, list);
        _pending.Clear();
    }

    public void Reset() => _pending.Clear();

    /// <summary>A card: the model, or [model, upgrades] when upgraded.</summary>
    public static object? Card(object? model, int upgrades) => upgrades > 0 ? new CArray { model, upgrades } : model;

    /// <summary>
    /// An event option's text key as written: <c>PAGE.OPTION</c> for the usual <c>EVENT.pages.PAGE.options.OPTION</c>
    /// of the event being played (the room entry names the event, boundary key 10), else the whole key.
    /// </summary>
    public static string ShortEventKey(string eventId, string textKey)
    {
        string prefix = eventId + ".pages.";
        if (!textKey.StartsWith(prefix, StringComparison.Ordinal)) return textKey;
        var parts = textKey[prefix.Length..].Split('.');
        return parts.Length == 3 && parts[1] == "options" ? parts[0] + "." + parts[2] : textKey;
    }
}

/// <summary>Offer types of E17 key 35. The numbers are part of the format.</summary>
public enum OfferType
{
    /// <summary><c>[1, card...]</c>: a card reward's cards.</summary>
    CardReward = 1,
    /// <summary><c>[2, canSkip, card...]</c>: a choose-a-card screen (Discover and the like, in or out of combat).</summary>
    ChooseACard = 2,
    /// <summary><c>[3, relic...]</c>: a choose-a-relic screen.</summary>
    ChooseARelic = 3,
    /// <summary><c>[4, relic...]</c>: a treasure chest's relics.</summary>
    TreasureRelics = 4,
    /// <summary><c>[5, reward...]</c>: a rewards screen; a reward is [type, model or gold].</summary>
    Rewards = 5,
    /// <summary><c>[6, entry...]</c>: a shop's stock; an entry is [kind, model, price, flags?].</summary>
    Shop = 6,
    /// <summary><c>[7, option...]</c>: an event page's options; an option is its text key, or [key, relic?, locked?].</summary>
    EventOptions = 7,
}

/// <summary>A CBOR array (the encoder writes any list as one).</summary>
public sealed class CArray : List<object?> { }
