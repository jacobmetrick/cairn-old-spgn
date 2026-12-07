using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Spgn;

namespace SpgnWriter;

/// <summary>
/// One mod-owned part of the game's run save (spgn-spec E13, ModState key 3 entry): the object at
/// <see cref="Pointer"/> (RFC 6901, <c>""</c> for the run), cut down to the members a mod owns.
/// </summary>
public sealed class SaveEntry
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

    public CMap ToCbor()
    {
        var map = new CMap { { 1, Pointer } }.AddIf(2, Mod);
        map.Add(3, ModStateJson.ToCbor(Members));
        return map;
    }
}

/// <summary>JSON for mod state: written as the game's serializer writes it, and turned into CBOR.</summary>
public static class ModStateJson
{
    /// <summary>Compact, with the game's escaping (<c>JsonSerializationUtility.Options</c>: relaxed escaping).</summary>
    public static readonly JsonSerializerOptions Options = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };

    /// <summary>
    /// JSON to CBOR as RFC 8949 section 6.2 says: objects to text-keyed maps (in the JSON's order), arrays to arrays,
    /// strings to text, booleans, integers to integers and other numbers to 64-bit floats.
    /// </summary>
    public static object? ToCbor(JsonNode? node)
    {
        switch (node)
        {
            case null:
                return null;
            case JsonObject obj:
            {
                var map = new TMap();
                foreach (var (k, v) in obj) map.Add(k, ToCbor(v));
                return map;
            }
            case JsonArray arr:
                return arr.Select(ToCbor).ToList();
            case JsonValue value:
                switch (value.GetValueKind())
                {
                    case JsonValueKind.String: return value.GetValue<string>();
                    case JsonValueKind.True: return true;
                    case JsonValueKind.False: return false;
                    case JsonValueKind.Null: return null;
                    case JsonValueKind.Number:
                        if (value.TryGetValue(out long l)) return l;
                        if (value.TryGetValue(out ulong u)) return u;
                        return value.GetValue<double>();
                }
                break;
        }
        throw new ArgumentException($"Cannot convert JSON {node.GetValueKind()} to CBOR.");
    }

    /// <summary>One RFC 6901 reference token.</summary>
    public static string Escape(string token) => token.Replace("~", "~0").Replace("/", "~1");
}

/// <summary>
/// The privacy rules of spgn-spec E13 section 6 for save entries: members and props named like secrets are dropped
/// (rule 2), and so are strings that hold one of the user's local folders (rule 3). What is dropped is named by its
/// location only, never its value.
/// </summary>
public sealed class ModStatePrivacy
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

    /// <summary>Removes what the rules drop from an object; true when anything was removed.</summary>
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

    /// <summary>
    /// True when the node itself is dropped (a string with a local path). <paramref name="emptied"/> is true when the
    /// node is an object or array that lost all its contents to the rules.
    /// </summary>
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
                // Locations use the indices of the save as written; items are removed after the whole array is seen.
                var remove = new List<int>();
                for (int i = 0; i < arr.Count; i++)
                {
                    string itemAt = at + "/" + i;
                    // A saved property, {name, value}: a private name drops the whole pair.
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

    /// <summary>A saved property, <c>{name, value}</c>. One that loses its value to the rules is dropped whole.</summary>
    private static bool IsProperty(JsonNode? node) =>
        node is JsonObject o && o.ContainsKey("name") && o.ContainsKey("value");
}

/// <summary>The boundary digest of spgn-spec E13 3.4 (boundary key 30).</summary>
public static class ModStateDigest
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

/// <summary>The ModState record (kind 14, spgn-spec E13 section 3).</summary>
public static class ModStateRecord
{
    /// <summary>Record kind 14. A constant here, so the shared reader library (<c>src/Spgn</c>) stays as it is.</summary>
    public const int Kind = 14;

    public const int OccasionRunStart = 1;
    public const int OccasionResume = 2;
    public const int OccasionChanged = 3;

    /// <summary>
    /// Largest CBOR encoding of one kept member or one saved property that is written (E13 section 5, the same cap as
    /// E10). A larger one is left out and named in key 6; the boundary digest still covers it.
    /// </summary>
    public const int MaxValueBytes = 4096;

