namespace Spgn;

/// <summary>
/// Cairn extension E13 part E (kind 16): the result of a screen a mod showed itself, when the pick never reached the
/// game's <c>PlayerChoiceSynchronizer</c> and so never became a Choice record (ARAM: Mayhem's runes in single player).
/// Written when the screen's <c>TaskCompletionSource</c> completed. A replayer waits for a screen of type
/// <see cref="Screen"/> on the overlay stack and completes its task with <see cref="Result"/>.
/// </summary>
public sealed class ModChoiceRecord : TapeRecord
{
    internal ModChoiceRecord(int index, int offset, CborMap raw) : base(index, offset, raw)
    {
        Owner = raw.Long(2) is { } owner ? (ulong)owner : 0;
        CallSite = raw.String(4);
        Screen = raw.String(5) ?? "";
        Field = raw.String(6);
        Result = raw.Map(8) is { } result ? new ModChoiceResult(result) : null;
        RunRng = raw.LongMap(9);
        PlayerRng = new Dictionary<ulong, Dictionary<int, long>>();
        if (raw.Map(11) is { } players)
            foreach (var key in players.Raw.Keys.OfType<long>())
                PlayerRng[(ulong)key] = players.LongMap(key);
        Outcome = (ModChoiceOutcome)(raw.Int(10) ?? 0);
    }

    /// <summary>The player who made the pick.</summary>
    public ulong Owner { get; }
    /// <summary>Debug option only: <c>Namespace.Type.Method</c> of the first mod frame when the screen was pushed.</summary>
    public string? CallSite { get; }
    /// <summary>The screen's full type name.</summary>
    public string Screen { get; }
    /// <summary>The <c>TaskCompletionSource</c> field that completed; null when the screen has only one.</summary>
    public string? Field { get; }
    /// <summary>The result; null unless <see cref="Outcome"/> is <see cref="ModChoiceOutcome.Completed"/>.</summary>
    public ModChoiceResult? Result { get; }
    /// <summary>Run RNG counters after the pick, for the streams that moved while the screen was open (RunRngType → counter).</summary>
    public Dictionary<int, long> RunRng { get; }
    /// <summary>Player RNG counters after the pick, for the streams that moved (net ID → PlayerRngType → counter).</summary>
    public Dictionary<ulong, Dictionary<int, long>> PlayerRng { get; }
    public ModChoiceOutcome Outcome { get; }
    /// <summary>True when the screen's task completed with a result a replayer can give back.</summary>
    public bool Completed => Outcome == ModChoiceOutcome.Completed && Result != null;

    public override string Describe() =>
        $"ModChoice {ShortName(Screen)}" + (Field != null ? $".{Field}" : "")
        + (Completed ? $" = {Result}" : $" ({Outcome.ToString().ToLowerInvariant()})");

    private static string ShortName(string type) => type.LastIndexOf('.') is var i and >= 0 ? type[(i + 1)..] : type;
}

public enum ModChoiceOutcome
{
    Completed = 0,
    Cancelled = 1,
    Faulted = 2,
    NoTask = 3,
}

/// <summary>Value types of a ModChoice result (key 8 key 1).</summary>
public enum ModChoiceValueType
{
    None = 0,
    Models = 1,
    DeckCards = 2,
    CombatCards = 3,
    Int = 4,
    Bool = 5,
    Text = 6,
    IntList = 7,
    Unsupported = 99,
}

/// <summary>A ModChoice result: the value type and its value.</summary>
public sealed class ModChoiceResult
{
    public ModChoiceResult(CborMap raw)
    {
        Raw = raw;
        Type = (ModChoiceValueType)(raw.Int(1) ?? 99);
    }

    public CborMap Raw { get; }
    public ModChoiceValueType Type { get; }

    /// <summary>Type 1: the model IDs, such as <c>RELIC.HEAVY_HITTER_RUNE</c>.</summary>
    public List<string> ModelIds => Raw.Strings(2);

    /// <summary>Types 2 and 7: the integers (deck indexes, or the list of int).</summary>
    public List<long> Ints => Raw.List(2)?.OfType<long>().ToList() ?? new List<long>();

    /// <summary>Type 3: <c>[pile type, index]</c> pairs.</summary>
    public List<(int Pile, int Index)> CombatCards =>
        Raw.List(2)?.OfType<List<object?>>().Where(p => p.Count >= 2 && p[0] is long && p[1] is long)
            .Select(p => ((int)(long)p[0]!, (int)(long)p[1]!)).ToList() ?? new List<(int, int)>();

    /// <summary>Type 4.</summary>
    public long? Int => Raw.Long(2);
    /// <summary>Type 5.</summary>
    public bool? Bool => Raw.Bool(2);
    /// <summary>Type 6, and type 99's type name.</summary>
    public string? Text => Raw.String(2);
    /// <summary>Type 99: the result's <c>ToString()</c>.</summary>
    public string? UnsupportedText => Raw.String(3);

    public override string ToString() => Type switch
    {
        ModChoiceValueType.None => "none",
        ModChoiceValueType.Models => $"[{string.Join(",", ModelIds)}]",
        ModChoiceValueType.DeckCards => $"deck [{string.Join(",", Ints)}]",
        ModChoiceValueType.CombatCards => $"combat [{string.Join(",", CombatCards.Select(c => $"{c.Pile}:{c.Index}"))}]",
        ModChoiceValueType.Int => $"{Int}",
        ModChoiceValueType.Bool => $"{Bool}",
        ModChoiceValueType.Text => $"\"{Text}\"",
        ModChoiceValueType.IntList => $"[{string.Join(",", Ints)}]",
        _ => $"unsupported {Text}: {UnsupportedText}",
    };
}
