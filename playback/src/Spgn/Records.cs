namespace Spgn;

/// <summary>Record kinds (body key 0). Values follow Spirebird format 0.2.</summary>
public enum RecordKind
{
    Preamble = 0,
    Action = 1,
    Choice = 2,
    Boundary = 3,
    Session = 4,
    Aux = 5,
    Fault = 6,
    Checksum = 7,
    RewardClaim = 8,
    ShopBuy = 9,
    RestOption = 10,
    NetIdTable = 11,
    PlayResolved = 12,
    /// <summary>Extension of spgn-recorder: a network message from another player in a co-op run.</summary>
    NetMessage = 13,
    /// <summary>Cairn extension E14: a dev console command as the game ran it.</summary>
    ConsoleCommand = 15,
    /// <summary>Cairn extension E13 part E: the result of a screen a mod showed itself.</summary>
    ModChoice = 16,
    /// <summary>Cairn extension E14 part B: the game's answer to the console command before it.</summary>
    ConsoleResult = 17,
}

/// <summary>One body record. Subclasses expose typed fields for the known kinds.</summary>
public class TapeRecord
{
    protected TapeRecord(int index, int offset, CborMap raw)
    {
        Index = index;
        Offset = offset;
        Raw = raw;
        KindValue = raw.Int(0) ?? -1;
        Anchor = raw.Long(1) ?? -1;
    }

    /// <summary>A record that does not come from a .spgn body (for example one built from a Spire Codex journal).</summary>
    protected TapeRecord(int index)
    {
        Index = index;
        Offset = -1;
        Raw = new CborMap(new Dictionary<object, object?>());
        KindValue = -1;
        Anchor = -1;
    }

    /// <summary>Position of this record in the tape body (0-based).</summary>
    public int Index { get; }

    /// <summary>Byte offset of the record in the file, for diagnostics.</summary>
    public int Offset { get; }

    public CborMap Raw { get; }

    public int KindValue { get; }

    /// <summary>The kind, or null for a kind this reader does not know from the tape's producer (kind 13 is ours only).</summary>
    public RecordKind? Kind =>
        !Enum.IsDefined(typeof(RecordKind), KindValue) ? null
        : KindValue is (int)RecordKind.NetMessage or (int)RecordKind.ConsoleCommand or (int)RecordKind.ModChoice or (int)RecordKind.ConsoleResult && Producer != TapeProducer.Ours ? null
        : (RecordKind)KindValue;

    /// <summary>
    /// Who wrote the tape (header key 6). Numbers our recorder added (kind 13, boundary key 12, owner keys, aux and
    /// action extension keys) are read only when it is <see cref="TapeProducer.Ours"/>; otherwise they read as absent.
    /// </summary>
    public TapeProducer Producer { get; private set; } = TapeProducer.Unknown;

    /// <summary>True when the tape comes from our recorder, so its extension keys mean what our format says.</summary>
    protected bool Ours => Producer == TapeProducer.Ours;

    /// <summary>Spirebird's monotonically increasing anchor counter.</summary>
    public long Anchor { get; }

    public virtual string Describe() => $"{Kind?.ToString() ?? $"kind {KindValue}"}";

    public override string ToString() => $"#{Index} {Describe()}";

    internal static TapeRecord Create(int index, int offset, CborMap raw, TapeProducer producer)
    {
        var record = CreateRecord(index, offset, raw, producer);
        record.Producer = producer;
        return record;
    }