    /// <summary>
    /// The record, or null when there is nothing to write (no entry, no declared config and nothing left out). Entries
    /// are cut to <see cref="MaxValueBytes"/> here; <paramref name="left"/> holds what the privacy rules dropped (and, at
    /// a run start or resume, the excluded mods and the declared config left out), and what the cap drops is added to
    /// it. <paramref name="config"/> is key 4, from <see cref="DeclaredConfig.Read"/>. <paramref name="removed"/> is key 7
    /// (occasion 3); <paramref name="whole"/> gives, for an occasion 3 entry, the save's whole entry, so a saved property
    /// the cap leaves out is named by its index there. <paramref name="scanned"/> is key 8: the mods whose settings were
    /// listed by a settings scan, so that their key 4 entries are all of their settings, not only the declared ones.
    /// </summary>
    public static CMap? Build(long anchor, int occasion, IEnumerable<SaveEntry> entries, List<string> left, TMap? config = null,
        IReadOnlyList<string[]>? removed = null, Func<string, SaveEntry?>? whole = null, IReadOnlyList<string>? scanned = null)
    {
        var kept = new List<object?>();
        foreach (var entry in entries)
            if (Cap(entry, left, whole?.Invoke(entry.Pointer)) is { } capped) kept.Add(capped.ToCbor());
        if (kept.Count == 0 && left.Count == 0 && config is not { Count: > 0 } && removed is not { Count: > 0 }) return null;
        var map = new CMap { { 0, Kind }, { 1, anchor }, { 2, occasion } };
        if (kept.Count > 0) map.Add(3, kept);
        if (config is { Count: > 0 }) map.Add(4, config);
        if (left.Count > 0) map.Add(6, left);
        if (removed is { Count: > 0 }) map.Add(7, removed.Select(r => (object?)r.Cast<object?>().ToList()).ToList());
        if (scanned is { Count: > 0 } && (config is { Count: > 0 } || left.Count > 0)) map.Add(8, scanned.Cast<object?>().ToList());
        return map;
    }

    /// <summary>
    /// A copy of the entry without members or saved properties over <see cref="MaxValueBytes"/> of CBOR, each named in
    /// <paramref name="omitted"/> as <c>"&lt;pointer&gt;: too large (&lt;n&gt; bytes)"</c>; null when nothing is left.
    /// </summary>
    public static SaveEntry? Cap(SaveEntry entry, List<string> omitted, SaveEntry? whole = null)
    {
        // A change record's entry holds only some saved properties: one left out is named by its index in the save's entry.
        int IndexInSave(string group, JsonNode? item, int i)
        {
            if (whole?.Members["props"]?[group] is not JsonArray all || item?["name"] is not JsonValue n) return i;
            string name = n.ToString();
            for (int k = 0; k < all.Count; k++)
                if (all[k]?["name"] is JsonValue m && m.ToString() == name) return k;
            return i;
        }
        var members = (JsonObject)entry.Members.DeepClone();
        foreach (string name in members.Select(kv => kv.Key).ToList())
        {
            string at = entry.Pointer + "/" + ModStateJson.Escape(name);
            if (name == "props" && members[name] is JsonObject props)
            {
                // Saved properties are capped one by one, as in E10.
                foreach (string group in props.Select(kv => kv.Key).ToList())
                {
                    if (props[group] is not JsonArray list) continue;
                    var sizes = list.Select(item => CborEncoder.Encode(ModStateJson.ToCbor(item)).Length).ToList();
                    for (int i = 0; i < sizes.Count; i++)
                        if (sizes[i] > MaxValueBytes) omitted.Add($"{at}/{ModStateJson.Escape(group)}/{IndexInSave(group, list[i], i)}: too large ({sizes[i]} bytes)");
                    for (int i = list.Count - 1; i >= 0; i--)
                        if (sizes[i] > MaxValueBytes) list.RemoveAt(i);
                    if (list.Count == 0 && sizes.Count > 0) props.Remove(group);
                }
                if (props.Count == 0) members.Remove(name);
                continue;
            }
            int size = CborEncoder.Encode(ModStateJson.ToCbor(members[name])).Length;
            if (size <= MaxValueBytes) continue;
            members.Remove(name);
            omitted.Add($"{at}: too large ({size} bytes)");
        }
        return members.Count == 0 ? null : new SaveEntry(entry.Pointer, entry.Mod, members);
    }

