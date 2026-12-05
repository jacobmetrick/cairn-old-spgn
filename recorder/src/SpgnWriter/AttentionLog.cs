namespace SpgnWriter;

/// <summary>
/// spgn-spec E17, key 34: what the players looked at and signalled between records (screens, hovers, emotes, pings),
/// none of which changes the run. Entries collect here as they end and ride on the next record written, so they add
/// no records (record indices and anchors stay as they were) and need no clock of their own: each entry says how many
/// ms before that record it started, and the record's E12 key 23 places the record.
/// </summary>
/// <remarks>
/// Entries: <c>[type, ago, ...]</c>; see <see cref="AttentionType"/>. A slot is the player's position in the run's
/// player list; null (or left out at the end) means the recording player.
/// </remarks>
public sealed class AttentionLog
{
    public const long Key = 34;

    /// <summary>Entries one record carries at most; the rest of the gap's entries are counted in an overflow entry.</summary>
    public const int MaxPerRecord = 64;

    private readonly Func<long> _nowMs;
    private readonly List<(long StartMs, long? Duration, int Type, int? Slot, object?[] Detail)> _pending = new();
    private readonly Dictionary<(int Type, int Slot), (long StartMs, object?[] Detail)> _open = new();
    private int _dropped;

    public AttentionLog(Func<long> nowMs) { _nowMs = nowMs; }

    /// <summary>Hovers shorter than this (ms) are passing glances and are not kept.</summary>
    public long MinHoverMs { get; set; } = 250;

    /// <summary>Screens shorter than this (ms) are not kept (a teammate's screen flickering between overlays).</summary>
    public long MinScreenMs { get; set; } = 100;

    public int PendingCount => _pending.Count;
    public int OpenCount => _open.Count;

    /// <summary>A moment (an emote, a ping): <c>[type, ago, slot, detail...]</c>.</summary>
    public void Moment(AttentionType type, int? slot, params object?[] detail) =>
        Add(_nowMs(), null, (int)type, slot, detail);

    /// <summary>
    /// Opens a view (a screen, a hover) for a slot, closing the one of the same type open before it. A view with the
    /// same detail as the open one continues it. An empty detail closes the open view only.
    /// </summary>
    public void Open(AttentionType type, int? slot, params object?[] detail)
    {
        var key = ((int)type, slot ?? -1);
        if (_open.TryGetValue(key, out var open) && SameDetail(open.Detail, detail)) return;
        Close(type, slot);
        if (detail.Length > 0) _open[key] = (_nowMs(), detail);
    }

    /// <summary>Closes the open view of a type for a slot, if any: it becomes an entry.</summary>
    public void Close(AttentionType type, int? slot)
    {
        if (!_open.Remove(((int)type, slot ?? -1), out var open)) return;
        long duration = _nowMs() - open.StartMs;
        long min = type == AttentionType.Hover ? MinHoverMs : MinScreenMs;
        if (duration < min) return;
        Add(open.StartMs, duration, (int)type, slot, open.Detail);
    }

    /// <summary>Closes every open view (the end of a segment).</summary>
    public void CloseAll()
    {
        foreach (var (type, slot) in _open.Keys.ToList()) Close((AttentionType)type, slot < 0 ? null : slot);
    }

    /// <summary>Adds key 34 to a record about to be written, with the entries that ended since the record before.</summary>
    public void Attach(CMap record)
    {
        if (_pending.Count == 0 && _dropped == 0) return;
        long now = _nowMs();
        var list = new CArray();
        foreach (var e in _pending) list.Add(Entry(e.Type, Math.Max(0, now - e.StartMs), e.Duration, e.Slot, e.Detail));
        if (_dropped > 0) list.Add(new CArray { (int)AttentionType.Overflow, 0, _dropped });
        record.Add(Key, list);
        _pending.Clear();
        _dropped = 0;
    }

    /// <summary>Forgets everything not yet written and every open view (a new segment).</summary>
    public void Reset()
    {
        _pending.Clear();
        _open.Clear();
        _dropped = 0;
    }

    private void Add(long start, long? duration, int type, int? slot, object?[] detail)
    {
        if (_pending.Count >= MaxPerRecord) { _dropped++; return; }
        _pending.Add((start, duration, type, slot, detail));
    }

    private static CArray Entry(int type, long ago, long? duration, int? slot, object?[] detail)
    {
        var items = new List<object?> { type, ago };
        if (duration is { } d) items.Add(d);
        items.Add(slot);
        items.AddRange(detail);
        while (items.Count > 2 && items[^1] == null) items.RemoveAt(items.Count - 1);
        var a = new CArray();
        foreach (var item in items) a.Add(item);
        return a;
    }

    private static bool SameDetail(object?[] a, object?[] b) => a.Length == b.Length && a.Zip(b).All(p => Equals(p.First, p.Second));
}

/// <summary>Entry types of E17 key 34. The numbers are part of the format.</summary>
public enum AttentionType
{
    /// <summary><c>[0, 0, n]</c>: n more entries ended in the gap than one record carries.</summary>
    Overflow = 0,
    /// <summary><c>[1, ago, duration, slot, screen, detail?]</c>: a screen the player had open.</summary>
    Screen = 1,
    /// <summary><c>[2, ago, duration, slot, kind, what]</c>: something the player hovered.</summary>
    Hover = 2,
    /// <summary><c>[3, ago, slot, reaction, x, y]</c>: an emote from the reaction wheel.</summary>
    Reaction = 3,
    /// <summary><c>[4, ago, slot]</c>: an end-turn ping.</summary>
    EndTurnPing = 4,
    /// <summary><c>[5, ago, slot, col, row]</c>: a map ping.</summary>
    MapPing = 5,
}

/// <summary>
/// The E17 code tables: a game name maps to the spec's number, and a name the table lacks is written as text, so a
/// later game build with new values loses nothing.
/// </summary>
public static class SideCodes
{
    /// <summary>Screens (the game's <c>NetScreenType</c> names, v0.114.0 order), then Cairn's own from 20.</summary>
    public static readonly IReadOnlyList<string> Screens = new[]
    {
        "None", "Room", "Map", "Settings", "Compendium", "DeckView", "CardPile", "SimpleCardsView", "CardSelection",
        "GameOver", "PauseMenu", "Rewards", "Feedback", "SharedRelicPicking", "RemotePlayerExpandedState",
    };

    public const int InspectCard = 20;
    public const int InspectRelic = 21;

    /// <summary>Piles (the game's <c>PileType</c> names, v0.114.0 order).</summary>
    public static readonly IReadOnlyList<string> Piles = new[] { "None", "Draw", "Hand", "Discard", "Exhaust", "Play", "Deck" };

    /// <summary>Reactions (the game's <c>ReactionType</c> names, v0.114.0 order).</summary>
    public static readonly IReadOnlyList<string> Reactions = new[]
    {
        "None", "Exclamation", "Skull", "ThumbDown", "SadSlime", "QuestionMark", "Heart", "ThumbUp", "HappyCultist",
    };

    /// <summary>Hover kinds.</summary>
    public const int HoverCard = 1, HoverRelic = 2, HoverPotion = 3, HoverRestOption = 4;

    public static object Code(IReadOnlyList<string> table, string name)
    {
        for (int i = 0; i < table.Count; i++) if (table[i] == name) return i;
        return name;
    }
}