    private static TapeRecord CreateRecord(int index, int offset, CborMap raw, TapeProducer producer) => (RecordKind?)raw.Int(0) switch
    {
        RecordKind.Action => new ActionRecord(index, offset, raw),
        RecordKind.Choice => new ChoiceRecord(index, offset, raw),
        RecordKind.Boundary => new BoundaryRecord(index, offset, raw),
        RecordKind.Session => new SessionRecord(index, offset, raw),
        RecordKind.Aux => new AuxRecord(index, offset, raw),
        RecordKind.Fault => new FaultRecord(index, offset, raw),
        RecordKind.Checksum => new ChecksumRecord(index, offset, raw),
        RecordKind.RewardClaim => new RewardClaimRecord(index, offset, raw),
        RecordKind.ShopBuy => new ShopBuyRecord(index, offset, raw),
        RecordKind.RestOption => new RestOptionRecord(index, offset, raw),
        RecordKind.NetIdTable => new NetIdTableRecord(index, offset, raw),
        RecordKind.PlayResolved => new PlayResolvedRecord(index, offset, raw),
        // Kind 13 is ours; from another producer it is an unknown kind, kept as a plain record and skipped.
        RecordKind.NetMessage when producer == TapeProducer.Ours => new NetMessageRecord(index, offset, raw),
        RecordKind.ConsoleCommand when producer == TapeProducer.Ours => new ConsoleCommandRecord(index, offset, raw),
        RecordKind.ModChoice when producer == TapeProducer.Ours => new ModChoiceRecord(index, offset, raw),
        RecordKind.ConsoleResult when producer == TapeProducer.Ours => new ConsoleResultRecord(index, offset, raw),
        _ => new TapeRecord(index, offset, raw),
    };
}

/// <summary>
/// A game action as it started executing. <see cref="Payload"/> is the game's own <c>PacketWriter</c>
/// serialization of <c>action.ToNetAction()</c>; decode it against the tape's <see cref="NetIdTable"/>.
/// </summary>
public sealed class ActionRecord : TapeRecord
{
    internal ActionRecord(int index, int offset, CborMap raw) : base(index, offset, raw)
    {
        TypeId = raw.Int(2) ?? -1;
        Owner = (ulong)(raw.Long(3) ?? 0);
        Payload = raw.Bytes(4) ?? Array.Empty<byte>();
        TypeName = raw.String(5) ?? "";
    }

    /// <summary>The recording build's action type ID. IDs shift between builds; prefer <see cref="TypeName"/>.</summary>
    public int TypeId { get; }
    public ulong Owner { get; }
    public byte[] Payload { get; }
    /// <summary>The net action type name, e.g. <c>NetPlayCardAction</c>.</summary>
    public string TypeName { get; }
    /// <summary>The game's <c>GameAction.Id</c> (key 6; written by spgn-recorder, not by Spirebird).</summary>
    public long? GameActionId => Ours ? Raw.Long(6) : null;

    public override string Describe() => $"Action {TypeName} ({Payload.Length} bytes)";
}

/// <summary>A player choice result, serialized as the game's <c>NetPlayerChoiceResult</c>.</summary>
public sealed class ChoiceRecord : TapeRecord
{
    internal ChoiceRecord(int index, int offset, CborMap raw) : base(index, offset, raw)
    {
        ChoiceId = (uint)(raw.Long(2) ?? 0);
        Owner = (ulong)(raw.Long(3) ?? 0);
        Payload = raw.Bytes(4) ?? Array.Empty<byte>();
        ChoiceType = raw.Int(5) ?? -1;
        EventPage = raw.String(6);
    }

    public uint ChoiceId { get; }
    public ulong Owner { get; }
    public byte[] Payload { get; }
    /// <summary>The game's <c>PlayerChoiceType</c> value as recorded.</summary>
    public int ChoiceType { get; }
    public string? EventPage { get; }

    /// <summary>Choice indexes when the payload is an <c>Index</c> choice, otherwise null.</summary>
    public IReadOnlyList<int>? Indexes => NetChoiceDecoder.TryDecodeIndexes(Payload, out var list) ? list : null;

    public override string Describe() =>
        Indexes is { } idx ? $"Choice {ChoiceId} Index[{string.Join(",", idx)}]" : $"Choice {ChoiceId} type {ChoiceType} ({Payload.Length} bytes)";
}

public enum BoundaryType
{
    RunStart = 0,
    RoomEnter = 1,
    RoomExit = 2,
    ActEnter = 3,
    CombatStart = 4,
    CombatEnd = 5,
    TurnStart = 6,
    RunEnd = 7,
}