    /// <summary>
    /// True when a run-start entry for a modifier holds only saved properties equal to what E10 wrote for it (run
    /// params key 8), so the record leaves it out (E13 3.1).
    /// </summary>
    public static bool SameAsE10(SaveEntry entry, ModifierPropsInfo? e10)
    {
        if (e10 == null || entry.Members.Count != 1 || entry.Members["props"] is not JsonObject props) return false;
        var fromSave = PropsInfo(props);
        return fromSave != null && CborEncoder.Encode(fromSave.ToCbor()).AsSpan().SequenceEqual(CborEncoder.Encode(e10.ToCbor()));
    }

    /// <summary>The E10 form of a save's <c>props</c> object; null when it has a group E10 does not know.</summary>
    private static ModifierPropsInfo? PropsInfo(JsonObject props)
    {
        static IEnumerable<(string Name, JsonNode? Value)> Pairs(JsonNode? group) =>
            (group as JsonArray ?? new JsonArray()).OfType<JsonObject>()
                .Select(p => (p["name"]?.GetValue<string>() ?? "", p["value"]));
        foreach (var (k, _) in props)
            if (k is not ("ints" or "bools" or "strings" or "int_arrays" or "model_ids" or "cards" or "card_arrays")) return null;
        try
        {
            return ModifierPropsInfo.FromGroups(
                Pairs(props["ints"]).Select(p => (p.Name, p.Value!.GetValue<int>())),
                Pairs(props["bools"]).Select(p => (p.Name, p.Value!.GetValue<bool>())),
                Pairs(props["strings"]).Select(p => (p.Name, p.Value?.GetValue<string>())),
                Pairs(props["int_arrays"]).Select(p => (p.Name, (p.Value as JsonArray)?.Select(v => v!.GetValue<int>()).ToArray())),
                Pairs(props["model_ids"]).Select(p => (p.Name, p.Value?.GetValue<string>())),
                Pairs(props["cards"]).Concat(Pairs(props["card_arrays"])).Select(p => p.Name));
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or NullReferenceException)
        {
            return null;
        }
    }
}

