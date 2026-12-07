using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Saves.Runs;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;
using Spgn;
using Spgn.Codex;

namespace CairnPlayback;

/// <summary>
/// Builds the game's net actions, choice results and messages from a Spire Codex v10 co-op journal's JSON, for a
/// journal translated into a tape (<see cref="CodexCoopTape"/>). The journal writes each object's fields under their
/// snake_case names with the game's values (Spire Codex replay journal v10, "Action stream"), so the objects are
/// filled by reflection over the game's own types:
/// <list type="bullet">
/// <item>Player net IDs (<c>ulong</c>) are written as slots under a <c>_slot</c> key (<c>targetPlayerId</c> →
/// <c>target_player_slot</c>) and become the translated tape's net IDs.</item>
/// <item>A <c>ModelId</c> is <c>"CATEGORY.ENTRY"</c>; enums are their names (a message's in snake_case).</item>
/// <item>A <c>NetCombatCard</c> is <c>{combat_card_index}</c>, a <c>NetDeckCard</c> <c>{deck_index}</c>, a canonical
/// <c>CardModel</c> <c>{model_id}</c>. Mutable cards (<c>SerializableCard</c>) are not written in full: refused.</item>
/// <item>A message's run location is <c>"act_index:col,row:room_id"</c>, an absent part empty.</item>
/// </list>
/// </summary>
internal static class JournalDecoder
{
    /// <summary>Message fields the journal names after what they mean rather than the game's field name.</summary>
    private static readonly Dictionary<(string Type, string Field), string> MessageAliases = new()
    {
        [("MerchantEntryPurchasedMessage", "id")] = "entry_id",
        [("OptionIndexChosenMessage", "type")] = "option_type",
    };