/// <summary>A run, room, act, combat or turn boundary, usually with RNG counters and a state anchor.</summary>
public sealed class BoundaryRecord : TapeRecord
{
    internal BoundaryRecord(int index, int offset, CborMap raw) : base(index, offset, raw)
    {
        TypeValue = raw.Int(2) ?? -1;
        RunRng = raw.Has(3) ? raw.LongMap(3) : null;
        if (raw.Map(4) is { } players)
        {
            PlayerRng = new Dictionary<ulong, Dictionary<int, long>>();
            foreach (var (k, _) in players.Raw)
                if (k is long id) PlayerRng[(ulong)id] = players.LongMap(id);
        }
        TotalFloor = raw.Int(5);
        ActIndex = raw.Int(6);
        Room = raw.String(7);
        Data = raw.String(8);
        State = raw.Map(9) is { } st ? new StateAnchor(st) : null;
        Event = raw.String(10);
        RestOptions = raw.Has(11) ? raw.Strings(11) : null;
        if (raw.Map(12) is { } states)
        {
            _playerStates = new Dictionary<ulong, StateAnchor>();
            foreach (var (k, _) in states.Raw)
                if (k is long id && states.Map(id) is { } st2) _playerStates[(ulong)id] = new StateAnchor(st2);
        }
    }

    public int TypeValue { get; }
    public BoundaryType? Type => Enum.IsDefined(typeof(BoundaryType), TypeValue) ? (BoundaryType)TypeValue : null;
    /// <summary>Counter per <c>RunRngType</c> value, when recorded.</summary>
    public Dictionary<int, long>? RunRng { get; }
    /// <summary>Counter per <c>PlayerRngType</c> value, keyed by player net ID, when recorded.</summary>
    public Dictionary<ulong, Dictionary<int, long>>? PlayerRng { get; }
    public int? TotalFloor { get; }
    public int? ActIndex { get; }
    /// <summary>Room class name such as <c>CombatRoom</c> or <c>EventRoom</c>.</summary>
    public string? Room { get; }
    /// <summary>Extra data such as the encounter ID.</summary>
    public string? Data { get; }
    public StateAnchor? State { get; }
    public string? Event { get; }
    public IReadOnlyList<string>? RestOptions { get; }
    /// <summary>
    /// State anchor per player, keyed by net ID (key 12; spgn-recorder extension, multiplayer runs only).
    /// <see cref="State"/> stays the local player's anchor.
    /// </summary>
    public Dictionary<ulong, StateAnchor>? PlayerStates => Ours ? _playerStates : null;
    private readonly Dictionary<ulong, StateAnchor>? _playerStates;

    public override string Describe()
    {
        var parts = new List<string> { $"Boundary {Type?.ToString() ?? TypeValue.ToString()}" };
        if (TotalFloor is { } f) parts.Add($"floor {f}");
        if (Room is { Length: > 0 } r) parts.Add(r);
        if (Data is { Length: > 0 } d) parts.Add(d);
        if (Event is { Length: > 0 } e) parts.Add(e);
        return string.Join(" ", parts);
    }
}

/// <summary>The recorded state at a boundary: HP, gold, deck checksum, potions and relics.</summary>
public sealed class StateAnchor
{
    public StateAnchor(CborMap raw)
    {
        Hp = raw.Int(1);
        MaxHp = raw.Int(2);
        Gold = raw.Int(3);
        DeckCrc = raw.Long(4) is { } c ? (uint)c : null;
        Potions = raw.Has(5) ? raw.Strings(5) : null;
        RelicCount = raw.Int(6);
        Relics = raw.Has(7) ? raw.Strings(7) : null;
    }

    public int? Hp { get; }
    public int? MaxHp { get; }
    public int? Gold { get; }
    /// <summary>CRC-32C of the sorted deck lines; see <see cref="DeckCrc"/>.</summary>
    public uint? DeckCrc { get; }
    public IReadOnlyList<string>? Potions { get; }
    public int? RelicCount { get; }
    public IReadOnlyList<string>? Relics { get; }
}

/// <summary>Marks a resumed play session after save and exit.</summary>
public sealed class SessionRecord : TapeRecord
{
    internal SessionRecord(int index, int offset, CborMap raw) : base(index, offset, raw)
    {
        ResumedAtUnix = raw.Long(2) ?? 0;
        RunRng = raw.LongMap(3);
    }