/// <summary>
/// ModState occasion 3 (spgn-spec E13 part B): the difference between the built-up state and a save's mod state, and
/// applying such a difference. A save-entry is compared member by member, and a <c>props</c> object (groups of
/// <c>{name, value}</c> saved properties) saved property by saved property, by name.
/// </summary>
public static class ModStateChanges
{
    /// <summary>
    /// What changed from <paramref name="before"/> to <paramref name="after"/>: each entry that is new or changed, with
    /// only its new or changed members (inside <c>props</c> only the new or changed saved properties), and what
    /// disappeared as key 7 items (<c>[pointer]</c>, <c>[pointer, member]</c>, <c>[pointer, "props", name]</c>). Both
    /// are empty when nothing changed. Computed on the walked state, before the size cap.
    /// </summary>
    public static (List<SaveEntry> Changed, List<string[]> Removed) Diff(IEnumerable<SaveEntry> before, IEnumerable<SaveEntry> after)
    {
        var changed = new List<SaveEntry>();
        var removed = new List<string[]>();
        var beforeBy = new Dictionary<string, SaveEntry>(StringComparer.Ordinal);
        foreach (var e in before) beforeBy[e.Pointer] = e;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var a in after)
        {
            seen.Add(a.Pointer);
            if (!beforeBy.TryGetValue(a.Pointer, out var b))
            {
                changed.Add(new SaveEntry(a.Pointer, a.Mod, (JsonObject)a.Members.DeepClone()));
                continue;
            }
            var members = new JsonObject();
            foreach (var (name, value) in a.Members)
            {
                var old = b.Members[name];
                if (name == "props" && IsProps(value) && IsProps(old))
                {
                    var (props, gone) = DiffProps((JsonObject)value!, (JsonObject)old!);
                    if (props.Count > 0) members[name] = props;
                    removed.AddRange(gone.Select(n => new[] { a.Pointer, "props", n }));
                }
                else if (!b.Members.ContainsKey(name) || !JsonNode.DeepEquals(value, old))
                {
                    members[name] = value?.DeepClone();
                }
            }
            foreach (var (name, _) in b.Members)
                if (!a.Members.ContainsKey(name)) removed.Add(new[] { a.Pointer, name });
            if (members.Count > 0) changed.Add(new SaveEntry(a.Pointer, a.Mod, members));
        }
        foreach (var b in beforeBy.Values)
            if (!seen.Contains(b.Pointer)) removed.Add(new[] { b.Pointer });
        return (changed, removed);
    }

    /// <summary>
    /// The state <paramref name="state"/> with an occasion 3 record's removals (key 7) and changes (key 3) applied, in
    /// that order. New entries, members and saved properties go at the end; changed ones keep their place. The input is
    /// not changed.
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

    /// <summary>
    /// A <c>props</c> object as the game writes saved properties: groups (<c>ints</c>, <c>strings</c>, ...), each an array
    /// of <c>{name, value}</c> with a text name. Anything else is compared as one member.
    /// </summary>
    public static bool IsProps(JsonNode? node) =>
        node is JsonObject groups && groups.All(g => g.Value is JsonArray items
            && items.All(i => i is JsonObject p && p["name"] is JsonValue n && n.GetValueKind() == JsonValueKind.String && p.ContainsKey("value")));

    private static IEnumerable<(string Group, string Name, JsonObject Item)> Items(JsonObject props) =>
        props.SelectMany(g => ((JsonArray)g.Value!).Select(i => (g.Key, i!["name"]!.GetValue<string>(), (JsonObject)i!)));

    private static (JsonObject Props, List<string> Gone) DiffProps(JsonObject after, JsonObject before)
    {
        var old = new Dictionary<string, (string Group, JsonObject Item)>(StringComparer.Ordinal);
        foreach (var (group, name, item) in Items(before)) old.TryAdd(name, (group, item));
        var diff = new JsonObject();
        var present = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (group, name, item) in Items(after))
        {
            present.Add(name);
            if (old.TryGetValue(name, out var o) && o.Group == group && JsonNode.DeepEquals(o.Item["value"], item["value"])) continue;
            if (diff[group] is not JsonArray list) diff[group] = list = new JsonArray();
            list.Add(item.DeepClone());
        }
        return (diff, old.Keys.Where(n => !present.Contains(n)).ToList());
    }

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
        foreach (var (group, name, item) in Items(changes).ToList())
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
/// The recorder's side of occasion 3: the built-up state (the last occasion 1 or 2 record's state, with every later
/// occasion 3 record applied), kept in memory, and the change record for each save whose mod state differs from it.
/// The built-up state is the walked state before the size cap and the E10 skip, as a reader that treats skipped
/// modifiers as present with E10's values rebuilds it.
/// </summary>
public sealed class ModStateChangeTracker
{
    private List<SaveEntry>? _builtUp;
    private HashSet<string> _omitted = new(StringComparer.Ordinal);

    /// <summary>True once an occasion 1 or 2 record (or a resumed session's start) gave the state to build on.</summary>
    public bool HasBase => _builtUp != null;

    /// <summary>
    /// Starts the built-up state again from a save's whole mod state: at an occasion 1 or 2 record, or at a resume with
    /// no mod state. <paramref name="omitted"/> is what the privacy rules left out of that save.
    /// </summary>
    public void Reset(IEnumerable<SaveEntry> entries, IEnumerable<string> omitted)
    {
        _builtUp = entries.ToList();
        _omitted = new HashSet<string>(omitted, StringComparer.Ordinal);
    }

    /// <summary>Forgets the built-up state: no change record is written until the next <see cref="Reset"/>.</summary>
    public void Clear() => _builtUp = null;

    /// <summary>
    /// The occasion 3 record for a save whose mod state is <paramref name="entries"/> (after the privacy rules), or null
    /// when it is the built-up state (or there is none yet). Key 6 names what the size cap leaves out of the changes and
    /// what the privacy rules leave out that they did not at the last save. The built-up state becomes the save's.
    /// </summary>
    public CMap? Next(long anchor, IReadOnlyList<SaveEntry> entries, IReadOnlyList<string> omitted)
    {
        if (_builtUp == null) return null;
        var (changed, removed) = ModStateChanges.Diff(_builtUp, entries);
        var left = omitted.Where(o => !_omitted.Contains(o)).ToList();
        var after = entries.ToDictionary(e => e.Pointer, StringComparer.Ordinal);
        _builtUp = entries.ToList();
        _omitted = new HashSet<string>(omitted, StringComparer.Ordinal);
        if (changed.Count == 0 && removed.Count == 0 && left.Count == 0) return null;
        return ModStateRecord.Build(anchor, ModStateRecord.OccasionChanged, changed, left, removed: removed,
            whole: p => after.GetValueOrDefault(p));
    }
}
