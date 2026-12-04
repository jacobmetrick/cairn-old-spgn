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

    private TapeModState(TapeRecord record, int occasion, List<SaveEntry> entries, List<DeclaredValue> config, List<string> left)
    {
        Record = record;
        Occasion = occasion;
        Entries = entries;
        Config = config;
        Left = left;
        Excluded = ExcludedIn(left);
    }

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
        return new TapeModState(record, record.Raw.Int(2) ?? 0, entries, ConfigIn(record.Raw.Get(4)), record.Raw.Strings(6));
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