    /// <summary>Cairn extension E9 (key 20): each player's unlocks as the resumed save holds them. Empty without it.</summary>
    public IReadOnlyDictionary<ulong, TapePlayerUnlocks> PlayerUnlocks =>
        Ours ? TapePlayerUnlocks.ReadMap(Raw.Map(20)) : new Dictionary<ulong, TapePlayerUnlocks>();

    /// <summary>Cairn extension E19 (key 10): the resumed run's act model IDs in act order. Null without it.</summary>
    public IReadOnlyList<string>? Acts => Ours && Raw.List(10) != null ? Raw.Strings(10) : null;

    /// <summary>Unix time of the resume (key 2). Anchors restart at 1 after this record.</summary>
    public long ResumedAtUnix { get; }
    public Dictionary<int, long> RunRng { get; }

    public override string Describe() => $"Session resumed at {DateTimeOffset.FromUnixTimeSeconds(ResumedAtUnix):u} (save and exit)";
}

/// <summary>An out-of-combat decision the action stream misses, such as <c>event_option</c>.</summary>
public sealed class AuxRecord : TapeRecord
{
    public const string RestOption = "rest_option";
    public const string HookAction = "hook_action";
    public const string EventOption = "event_option";
    public const string TreasureRelic = "treasure_relic";
    public const string ShopPurchase = "shop_purchase";
    public const string RewardObtained = "reward_obtained";
    public const string RewardSkipped = "reward_skipped";
    public const string CrystalSphereBoard = "crystal_sphere_board";
    public const string CrystalSphereClick = "crystal_sphere_click";
    public const string CardSelect = "card_select";
    /// <summary>spgn-recorder extension: a game action resumed after a player choice; <see cref="GameActionId"/> names it.</summary>
    public const string ActionResumed = "action_resumed";
    /// <summary>
    /// Cairn extension E18: an action the game enqueued, and so gave an ID (<see cref="GameActionId"/>), then cancelled
    /// before it ran. Its ID is on no other record.
    /// </summary>
    public const string ActionCancelled = "action_cancelled";

    internal AuxRecord(int index, int offset, CborMap raw) : base(index, offset, raw)
    {
        AuxType = raw.String(2) ?? "";
        Owner = (ulong)(raw.Long(3) ?? 0);
        Data = raw.Get(4);
        OptionIndex = raw.Int(5);
        Data2 = raw.Get(6);
        Gold = raw.Int(7);
    }

    /// <summary>The game's <c>GameAction.Id</c> for <c>hook_action</c> and <c>action_resumed</c> (key 8, spgn-recorder extension).</summary>
    public long? GameActionId => Ours ? Raw.Long(8) : null;
    /// <summary>The hook ID of a <c>hook_action</c> (<c>GenericHookGameAction.HookId</c>, key 9, spgn-recorder extension).</summary>
    public long? HookId => Ours ? Raw.Long(9) : null;
    /// <summary>The <c>GameActionType</c> name of a <c>hook_action</c> (key 10, spgn-recorder extension).</summary>
    public string? ActionType => Ours ? Raw.String(10) : null;

    public string AuxType { get; }
    public ulong Owner { get; }
    public object? Data { get; }
    public int? OptionIndex { get; }
    public object? Data2 { get; }
    public int? Gold { get; }

    public string? DataText => Data as string;
    public string? Data2Text => Data2 as string;

    public override string Describe()
    {
        string detail = AuxType switch
        {
            EventOption => $"{DataText} option {OptionIndex} {Data2Text}",
            _ => $"{Format(Data)} {Format(Data2)}".Trim(),
        };
        return $"Aux {AuxType} {detail}".Trim();
    }

    private static string Format(object? o) => o switch
    {
        null => "",
        string s => s.Length > 80 ? s[..80] + "…" : s,
        List<object?> l => "[" + string.Join(",", l.Take(12).Select(Format)) + (l.Count > 12 ? ",…" : "") + "]",
        _ => o.ToString() ?? "",
    };
}

public sealed class FaultRecord : TapeRecord
{
    internal FaultRecord(int index, int offset, CborMap raw) : base(index, offset, raw) => Message = raw.String(2) ?? "";

    public string Message { get; }

    public override string Describe() => $"Fault: {Message}";
}

