using System.Reflection;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using Spgn;

namespace CairnPlayback;

/// <summary>
/// Temporarily replaces the game's content-ID vocabulary (<see cref="ModelIdSerializationCache"/>) with a
/// tape's own table, so the game's <see cref="PacketReader"/> maps net IDs to the names the recording build used.
/// Use it only synchronously on one thread; the original lists and bit widths are restored on dispose.
/// Property names are not on tapes, so the property table is left as the running game's.
/// </summary>
internal sealed class TapeIdScope : IDisposable
{
    private const BindingFlags StaticAny = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
    private static readonly Type CacheType = typeof(ModelIdSerializationCache);

    private readonly List<string> _categories;
    private readonly List<string> _entries;
    private readonly List<string> _epochs;
    private readonly string[] _savedCategories;
    private readonly string[] _savedEntries;
    private readonly string[] _savedEpochs;
    private readonly int _savedCategoryBits, _savedEntryBits, _savedEpochBits;
    private readonly bool _savedInitialized;
    private bool _disposed;

    public TapeIdScope(NetIdTable table)
    {
        _categories = Field<List<string>>("_netIdToCategoryNameMap");
        _entries = Field<List<string>>("_netIdToEntryNameMap");
        _epochs = Field<List<string>>("_netIdToEpochNameMap");
        _savedCategories = _categories.ToArray();
        _savedEntries = _entries.ToArray();
        _savedEpochs = _epochs.ToArray();
        _savedCategoryBits = ModelIdSerializationCache.CategoryIdBitSize;
        _savedEntryBits = ModelIdSerializationCache.EntryIdBitSize;
        _savedEpochBits = ModelIdSerializationCache.EpochIdBitSize;
        _savedInitialized = (bool)CacheType.GetField("_initialized", StaticAny)!.GetValue(null)!;

        Replace(_categories, table.Categories);
        Replace(_entries, table.Entries);
        Replace(_epochs, table.Epochs);
        SetBits(nameof(ModelIdSerializationCache.CategoryIdBitSize), table.CategoryIdBits);
        SetBits(nameof(ModelIdSerializationCache.EntryIdBitSize), table.EntryIdBits);
        SetBits(nameof(ModelIdSerializationCache.EpochIdBitSize), table.EpochIdBits);
        CacheType.GetField("_initialized", StaticAny)!.SetValue(null, true);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Replace(_categories, _savedCategories);
        Replace(_entries, _savedEntries);
        Replace(_epochs, _savedEpochs);
        SetBits(nameof(ModelIdSerializationCache.CategoryIdBitSize), _savedCategoryBits);
        SetBits(nameof(ModelIdSerializationCache.EntryIdBitSize), _savedEntryBits);
        SetBits(nameof(ModelIdSerializationCache.EpochIdBitSize), _savedEpochBits);
        CacheType.GetField("_initialized", StaticAny)!.SetValue(null, _savedInitialized);
    }

    private static T Field<T>(string name) =>
        (T)(CacheType.GetField(name, StaticAny)?.GetValue(null)
            ?? throw new MissingFieldException(CacheType.FullName, name));

    private static void Replace(List<string> target, IEnumerable<string> values)
    {
        target.Clear();
        target.AddRange(values);
    }

    private static void SetBits(string property, int value)
    {
        var setter = CacheType.GetProperty(property, StaticAny)?.GetSetMethod(nonPublic: true)
            ?? throw new MissingMethodException(CacheType.FullName, property + ".set");
        setter.Invoke(null, new object[] { value });
    }
}

/// <summary>An action record decoded into the running game's <see cref="INetAction"/> type.</summary>
internal sealed class DecodedAction
{
    public required ActionRecord Record { get; init; }
    public INetAction? Action { get; init; }
    public string? Error { get; init; }
    /// <summary>Unread bits after decoding; 8 or more suggests the payload layout changed between builds.</summary>
    public int LeftoverBits { get; init; }
    public bool Ok => Action != null && Error == null;
}

/// <summary>A teammate's network message (kind 13) decoded into the running game's <see cref="INetMessage"/> type.</summary>
internal sealed class DecodedMessage
{
    public required NetMessageRecord Record { get; init; }
    public INetMessage? Message { get; init; }
    public string? Error { get; init; }
    /// <summary>Unread bits after decoding; 8 or more suggests the payload layout changed between builds.</summary>
    public int LeftoverBits { get; init; }
    public bool Ok => Message != null && Error == null;
}

internal sealed class DecodedChoice
{
    public required ChoiceRecord Record { get; init; }
    public NetPlayerChoiceResult? Result { get; init; }
    public string? Error { get; init; }
    public bool Ok => Result.HasValue && Error == null;
}

