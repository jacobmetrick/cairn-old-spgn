// SaveEntry, ModStateJson, ModStatePrivacy and ModStateDigest are copies of cairn-recorder src/SpgnWriter/ModState.cs
// (spgn-spec E13 part B), without the writer's CBOR encoding. Keep them in sync: the replay's boundary digest must be
// computed exactly as the recorder computed it.
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Spgn;

namespace CairnPlayback;

/// <summary>
/// One mod-owned part of the game's run save (spgn-spec E13, ModState key 3 entry): the object at
/// <see cref="Pointer"/> (RFC 6901, <c>""</c> for the run), cut down to the members a mod owns.
/// </summary>
internal sealed class SaveEntry
{
    public SaveEntry(string pointer, string? mod, JsonObject members)
    {
        Pointer = pointer;
        Mod = mod;
        Members = members;
    }

    /// <summary>JSON Pointer to the object in the save.</summary>
    public string Pointer { get; }

    /// <summary>The owning mod's manifest ID, when it can be told (a mod-added model).</summary>
    public string? Mod { get; }

    /// <summary>The mod-owned members, with <c>props</c> cut down to the mod-owned properties.</summary>
    public JsonObject Members { get; }

    /// <summary>The members as one line of the boundary digest's input (spgn-spec E13 3.4).</summary>
    public string DigestLine => Pointer + "\t" + Members.ToJsonString(ModStateJson.Options);
}

/// <summary>JSON for mod state, as the game's serializer writes it, and back from a tape's CBOR.</summary>
internal static class ModStateJson
{
    /// <summary>Compact, with the game's escaping (<c>JsonSerializationUtility.Options</c>: relaxed escaping).</summary>
    public static readonly JsonSerializerOptions Options = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };

    /// <summary>One RFC 6901 reference token.</summary>
    public static string Escape(string token) => token.Replace("~", "~0").Replace("/", "~1");

    /// <summary>One RFC 6901 reference token, unescaped.</summary>
    public static string Unescape(string token) => token.Replace("~1", "/").Replace("~0", "~");

    /// <summary>
    /// A decoded CBOR value back to JSON, the reverse of RFC 8949 section 6.2 as the recorder applies it: text-keyed
    /// maps to objects (in the tape's order), arrays, text, booleans, integers and floats.
    /// </summary>
    public static JsonNode? FromCbor(object? value) => value switch
    {
        null => null,
        Dictionary<object, object?> map => new JsonObject(map.Select(kv =>
            KeyValuePair.Create(kv.Key as string ?? throw new FormatException("A mod-state map has a non-text key."), FromCbor(kv.Value)))),
        List<object?> list => new JsonArray(list.Select(FromCbor).ToArray()),
        string s => JsonValue.Create(s),
        bool b => JsonValue.Create(b),
        long l => JsonValue.Create(l),
        double d => JsonValue.Create(d),
        _ => throw new FormatException($"A mod-state value of type {value.GetType().Name} has no JSON form."),
    };
}