    public static DecodedAction DecodeAction(SpgnTape tape, ActionRecord record)
    {
        if (!TapeDecoder.ActionTypesByName.TryGetValue(record.TypeName, out var type))
            return new DecodedAction { Record = record, Error = $"This game build has no action type {record.TypeName}." };
        try
        {
            var line = Line(tape, record);
            if (!line.Json.TryGetProperty("args", out var args) || args.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException($"journal {line} has no args.");
            return new DecodedAction { Record = record, Action = (INetAction)Build(type, args, tape, null) };
        }
        catch (Exception ex)
        {
            return new DecodedAction { Record = record, Error = $"{ex.GetType().Name}: {ex.Message}" };
        }
    }

    public static DecodedChoice DecodeChoice(SpgnTape tape, ChoiceRecord record)
    {
        try
        {
            var line = Line(tape, record);
            if (!line.Json.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException($"journal {line} has no result.");
            return new DecodedChoice { Record = record, Result = (NetPlayerChoiceResult)Build(typeof(NetPlayerChoiceResult), result, tape, null) };
        }
        catch (Exception ex)
        {
            return new DecodedChoice { Record = record, Error = $"{ex.GetType().Name}: {ex.Message}" };
        }
    }

    public static DecodedMessage DecodeMessage(SpgnTape tape, NetMessageRecord record)
    {
        if (!TapeDecoder.MessageTypesByName.TryGetValue(record.TypeName, out var type))
            return new DecodedMessage { Record = record, Error = $"This game build has no message type {record.TypeName}." };
        try
        {
            // A peer_msg row writes the message's fields on the row itself.
            return new DecodedMessage { Record = record, Message = (INetMessage)Build(type, Line(tape, record).Json, tape, type.Name) };
        }
        catch (Exception ex)
        {
            return new DecodedMessage { Record = record, Error = $"{ex.GetType().Name}: {ex.Message}" };
        }
    }

    private static CodexLine Line(SpgnTape tape, TapeRecord record) =>
        tape.JournalLines != null && tape.JournalLines.TryGetValue(record.Index, out var line)
            ? line : throw new InvalidDataException($"record {record.Index} has no journal line.");

    /// <summary>An object of <paramref name="type"/> from a JSON object, its fields by snake_case name.</summary>
    private static object Build(Type type, JsonElement json, SpgnTape tape, string? messageType)
    {
        if (type == typeof(NetCombatCard))
            return NetCombatCard.ForTesting(Uint(Required(json, "combat_card_index")));
        if (type == typeof(NetDeckCard))
        {
            object card = new NetDeckCard();
            SetProperty(card, nameof(NetDeckCard.DeckIndex), Uint(Required(json, "deck_index")));
            return card;
        }
        if (type == typeof(CardModel))
        {
            var id = ModelId.Deserialize(Required(json, "model_id").GetString()!);
            return ModelDb.GetById<CardModel>(id);
        }
        if (type == typeof(SerializableCard))
            throw new NotSupportedException("the journal does not write a mutable card in full (mutable_cards).");

        object result = type.IsValueType ? Activator.CreateInstance(type)! : CreateClass(type);
        foreach (var (member, memberType) in Members(type))
        {
            string key = KeyOf(member.Name, memberType);
            if (messageType != null && MessageAliases.TryGetValue((messageType, member.Name), out var alias)) key = alias;
            if (!json.TryGetProperty(key, out var value) || value.ValueKind == JsonValueKind.Null)
            {
                // The journal leaves out what is null; anything else it always writes.
                if (Nullable.GetUnderlyingType(memberType) == null && memberType.IsValueType)
                    throw new InvalidDataException($"{type.Name}.{member.Name} ({key}) is missing.");
                continue;
            }
            Set(result, member, Value(memberType, value, tape, messageType));
        }
        return result;
    }

    private static object CreateClass(Type type)
    {
        var ctor = type.GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, Type.EmptyTypes);
        return ctor != null ? ctor.Invoke(null) : RuntimeHelpers.GetUninitializedObject(type);
    }

    private static object? Value(Type type, JsonElement value, SpgnTape tape, string? messageType)
    {
        if (Nullable.GetUnderlyingType(type) is { } inner) return Value(inner, value, tape, messageType);
        if (type == typeof(ulong)) return Player(tape, value.GetInt32());
        if (type == typeof(int)) return value.GetInt32();
        if (type == typeof(uint)) return Uint(value);
        if (type == typeof(long)) return value.GetInt64();
        if (type == typeof(short)) return value.GetInt16();
        if (type == typeof(ushort)) return value.GetUInt16();
        if (type == typeof(byte)) return value.GetByte();
        if (type == typeof(bool)) return value.GetBoolean();
        if (type == typeof(float)) return value.GetSingle();
        if (type == typeof(double)) return value.GetDouble();
        if (type == typeof(string)) return value.GetString();
        if (type.IsEnum) return Enum(type, value.GetString()!);
        if (type == typeof(ModelId)) return ModelId.Deserialize(value.GetString()!);
        if (type == typeof(RunLocation)) return Location(value.GetString()!);
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>))
        {
            var element = type.GetGenericArguments()[0];
            var list = (System.Collections.IList)Activator.CreateInstance(type)!;
            foreach (var item in value.EnumerateArray()) list.Add(Value(element, item, tape, messageType));
            return list;
        }
        if (value.ValueKind == JsonValueKind.Object) return Build(type, value, tape, null);
        throw new InvalidDataException($"cannot read a {type.Name} from {value.ValueKind}.");
    }

    /// <summary>The translated tape's net ID of a slot.</summary>
    private static ulong Player(SpgnTape tape, int slot) =>
        slot >= 0 && slot < tape.PlayerIds.Count ? tape.PlayerIds[slot] : throw new InvalidDataException($"no player in slot {slot}.");

    private static uint Uint(JsonElement value) => value.GetUInt32();

    private static JsonElement Required(JsonElement json, string key) =>
        json.TryGetProperty(key, out var v) && v.ValueKind != JsonValueKind.Null ? v : throw new InvalidDataException($"{key} is missing.");

    /// <summary>An enum value by name: the game's own (<c>CombatCard</c>) or snake_case (<c>rest_site</c>).</summary>
    private static object Enum(Type type, string name)
    {
        string flat = name.Replace("_", "");
        foreach (string n in System.Enum.GetNames(type))
            if (string.Equals(n, flat, StringComparison.OrdinalIgnoreCase)) return System.Enum.Parse(type, n);
        throw new InvalidDataException($"{type.Name} has no value {name}.");
    }

    /// <summary><c>"act_index:col,row:room_id"</c>, an absent part empty (<c>"0:3,0:"</c>, <c>"1::"</c>).</summary>
    internal static RunLocation Location(string text)
    {
        var parts = text.Split(':');
        if (parts.Length != 3 || !int.TryParse(parts[0], out int act)) throw new InvalidDataException($"bad location {text}.");
        MapCoord? coord = null;
        if (parts[1].Length > 0)
        {
            var xy = parts[1].Split(',');
            if (xy.Length != 2 || !int.TryParse(xy[0], out int col) || !int.TryParse(xy[1], out int row)) throw new InvalidDataException($"bad location {text}.");
            coord = new MapCoord { col = col, row = row };
        }
        int? room = parts[2].Length > 0 && int.TryParse(parts[2], out int r) ? r : null;
        return new RunLocation(act, coord, room);
    }

    /// <summary>Public fields and properties with a setter (any visibility), the members a net object serializes.</summary>
    private static IEnumerable<(MemberInfo Member, Type Type)> Members(Type type)
    {
        foreach (var f in type.GetFields(BindingFlags.Public | BindingFlags.Instance))
            yield return (f, f.FieldType);
        foreach (var p in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            if (p.GetIndexParameters().Length == 0 && p.GetSetMethod(nonPublic: true) != null)
                yield return (p, p.PropertyType);
    }

    /// <summary>The journal's key for a member: snake_case, and a player ID under <c>_slot</c> (<c>targetPlayerId</c> → <c>target_player_slot</c>).</summary>
    internal static string KeyOf(string name, Type type)
    {
        bool player = (Nullable.GetUnderlyingType(type) ?? type) == typeof(ulong);
        if (player && name.EndsWith("Id", StringComparison.Ordinal)) name = name[..^2];
        var sb = new StringBuilder();
        foreach (char ch in name)
        {
            if (char.IsUpper(ch) && sb.Length > 0) sb.Append('_');
            sb.Append(char.ToLowerInvariant(ch));
        }
        if (player) sb.Append("_slot");
        return sb.ToString();
    }

    private static void Set(object target, MemberInfo member, object? value)
    {
        if (member is FieldInfo f) f.SetValue(target, value);
        else ((PropertyInfo)member).GetSetMethod(nonPublic: true)!.Invoke(target, new[] { value });
    }

    private static void SetProperty(object target, string name, object value) =>
        target.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance)!.GetSetMethod(nonPublic: true)!.Invoke(target, new[] { value });
}
