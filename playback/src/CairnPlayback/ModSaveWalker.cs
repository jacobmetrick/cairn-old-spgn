// Copy of cairn-recorder src/CairnRecorder/ModSaveWalker.cs (spgn-spec E13 part B). Keep the two in sync: the replay's
// boundary digest must pick the same entries the recorder picked.
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Runs;

namespace CairnPlayback;

/// <summary>
/// What the walker needs to know about a model a save object names by its <c>id</c>: the mod that adds it (null for
/// the game's own), whether a mod adds it at all, and the names of its <c>[SavedProperty]</c> members declared in
/// <c>sts2.dll</c> (on its type or its base types).
/// </summary>
internal sealed record SavedModel(string? ModId, bool ModAdded, IReadOnlySet<string> GameSavedNames);

/// <summary>
/// Finds the mod-owned parts of a run save (spgn-spec E13 3.1, part B). Walks the save's JSON along the game's own
/// type metadata (<c>JsonSerializationUtility.DefaultResolver</c>, without resolvers mods add) and keeps, per object:
/// <list type="number">
/// <item>every <c>props</c> entry of a mod-added model;</item>
/// <item>every <c>props</c> entry a mod added to a game model (a name that is no <c>sts2.dll</c> <c>[SavedProperty]</c>);</item>
/// <item>every JSON member the object's <c>sts2.dll</c> type does not declare (<c>[JsonPropertyName]</c>, or a public
/// property or field without <c>[JsonIgnore]</c>).</item>
/// </list>
/// Game-independent apart from the game's save types, so the tests compile it too; models are looked up through the
/// function given.
/// </summary>
internal sealed class ModSaveWalker
{
    private static readonly JsonSerializerOptions GameTypes = new() { TypeInfoResolver = JsonSerializationUtility.DefaultResolver };
    private static readonly Dictionary<Type, HashSet<string>> DeclaredNames = new();
    private static readonly Dictionary<Type, JsonTypeInfo?> Infos = new();
    private static readonly object CacheLock = new();

    private readonly Func<string, SavedModel?> _lookup;

    /// <param name="lookup">The model for a save's model ID (<c>CATEGORY.ENTRY</c>), or null when unknown.</param>
    public ModSaveWalker(Func<string, SavedModel?> lookup) => _lookup = lookup;

    /// <summary>The mod-owned entries of a run save, parents before their children.</summary>
    public List<SaveEntry> Walk(JsonNode root) => Walk(root, typeof(SerializableRun));

    public List<SaveEntry> Walk(JsonNode root, Type rootType)
    {
        var entries = new List<SaveEntry>();
        Visit(root, rootType, "", entries);
        return entries;
    }

    private void Visit(JsonNode? node, Type type, string pointer, List<SaveEntry> entries)
    {
        if (node == null) return;
        type = Nullable.GetUnderlyingType(type) ?? type;
        var info = Info(type);
        switch (node)
        {
            case JsonArray arr:
                if (info is { Kind: JsonTypeInfoKind.Enumerable, ElementType: { } element })
                    for (int i = 0; i < arr.Count; i++) Visit(arr[i], element, $"{pointer}/{i}", entries);
                return;
            case JsonObject obj when info is { Kind: JsonTypeInfoKind.Dictionary, ElementType: { } value }:
                foreach (var (k, v) in obj) Visit(v, value, $"{pointer}/{ModStateJson.Escape(k)}", entries);
                return;
            case JsonObject obj when info is { Kind: JsonTypeInfoKind.Object }:
                VisitObject(obj, type, info, pointer, entries);
                return;
        }
    }