/// <summary>
/// The privacy rules of spgn-spec E13 section 6 for save entries: members and props named like secrets are dropped
/// (rule 2), and so are strings that hold one of the user's local folders (rule 3). What is dropped is named by its
/// location only, never its value.
/// </summary>
internal sealed class ModStatePrivacy
{
    /// <summary>Names that are dropped wherever they appear, matched anywhere in the name, case ignored.</summary>
    public static readonly Regex DenyName = new(
        "token|secret|password|passwd|api_?key|auth|cookie|credential|session_?id|email|steam_?id|user_?name",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private readonly List<string> _folders;

    /// <param name="localFolders">The user's home and user data folders. Shorter than 4 characters are ignored.</param>
    public ModStatePrivacy(IEnumerable<string?> localFolders)
    {
        _folders = localFolders
            .Where(f => !string.IsNullOrWhiteSpace(f))
            .Select(f => f!.TrimEnd('/', '\\'))
            .Where(f => f.Length >= 4)
            .SelectMany(f => new[] { f, f.Replace('\\', '/'), f.Replace('/', '\\') })
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static bool IsPrivateName(string name) => DenyName.IsMatch(name);

    public bool HasLocalPath(string value) => _folders.Any(f => value.Contains(f, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// A copy of <paramref name="entry"/> without private names and local paths, or null when nothing is left. Each
    /// dropped location is added to <paramref name="omitted"/> as <c>"&lt;pointer&gt;: private name"</c> or
    /// <c>"&lt;pointer&gt;: local path"</c>.
    /// </summary>
    public SaveEntry? Filter(SaveEntry entry, List<string> omitted)
    {
        var members = (JsonObject)entry.Members.DeepClone();
        CleanObject(members, entry.Pointer, omitted);
        return members.Count == 0 ? null : new SaveEntry(entry.Pointer, entry.Mod, members);
    }

    private bool CleanObject(JsonObject obj, string pointer, List<string> omitted)
    {
        bool removed = false;
        foreach (string name in obj.Select(kv => kv.Key).ToList())
        {
            string at = pointer + "/" + ModStateJson.Escape(name);
            if (IsPrivateName(name))
            {
                obj.Remove(name);
                omitted.Add($"{at}: private name");
                removed = true;
                continue;
            }
            if (Drop(obj[name], at, omitted, out bool emptied) || emptied)
            {
                obj.Remove(name);
                removed = true;
            }
        }
        return removed;
    }

    private bool Drop(JsonNode? node, string at, List<string> omitted, out bool emptied)
    {
        emptied = false;
        switch (node)
        {
            case JsonObject obj:
                emptied = CleanObject(obj, at, omitted) && obj.Count == 0;
                return false;
            case JsonArray arr:
            {
                var remove = new List<int>();
                for (int i = 0; i < arr.Count; i++)
                {
                    string itemAt = at + "/" + i;
                    if (arr[i] is JsonObject pair && pair["name"] is JsonValue n && n.GetValueKind() == JsonValueKind.String
                        && IsPrivateName(n.GetValue<string>()))
                    {
                        omitted.Add($"{itemAt}: private name");
                        remove.Add(i);
                    }
                    else
                    {
                        bool property = IsProperty(arr[i]);
                        if (Drop(arr[i], itemAt, omitted, out bool itemEmptied) || itemEmptied || property && !IsProperty(arr[i]))
                            remove.Add(i);
                    }
                }
                for (int r = remove.Count - 1; r >= 0; r--) arr.RemoveAt(remove[r]);
                emptied = remove.Count > 0 && arr.Count == 0;
                return false;
            }
            case JsonValue value when value.GetValueKind() == JsonValueKind.String && HasLocalPath(value.GetValue<string>()):
                omitted.Add($"{at}: local path");
                return true;
            default:
                return false;
        }
    }

    private static bool IsProperty(JsonNode? node) =>
        node is JsonObject o && o.ContainsKey("name") && o.ContainsKey("value");
}

/// <summary>The boundary digest of spgn-spec E13 3.4 (boundary key 30).</summary>
internal static class ModStateDigest
{
    /// <summary>
    /// CRC-32C of the entries' lines <c>&lt;pointer&gt;\t&lt;compact JSON&gt;</c>, sorted ordinally, joined with
    /// <c>\n</c>, as UTF-8. Null when there are no entries.
    /// </summary>
    public static uint? Compute(IEnumerable<SaveEntry> entries)
    {
        var lines = entries.Select(e => e.DigestLine).ToList();
        if (lines.Count == 0) return null;
        lines.Sort(string.CompareOrdinal);
        return Crc32C.Compute(Encoding.UTF8.GetBytes(string.Join("\n", lines)));
    }
}

/// <summary>
/// A ModState record (Cairn E13 parts B and C, kind 14) as read from a tape. Kind 14 is Cairn's only on tapes whose
/// producer is cairn-recorder; from any other producer it is an unknown record.
/// </summary>
internal sealed class TapeModState
{
    public const int Kind = 14;
    public const int OccasionRunStart = 1;
    public const int OccasionResume = 2;
    public const int OccasionChanged = 3;

    /// <summary>The key 6 entry for a mod the recorder's <c>mod_state_exclude</c> left out: <c>"&lt;id&gt;: excluded"</c>.</summary>
    private const string ExcludedSuffix = ": excluded";

    private TapeModState(TapeRecord record, int occasion, List<SaveEntry> entries, List<DeclaredValue> config, List<string> left,
        List<string[]> removed, List<string>? scanned = null)
    {
        Record = record;
        Occasion = occasion;
        Entries = entries;
        Config = config;
        Left = left;
        Excluded = ExcludedIn(left);
        Removed = removed;
        Scanned = scanned ?? new List<string>();
    }

    /// <summary>
    /// Key 7, occasion 3: what disappeared since the built-up state. <c>[pointer]</c> = the whole entry,
    /// <c>[pointer, member]</c> = one member, <c>[pointer, "props", name]</c> = one saved property. Other shapes are
    /// skipped.
    /// </summary>
    public List<string[]> Removed { get; }

    internal static List<string[]> RemovedIn(List<object?>? key7) =>
        (key7 ?? new List<object?>()).OfType<List<object?>>()
            .Where(r => r.Count is >= 1 and <= 3 && r.All(t => t is string) && (r.Count != 3 || (string)r[1]! == "props"))
            .Select(r => r.Cast<string>().ToArray()).ToList();

    /// <summary>
    /// The excluded mods in a key 6 list: entries <c>"&lt;id&gt;: excluded"</c>. Save locations start with <c>/</c> and
    /// config locations read <c>"&lt;id&gt; config &lt;entry&gt;: …"</c>, so neither is taken for one.
    /// </summary>
    internal static List<string> ExcludedIn(IEnumerable<string> left) =>
        left.Where(l => !l.StartsWith('/') && l.EndsWith(ExcludedSuffix, StringComparison.Ordinal) && !l.Contains(" config "))
            .Select(l => l[..^ExcludedSuffix.Length]).ToList();

    /// <summary>Key 4 as a list: mod ID → entry → value, in the tape's order. Non-text keys are skipped.</summary>
    internal static List<DeclaredValue> ConfigIn(object? key4)
    {
        var config = new List<DeclaredValue>();
        if (key4 is Dictionary<object, object?> mods)
            foreach (var (mod, values) in mods)
                if (mod is string id && values is Dictionary<object, object?> byName)
                    foreach (var (name, value) in byName)
                        if (name is string entry) config.Add(new DeclaredValue(id, entry, value));
        return config;
    }

    public TapeRecord Record { get; }
    public int Occasion { get; }
    public List<SaveEntry> Entries { get; }

    /// <summary>Declared config values (key 4, part C), in the tape's order.</summary>
    public List<DeclaredValue> Config { get; }

    /// <summary>
    /// Key 8: the mods whose settings the recorder scanned from BaseLib's config registry, so their key 4 entries are all
    /// of their settings, not only the declared ones (Cairn E13 part C, scanned settings).
    /// </summary>
    public List<string> Scanned { get; }

    /// <summary>What the recorder left out, by location only (key 6).</summary>
    public List<string> Left { get; }

    /// <summary>Mods whose state the recorder left out on purpose (key 6 <c>"&lt;id&gt;: excluded"</c>).</summary>
    public List<string> Excluded { get; }

    /// <summary>The record as a ModState, or null when it is not one (another kind, or not a Cairn tape).</summary>
    public static TapeModState? From(TapeRecord record)
    {
        if (record.KindValue != Kind || record.Producer != TapeProducer.Ours) return null;
        var entries = new List<SaveEntry>();
        foreach (var item in record.Raw.List(3) ?? new List<object?>())
        {
            if (item is not Dictionary<object, object?> raw) continue;
            var map = new CborMap(raw);
            if (map.String(1) is not { } pointer || ModStateJson.FromCbor(map.Get(3)) is not JsonObject members) continue;
            entries.Add(new SaveEntry(pointer, map.String(2), members));
        }
        int occasion = record.Raw.Int(2) ?? 0;
        return new TapeModState(record, occasion, entries, ConfigIn(record.Raw.Get(4)), record.Raw.Strings(6),
            occasion == OccasionChanged ? RemovedIn(record.Raw.List(7)) : new List<string[]>(), record.Raw.Strings(8));
    }

    /// <summary>The mods whose entries this record holds (key 3 entries with key 2).</summary>
    public IEnumerable<string> Mods => Entries.Select(e => e.Mod).OfType<string>().Distinct(StringComparer.Ordinal);
}

/// <summary>
/// One declared config value (Cairn E13 part C, ModState key 4): a BaseLib config property name, or a
/// <c>mod:</c>/<c>user:</c> file pointer, and its recorded value (text for BaseLib, decoded CBOR for a file value).
/// </summary>
internal sealed record DeclaredValue(string Mod, string Entry, object? Value)
{
    /// <summary>A <c>mod:&lt;file&gt;#&lt;pointer&gt;</c> or <c>user:&lt;file&gt;#&lt;pointer&gt;</c> entry, not a BaseLib property.</summary>
    public bool IsFile => Entry.StartsWith("mod:", StringComparison.Ordinal) || Entry.StartsWith("user:", StringComparison.Ordinal);
}

/// <summary>
/// Applying a ModState occasion 3 record (Cairn E13 part B). <see cref="Apply"/> and <see cref="IsProps"/> are copies of
/// cairn-recorder src/SpgnWriter/ModState.cs <c>ModStateChanges</c>: keep them in sync.
/// </summary>
internal static class ModStateChanges
{
    /// <summary>
    /// The state <paramref name="state"/> with a record's removals (key 7) and changes (key 3) applied, in that order.
    /// New entries, members and saved properties go at the end; changed ones keep their place. The input is not changed.
    /// </summary>
    public static List<SaveEntry> Apply(IEnumerable<SaveEntry> state, IEnumerable<SaveEntry> changed, IEnumerable<IReadOnlyList<string>> removed)
    {
        var list = state.Select(e => new SaveEntry(e.Pointer, e.Mod, (JsonObject)e.Members.DeepClone())).ToList();
        int Find(string pointer) => list.FindIndex(e => e.Pointer == pointer);
        foreach (var r in removed)
        {
            if (r.Count == 0 || Find(r[0]) is var i && i < 0) continue;
            var members = list[i].Members;
            if (r.Count == 1) list.RemoveAt(i);
            else if (r.Count == 2) members.Remove(r[1]);
            else if (r.Count == 3 && r[1] == "props" && members["props"] is JsonObject props)
            {
                RemoveProp(props, r[2]);
                if (props.Count == 0) members.Remove("props");
            }
            if (r.Count > 1 && members.Count == 0) list.RemoveAt(i);
        }
        foreach (var c in changed)
        {
            int i = Find(c.Pointer);
            if (i < 0)
            {
                list.Add(new SaveEntry(c.Pointer, c.Mod, (JsonObject)c.Members.DeepClone()));
                continue;
            }
            var members = list[i].Members;
            foreach (var (name, value) in c.Members)
            {
                if (name == "props" && IsProps(value) && IsProps(members[name]))
                    MergeProps((JsonObject)members[name]!, (JsonObject)value!);
                else
                    members[name] = value?.DeepClone();
            }
        }
        return list;
    }

    /// <summary>A <c>props</c> object as the game writes saved properties: groups of <c>{name, value}</c> with text names.</summary>
    public static bool IsProps(JsonNode? node) =>
        node is JsonObject groups && groups.All(g => g.Value is JsonArray items
            && items.All(i => i is JsonObject p && p["name"] is JsonValue n && n.GetValueKind() == JsonValueKind.String && p.ContainsKey("value")));

    /// <summary>The names of the saved properties in a <c>props</c> object, in order.</summary>
    public static List<string> PropNames(JsonNode? props) =>
        IsProps(props) ? ((JsonObject)props!).SelectMany(g => ((JsonArray)g.Value!).Select(i => i!["name"]!.GetValue<string>())).ToList() : new List<string>();

    private static void RemoveProp(JsonObject props, string name)
    {
        foreach (var (group, node) in props.ToList())
        {
            if (node is not JsonArray items) continue;
            for (int i = items.Count - 1; i >= 0; i--)
                if (items[i] is JsonObject p && p["name"] is JsonValue n && n.GetValueKind() == JsonValueKind.String && n.GetValue<string>() == name)
                    items.RemoveAt(i);
            if (items.Count == 0) props.Remove(group);
        }
    }

    private static void MergeProps(JsonObject into, JsonObject changes)
    {
        var items = changes.SelectMany(g => ((JsonArray)g.Value!).Select(i => (Group: g.Key, Name: i!["name"]!.GetValue<string>(), Item: (JsonObject)i!))).ToList();
        foreach (var (group, name, item) in items)
        {
            if (into[group] is JsonArray same && same.FirstOrDefault(i => i is JsonObject p && p["name"]?.GetValue<string>() == name) is { } existing)
            {
                same[same.IndexOf(existing)] = item.DeepClone();
                continue;
            }
            RemoveProp(into, name); // the property may have moved to another group
            if (into[group] is not JsonArray list) into[group] = list = new JsonArray();
            list.Add(item.DeepClone());
        }
    }
}

/// <summary>
/// The built-up mod state of a tape (Cairn E13 part B): the last occasion 1 or 2 record, with every later occasion 3
/// record applied in order. A modifier that occasion 1 or 2 left out because its saved properties equal E10's (run
/// params key 8) is taken as present with E10's values.
/// </summary>
internal sealed class ModStateBuiltUp
{
    private readonly IReadOnlyList<TapeModifierProps?> _e10;

    public ModStateBuiltUp(IReadOnlyList<TapeModifierProps?>? e10) => _e10 = e10 ?? Array.Empty<TapeModifierProps?>();

    /// <summary>The state so far; empty before the first record.</summary>
    public List<SaveEntry> State { get; private set; } = new();

    /// <summary>Takes in the next ModState record of the tape. Records of an unknown occasion change nothing.</summary>
    public void Apply(TapeModState record)
    {
        switch (record.Occasion)
        {
            case TapeModState.OccasionRunStart or TapeModState.OccasionResume:
                var state = record.Entries.Select(e => new SaveEntry(e.Pointer, e.Mod, (JsonObject)e.Members.DeepClone())).ToList();
                for (int i = 0; i < _e10.Count; i++)
                    if (_e10[i] is { } props && state.All(e => e.Pointer != $"/modifiers/{i}") && FromE10(i, props) is { } entry)
                        state.Add(entry);
                State = state;
                break;
            case TapeModState.OccasionChanged:
                State = ModStateChanges.Apply(State, record.Entries, record.Removed);
                break;
        }
    }

    /// <summary>
    /// A modifier's entry built from E10's values, in the save's <c>props</c> shape (groups in the game's order). Card
    /// properties, which E10 names only, are not in it. Null when E10 has no value for it.
    /// </summary>
    internal static SaveEntry? FromE10(int index, TapeModifierProps p)
    {
        static JsonArray Group<T>(IEnumerable<KeyValuePair<string, T>> values, Func<T, JsonNode?> value) =>
            new(values.Select(kv => (JsonNode?)new JsonObject { ["name"] = kv.Key, ["value"] = value(kv.Value) }).ToArray());
        var props = new JsonObject();
        void Add(string name, JsonArray group) { if (group.Count > 0) props[name] = group; }
        Add("ints", Group(p.Ints, v => JsonValue.Create(v)));
        Add("bools", Group(p.Bools, v => JsonValue.Create(v)));
        Add("strings", Group(p.Strings, v => JsonValue.Create(v)));
        Add("int_arrays", Group(p.IntArrays, v => new JsonArray(v.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray())));
        Add("model_ids", Group(p.ModelIds, v => JsonValue.Create(v)));
        return props.Count == 0 ? null : new SaveEntry($"/modifiers/{index}", null, new JsonObject { ["props"] = props });
    }
}