/// <summary>Decodes action and choice payloads with the game's own serializers.</summary>
internal static class TapeDecoder
{
    private static Dictionary<string, Type>? _actionTypesByName;

    /// <summary>Net action types by name. Tape type IDs shift between builds, names do not.</summary>
    public static IReadOnlyDictionary<string, Type> ActionTypesByName =>
        _actionTypesByName ??= INetActionSubtypes.All
            .Concat(SafeModSubtypes())
            .GroupBy(t => t.Name)
            .ToDictionary(g => g.Key, g => g.First());

    private static IEnumerable<Type> SafeModSubtypes()
    {
        try { return ReflectionHelper.GetSubtypesInMods<INetAction>(); }
        catch { return Array.Empty<Type>(); }
    }

    public static (List<DecodedAction> Actions, List<DecodedChoice> Choices) DecodeAll(SpgnTape tape)
    {
        var actions = new List<DecodedAction>();
        var choices = new List<DecodedChoice>();
        if (tape.JournalLines != null)
        {
            // A Spire Codex co-op journal translated into a tape: the payloads are the journal's JSON.
            foreach (var record in tape.Records)
            {
                if (record is ActionRecord a) actions.Add(JournalDecoder.DecodeAction(tape, a));
                else if (record is ChoiceRecord c) choices.Add(JournalDecoder.DecodeChoice(tape, c));
            }
            return (actions, choices);
        }
        if (tape.NetIds == null)
            throw new InvalidDataException("The tape has no net-ID table (record kind 11), so its payloads cannot be decoded.");
        using (new TapeIdScope(tape.NetIds))
        {
            foreach (var record in tape.Records)
            {
                if (record is ActionRecord a) actions.Add(DecodeAction(a));
                else if (record is ChoiceRecord c) choices.Add(DecodeChoice(c));
            }
        }
        return (actions, choices);
    }

    private static Dictionary<string, Type>? _messageTypesByName;

    /// <summary>Net message types by name (the game's and loaded mods'). Message type IDs shift between builds, names do not.</summary>
    public static IReadOnlyDictionary<string, Type> MessageTypesByName =>
        _messageTypesByName ??= typeof(INetMessage).Assembly.GetTypes()
            .Concat(SafeModMessageTypes())
            .Where(t => !t.IsAbstract && !t.IsInterface && typeof(INetMessage).IsAssignableFrom(t))
            .GroupBy(t => t.Name)
            .ToDictionary(g => g.Key, g => g.First());

    private static IEnumerable<Type> SafeModMessageTypes()
    {
        try { return ReflectionHelper.GetSubtypesInMods<INetMessage>(); }
        catch { return Array.Empty<Type>(); }
    }

    /// <summary>Decodes every teammate message (kind 13) on a co-op tape with the game's own message types.</summary>
    public static List<DecodedMessage> DecodeMessages(SpgnTape tape)
    {
        var messages = new List<DecodedMessage>();
        if (tape.JournalLines != null)
            return tape.Records.OfType<NetMessageRecord>().Select(m => JournalDecoder.DecodeMessage(tape, m)).ToList();
        if (tape.NetIds == null)
            throw new InvalidDataException("The tape has no net-ID table (record kind 11), so its payloads cannot be decoded.");
        using (new TapeIdScope(tape.NetIds))
            foreach (var record in tape.Records.OfType<NetMessageRecord>())
                messages.Add(DecodeMessage(record));
        return messages;
    }

    private static Dictionary<(string Mod, string Name), Type>? _modMessageTypes;

    /// <summary>Loaded mods' net message types by owning mod's manifest ID and class name (Cairn E1 key 7).</summary>
    private static IReadOnlyDictionary<(string Mod, string Name), Type> ModMessageTypes
    {
        get
        {
            if (_modMessageTypes != null) return _modMessageTypes;
            var types = new Dictionary<(string, string), Type>();
            foreach (var t in SafeModMessageTypes())
            {
                if (t.IsAbstract || t.IsInterface) continue;
                string? mod = null;
                try { mod = AssemblyInfo.ModForType(t, out _)?.manifest?.id; }
                catch { /* not in the game's map */ }
                if (mod != null) types.TryAdd((mod, t.Name), t);
            }
            return _modMessageTypes = types;
        }
    }

    /// <summary>
    /// The running game's type for a kind-13 record: for a mod's message (key 7) the named mod's type of that name
    /// first, so two mods' classes of the same name do not clash; otherwise by name alone.
    /// </summary>
    public static Type? MessageType(NetMessageRecord record)
    {
        if (!string.IsNullOrEmpty(record.Mod) && ModMessageTypes.TryGetValue((record.Mod, record.TypeName), out var own)) return own;
        return MessageTypesByName.GetValueOrDefault(record.TypeName);
    }