/// <summary>The game's <c>ChecksumTracker</c> value after an action, optionally with the full combat state.</summary>
public sealed class ChecksumRecord : TapeRecord
{
    internal ChecksumRecord(int index, int offset, CborMap raw) : base(index, offset, raw)
    {
        ChecksumId = (uint)(raw.Long(2) ?? 0);
        Value = (uint)(raw.Long(3) ?? 0);
        Context = raw.String(4);
        StateBase64 = raw.String(5);
        StateText = raw.String(6);
    }

    public uint ChecksumId { get; }
    public uint Value { get; }
    public string? Context { get; }
    /// <summary>Base64 <c>NetFullCombatState</c>, when recorded.</summary>
    public string? StateBase64 { get; }
    /// <summary>Readable dump of the same state, when recorded.</summary>
    public string? StateText { get; }

    public override string Describe() => $"Checksum {ChecksumId} = {Value}" + (Context is { Length: > 0 } c ? $" ({c})" : "");
}

public enum RewardType
{
    None = 0,
    Card = 1,
    Gold = 2,
    Potion = 3,
    Relic = 4,
    RemoveCard = 5,
    SpecialCard = 6,
}

public sealed class RewardClaimRecord : TapeRecord
{
    internal RewardClaimRecord(int index, int offset, CborMap raw) : base(index, offset, raw)
    {
        SetIndex = raw.Int(2) ?? 0;
        Type = (RewardType)(raw.Int(3) ?? 0);
        Model = raw.String(4);
        Upgraded = raw.Bool(5) ?? false;
        Skipped = raw.Bool(6) ?? false;
        Gold = raw.Int(7);
        DeckIndices = raw.List(8)?.OfType<long>().Select(l => (int)l).ToList();
    }

    /// <summary>The reward owner's net ID (key 9, spgn-recorder extension). Null on tapes without it.</summary>
    public ulong? Owner => Ours && Raw.Long(9) is { } o ? (ulong)o : null;
    public int SetIndex { get; }
    public RewardType Type { get; }
    public string? Model { get; }
    public bool Upgraded { get; }
    public bool Skipped { get; }
    public int? Gold { get; }
    public IReadOnlyList<int>? DeckIndices { get; }

    public override string Describe() =>
        $"RewardClaim set {SetIndex} {Type}" + (Model != null ? $" {Model}" : "") + (Skipped ? " skipped" : "") + (Gold is { } g ? $" {g} gold" : "");
}

public enum ShopEntryKind
{
    CharacterCard = 0,
    ColorlessCard = 1,
    Relic = 2,
    Potion = 3,
    CardRemoval = 4,
}

public sealed class ShopBuyRecord : TapeRecord
{
    internal ShopBuyRecord(int index, int offset, CborMap raw) : base(index, offset, raw)
    {
        EntryKind = (ShopEntryKind)(raw.Int(2) ?? 0);
        Slot = raw.Int(3) ?? -1;
        Model = raw.String(4);
        Price = raw.Int(5);
        Upgraded = raw.Bool(6) ?? false;
        DeckIndices = raw.List(7)?.OfType<long>().Select(l => (int)l).ToList();
    }

    /// <summary>The buyer's net ID (key 8, spgn-recorder extension). Null on tapes without it.</summary>
    public ulong? Owner => Ours && Raw.Long(8) is { } o ? (ulong)o : null;
    /// <summary>
    /// The entry's <c>MerchantEntry.Id</c> in the buyer's own shop (key 9). Only on a tape translated from a Spire Codex
    /// journal, whose <c>buy</c> rows name the entry but not whether a card is a colorless one.
    /// </summary>
    public uint? EntryId => Ours && Raw.Long(9) is { } e and >= 0 and <= uint.MaxValue ? (uint)e : null;
    public ShopEntryKind EntryKind { get; }
    public int Slot { get; }
    public string? Model { get; }
    public int? Price { get; }
    public bool Upgraded { get; }
    public IReadOnlyList<int>? DeckIndices { get; }

    public override string Describe() => $"ShopBuy {EntryKind} slot {Slot} {Model} for {Price}";
}

