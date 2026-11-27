namespace Spgn.Codex;

/// <summary>What a Spire Codex step asks the replayer to do or check.</summary>
public enum CodexOp
{
    // Checkpoints
    RoomEnter,
    CombatStart,
    TurnStart,
    CombatEnd,
    // Inputs
    MapVote,
    NextAct,
    EventOption,
    RestOption,
    ClaimReward,
    TreasurePick,
    PlayCard,
    EndTurn,
    UsePotion,
    DiscardPotion,
    /// <summary>
    /// A shop purchase. A v9 journal names the entry (<see cref="CodexRecord.EntryId"/>, kind, slot, model); a v8
    /// journal gives only the price paid, so the replayer matches by price.
    /// </summary>
    ShopBuy,
    /// <summary>A recorded decision the importer cannot drive yet (for example a shop purchase).</summary>
    Unsupported,
    // Choices
    /// <summary>Card reward pick by offered index; the skip is the index after the last card.</summary>
    CardReward,
    /// <summary>A card selection from the deck (upgrade, enchant, remove, transform) by offered index.</summary>
    DeckSelect,
    /// <summary>A card selection whose options were not recorded (in combat); matched by card ID.</summary>
    CardsById,
    // Nothing to do
    Note,
}

/// <summary>An enemy the recording targeted, located by model ID and its position among same-named enemies.</summary>
public readonly record struct CodexTarget(int CodexId, string ModelId, int Ordinal);

/// <summary>
/// One step built from a Spire Codex journal line. Unlike .spgn records, card and creature references are
/// Spire Codex instance IDs, so the replayer resolves them against the live game when it performs the step.
/// </summary>
public sealed class CodexRecord : TapeRecord
{
    internal CodexRecord(int index, CodexLine line, CodexOp op) : base(index)
    {
        Line = line;
        Op = op;
        Floor = line.Int("floor");
    }

    /// <summary>The journal line this step was built from.</summary>
    public CodexLine Line { get; }
    public CodexOp Op { get; }
    public int? Floor { get; }

    /// <summary>Map coordinate as column and row, for map votes and room checkpoints.</summary>
    public (int Col, int Row)? Coord { get; init; }

    /// <summary>Event option key, rest option ID, reward kind, room type or note text.</summary>
    public string? Text { get; init; }

    /// <summary>Model ID with its category prefix: card, potion, relic, encounter or event.</summary>
    public string? Model { get; init; }

    /// <summary>Recorded option index for events, treasure picks and single choices.</summary>
    public int? OptionIndex { get; init; }

    /// <summary>Choice indexes into the options the game offers.</summary>
    public IReadOnlyList<int>? Indexes { get; init; }

    /// <summary>Card model IDs the recording expects at <see cref="Indexes"/>, or the cards to pick for <see cref="CodexOp.CardsById"/>.</summary>
    public IReadOnlyList<string>? CardIds { get; init; }

    /// <summary>Number of options the recording was offered.</summary>
    public int? OfferedCount { get; init; }

    public int? Upgrade { get; init; }

    /// <summary>Price paid for a shop purchase.</summary>
    public int? Price { get; init; }

    /// <summary>
    /// v9: the entry's <c>MerchantEntry.Id</c>. The game numbers a shop's entries in <c>MerchantInventory.AllEntries</c>
    /// order (character cards, colorless cards, relics, potions, Blitz entries, card removal).
    /// </summary>
    public uint? EntryId { get; init; }

    /// <summary>v9: the entry's class, for example <c>MerchantRelicEntry</c> or <c>BlitzMerchantRelicEntry</c>.</summary>
    public string? EntryClass { get; init; }

    /// <summary>
    /// v9: the entry's slot within its kind. Cards count character then colorless entries; Blitz entries count
    /// <c>BlitzEntries</c>. A card removal has none.
    /// </summary>
    public int? Slot { get; init; }

    /// <summary>The played card's position in the deck at combat start, when it came from the deck.</summary>
    public int? DeckIndex { get; init; }

    public CodexTarget? Target { get; init; }

    /// <summary>True when the potion or card targeted the player's own creature.</summary>
    public bool TargetsSelf { get; init; }

    public int? Turn { get; init; }

    /// <summary>
    /// On a combat end: the combat was won during a player turn, after that turn's last input, with no end_turn row.
    /// Either the last input won it, or the player ended the turn and end-of-turn effects won it (the journal writes
    /// end_turn after those effects). The replayer ends the turn itself if the game stays on the player's turn.
    /// </summary>
    public bool InPlayerTurn { get; init; }

    /// <summary>RNG counters by Spire Codex name (snake case, for example <c>monster_ai</c>).</summary>
    public IReadOnlyDictionary<string, long>? Rng { get; init; }

    /// <summary>CRC-32C of the deck as the journal last listed it (<see cref="DeckCrc"/>).</summary>
    public uint? DeckCrc { get; init; }

    public int? DeckCount { get; init; }

    public override string Describe()
    {
        string where = Floor is { } f ? $" f{f}" : "";
        string detail = Op switch
        {
            CodexOp.MapVote => $"to {Coord?.Col},{Coord?.Row}",
            CodexOp.RoomEnter => $"{Text} {Model}".Trim(),
            CodexOp.CombatStart => Model ?? "",
            CodexOp.TurnStart => Text ?? "",
            CodexOp.EventOption => Text ?? "",
            CodexOp.RestOption => Text ?? "",
            CodexOp.ClaimReward => $"{Text} {Model}".Trim(),
            CodexOp.TreasurePick => $"index {OptionIndex} {Model}",
            CodexOp.PlayCard => $"{Model}{(Upgrade > 0 ? "+" : "")}" + (Target is { } t ? $" -> {t.ModelId}#{t.Ordinal}" : ""),
            CodexOp.DiscardPotion => Model ?? "",
            CodexOp.ShopBuy => $"{Text} {Model ?? EntryClass}".Trim() + (Slot is { } slot ? $" slot {slot}" : "") + $" for {Price}",
            CodexOp.UsePotion => Model + (Target is { } pt ? $" -> {pt.ModelId}#{pt.Ordinal}" : TargetsSelf ? " -> self" : ""),
            CodexOp.EndTurn => $"turn {Turn}",
            CodexOp.CardReward or CodexOp.DeckSelect => $"[{string.Join(",", Indexes ?? Array.Empty<int>())}] {string.Join(",", CardIds ?? Array.Empty<string>())}",
            CodexOp.CardsById => string.Join(",", CardIds ?? Array.Empty<string>()),
            _ => Text ?? "",
        };
        return $"Codex {Op}{where} {detail}".TrimEnd() + $" (line {Line.Number})";
    }
}