    /// <summary>Decodes one message. Call inside a <see cref="TapeIdScope"/>.</summary>
    public static DecodedMessage DecodeMessage(NetMessageRecord record)
    {
        if (MessageType(record) is not { } type)
            return new DecodedMessage
            {
                Record = record,
                Error = record.Mod is { Length: > 0 } mod
                    ? $"No loaded mod declares message type {record.TypeName} (recorded from mod {mod}; is it loaded?)."
                    : $"This game build has no message type {record.TypeName}.",
            };
        try
        {
            var message = (INetMessage)Activator.CreateInstance(type)!;
            var reader = new PacketReader();
            reader.Reset(record.Payload);
            message.Deserialize(reader);
            int leftover = record.Payload.Length * 8 - reader.BitPosition;
            return new DecodedMessage
            {
                Record = record,
                Message = message,
                LeftoverBits = leftover,
                Error = leftover < 0 ? $"Read {-leftover} bits past the end of the payload." : null,
            };
        }
        catch (Exception ex)
        {
            return new DecodedMessage { Record = record, Error = $"{ex.GetType().Name}: {ex.Message}" };
        }
    }

    /// <summary>Decodes one action. Call inside a <see cref="TapeIdScope"/>.</summary>
    public static DecodedAction DecodeAction(ActionRecord record)
    {
        if (!ActionTypesByName.TryGetValue(record.TypeName, out var type))
            return new DecodedAction { Record = record, Error = $"This game build has no action type {record.TypeName}." };
        try
        {
            var action = (INetAction)Activator.CreateInstance(type)!;
            var reader = new PacketReader();
            reader.Reset(record.Payload);
            action.Deserialize(reader);
            int leftover = record.Payload.Length * 8 - reader.BitPosition;
            return new DecodedAction
            {
                Record = record,
                Action = action,
                LeftoverBits = leftover,
                Error = leftover < 0 ? $"Read {-leftover} bits past the end of the payload." : null,
            };
        }
        catch (Exception ex)
        {
            if (type == typeof(NetPickRelicAction) && DecodeLegacyPickRelic(record) is { } legacy) return legacy;
            return new DecodedAction { Record = record, Error = $"{ex.GetType().Name}: {ex.Message}" };
        }
    }

    /// <summary>
    /// v0.114 added <c>roundIndex</c> (8 bits) after the optional relic index, for Blitz treasure rooms, which now
    /// have two pick rounds. Tapes from earlier builds have only the index. The round is set to 0 here; the replayer
    /// replaces it with the live round when it enqueues the pick (<see cref="TreasureRound"/>).
    /// </summary>
    private static DecodedAction? DecodeLegacyPickRelic(ActionRecord record)
    {
        try
        {
            var reader = new PacketReader();
            reader.Reset(record.Payload);
            int? index = reader.ReadBool() ? reader.ReadInt(8) : null;
            int leftover = record.Payload.Length * 8 - reader.BitPosition;
            if (leftover < 0 || leftover >= 8) return null;
            return new DecodedAction { Record = record, Action = new NetPickRelicAction { relicIndex = index }, LeftoverBits = leftover };
        }
        catch { return null; }
    }

    private static readonly FieldInfo? CurrentRoundField =
        typeof(MegaCrit.Sts2.Core.Multiplayer.Game.TreasureRoomRelicSynchronizer).GetField("_currentRound", BindingFlags.Instance | BindingFlags.NonPublic);

    /// <summary>
    /// The treasure room's current pick round (0, or 1 for a Blitz chest's second pick). The game discards a pick
    /// cast for an earlier round and buffers one for a later round, so the replayer always picks for the live round.
    /// </summary>
    public static int TreasureRound()
    {
        try { return CurrentRoundField?.GetValue(MegaCrit.Sts2.Core.Runs.RunManager.Instance.TreasureRoomRelicSynchronizer) as int? ?? 0; }
        catch { return 0; }
    }

    /// <summary>Decodes one choice. Call inside a <see cref="TapeIdScope"/>.</summary>
    public static DecodedChoice DecodeChoice(ChoiceRecord record)
    {
        try
        {
            var reader = new PacketReader();
            reader.Reset(record.Payload);
            var result = new NetPlayerChoiceResult();
            result.Deserialize(reader);
            int leftover = record.Payload.Length * 8 - reader.BitPosition;
            return new DecodedChoice
            {
                Record = record,
                Result = result,
                Error = leftover < 0 ? $"Read {-leftover} bits past the end of the payload." : null,
            };
        }
        catch (Exception ex)
        {
            return new DecodedChoice { Record = record, Error = $"{ex.GetType().Name}: {ex.Message}" };
        }
    }
}