    private void VisitObject(JsonObject obj, Type type, JsonTypeInfo info, string pointer, List<SaveEntry> entries)
    {
        var declared = Declared(type);
        // A model in the save: an object with a model ID and saved properties (cards, relics, enchantments, modifiers).
        bool isModel = obj["props"] is JsonObject && obj["id"] is JsonValue && info.Properties.Any(p => p.Name == "props" && p.PropertyType == typeof(SavedProperties));
        SavedModel? model = isModel && obj["id"] is JsonValue id && id.GetValueKind() == JsonValueKind.String ? _lookup(id.GetValue<string>()) : null;

        var kept = new JsonObject();
        var children = new List<SaveEntry>();
        foreach (var (name, value) in obj)
        {
            if (!declared.Contains(name))
            {
                kept[name] = value?.DeepClone(); // rule 3
                continue;
            }
            if (isModel && name == "props")
            {
                // Saved properties are judged here and not walked further: rules 1 and 2.
                if (model != null && ModOwnedProps((JsonObject)value!, model) is { } props) kept[name] = props;
                continue;
            }
            if (info.Properties.FirstOrDefault(p => p.Name == name) is { } member)
                Visit(value, member.PropertyType, $"{pointer}/{ModStateJson.Escape(name)}", children);
        }
        if (kept.Count > 0) entries.Add(new SaveEntry(pointer, model is { ModAdded: true } ? model.ModId : null, kept));
        entries.AddRange(children);
    }

    /// <summary>All of a mod-added model's props; only the mod-added names of a game model's. Null when none.</summary>
    private static JsonObject? ModOwnedProps(JsonObject props, SavedModel model)
    {
        if (model.ModAdded) return props.Count > 0 ? (JsonObject)props.DeepClone() : null;
        var groups = Declared(typeof(SavedProperties));
        var kept = new JsonObject();
        foreach (var (group, list) in props)
        {
            if (!groups.Contains(group))
            {
                kept[group] = list?.DeepClone(); // a group the game does not have
                continue;
            }
            if (list is not JsonArray items) continue;
            var added = new JsonArray();
            foreach (var item in items)
                if (item is JsonObject p && p["name"] is JsonValue n && n.GetValueKind() == JsonValueKind.String
                    && !model.GameSavedNames.Contains(n.GetValue<string>()))
                    added.Add(item.DeepClone());
            if (added.Count > 0) kept[group] = added;
        }
        return kept.Count > 0 ? kept : null;
    }

    private static JsonTypeInfo? Info(Type type)
    {
        lock (CacheLock)
        {
            if (Infos.TryGetValue(type, out var cached)) return cached;
            JsonTypeInfo? info;
            try { info = GameTypes.GetTypeInfo(type); }
            catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or ArgumentException) { info = null; }
            return Infos[type] = info;
        }
    }

    /// <summary>
    /// The JSON names a <c>sts2.dll</c> type declares: <c>[JsonPropertyName]</c>, or the name of a public property or
    /// field without <c>[JsonIgnore]</c>, on the type and its base types. Not the generated metadata's names, which
    /// leave some out (spgn-spec E13 §10, prototype 3).
    /// </summary>
    private static HashSet<string> Declared(Type type)
    {
        lock (CacheLock)
        {
            if (DeclaredNames.TryGetValue(type, out var names)) return names;
            names = new HashSet<string>(StringComparer.Ordinal);
            for (var t = type; t != null && t != typeof(object); t = t.BaseType)
                foreach (var member in t.GetMembers(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (member is not (PropertyInfo or FieldInfo)) continue;
                    if (member.GetCustomAttribute<JsonPropertyNameAttribute>() is { } attr) names.Add(attr.Name);
                    else if ((member is PropertyInfo { GetMethod.IsPublic: true } || member is FieldInfo { IsPublic: true })
                             && member.GetCustomAttribute<JsonIgnoreAttribute>() == null && !member.Name.Contains('<'))
                        names.Add(member.Name);
                }
            return DeclaredNames[type] = names;
        }
    }

    /// <summary>
    /// The names of the <c>[SavedProperty]</c> members a model type has from <paramref name="gameAssembly"/>, on the
    /// type and its base types; a mod's own saved properties are left out.
    /// </summary>
    public static HashSet<string> GameSavedPropertyNames(Type modelType, Assembly gameAssembly)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        for (var t = modelType; t != null && t != typeof(object); t = t.BaseType)
        {
            if (t.Assembly != gameAssembly) continue;
            foreach (var p in t.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                if (p.GetCustomAttribute<SavedPropertyAttribute>() != null) names.Add(p.Name);
        }
        return names;
    }
}