public sealed class RestOptionRecord : TapeRecord
{
    internal RestOptionRecord(int index, int offset, CborMap raw) : base(index, offset, raw)
    {
        Option = raw.String(2) ?? "";
        DeckIndices = raw.List(3)?.OfType<long>().Select(l => (int)l).ToList();
        Success = raw.Bool(4);
    }

    /// <summary>The player's net ID (key 5, spgn-recorder extension). Null on tapes without it.</summary>
    public ulong? Owner => Ours && Raw.Long(5) is { } o ? (ulong)o : null;

    /// <summary>HEAL, SMITH, DIG, LIFT, COOK, CLONE, KINDLE, HATCH or MEND.</summary>
    public string Option { get; }
    public IReadOnlyList<int>? DeckIndices { get; }
    public bool? Success { get; }

    public override string Describe() => $"RestOption {Option}" + (DeckIndices is { Count: > 0 } d ? $" deck[{string.Join(",", d)}]" : "");
}

public sealed class NetIdTableRecord : TapeRecord
{
    internal NetIdTableRecord(int index, int offset, CborMap raw) : base(index, offset, raw)
    {
        Text = raw.String(2) ?? "";
        Table = NetIdTable.Parse(Text);
    }

    public string Text { get; }
    public NetIdTable Table { get; }

    public override string Describe() => $"NetIdTable ({Table.Entries.Count} entries, {Table.Categories.Count} categories)";
}

public sealed class PlayResolvedRecord : TapeRecord
{
    internal PlayResolvedRecord(int index, int offset, CborMap raw) : base(index, offset, raw)
    {
        CardIndex = raw.Int(2);
        Model = raw.String(3);
    }

    public int? CardIndex { get; }
    public string? Model { get; }

    public override string Describe() => $"PlayResolved card {CardIndex} = {Model}";
}

/// <summary>
/// spgn-recorder extension (kind 13): a network message from another player, recorded when the game hands it to its
/// handlers (<c>RunLocationTargetedMessageBuffer.CallHandlersOfType</c>). This is how a co-op teammate's out-of-combat
/// decisions reach the local game: reward picks and skips, shop purchases, event options and votes, rest-site skips,
/// chest openings. <see cref="Payload"/> is the message's own <c>PacketWriter</c> serialization, without the message
/// bus header (type byte and sender). Every kind-13 record is a teammate's: the local player's own messages never pass
/// through that buffer. Format from spgn-recorder's <c>docs/FORMAT.md</c> ("Co-op"); reader ported from its 386346d.
/// </summary>
public sealed class NetMessageRecord : TapeRecord
{
    internal NetMessageRecord(int index, int offset, CborMap raw) : base(index, offset, raw)
    {
        Sender = (ulong)(raw.Long(2) ?? 0);
        TypeName = raw.String(3) ?? "";
        Payload = raw.Bytes(4) ?? Array.Empty<byte>();
        TypeId = raw.Int(5) ?? -1;
        Deferred = raw.Bool(6) ?? false;
        Mod = raw.String(7);
        BeforeRun = raw.Bool(8) ?? false;
    }

    /// <summary>The net ID of the player the message came from.</summary>
    public ulong Sender { get; }
    /// <summary>The message class name, e.g. <c>RewardSelectedMessage</c>.</summary>
    public string TypeName { get; }
    public byte[] Payload { get; }
    /// <summary>The recording build's message type ID. IDs shift between builds; prefer <see cref="TypeName"/>.</summary>
    public int TypeId { get; }
    /// <summary>True when the game held the message until the local player reached the message's location.</summary>
    public bool Deferred { get; }
    /// <summary>
    /// Cairn E1 key 7: the manifest ID of the mod that declares the message type (<c>""</c> when no loaded mod owned
    /// it); null for the game's own messages.
    /// </summary>
    public string? Mod { get; }
    /// <summary>Cairn E1 key 8: the game handed the message to its handlers before the run started.</summary>
    public bool BeforeRun { get; }

    public override string Describe() => $"NetMessage {TypeName} ({Payload.Length} bytes)"
        + (Mod != null ? $" from mod {(Mod.Length > 0 ? Mod : "(unknown)")}" : "")
        + (Deferred ? " deferred" : "") + (BeforeRun ? " before the run" : "");
}
