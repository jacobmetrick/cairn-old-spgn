using System.Text.Json;
using System.Text.Json.Nodes;

namespace SpgnWriter;

/// <summary>Where declared config values are read from: the game's mods, BaseLib and files. The recorder's is live.</summary>
public interface IDeclaredConfigSource
{
    /// <summary>
    /// A BaseLib config property of the mod (<c>ModConfigRegistry.Get(mod)</c>, the static property of that name), as
    /// BaseLib stores it: the invariant string of its <c>TypeDescriptor</c> converter. Null when there is none.
    /// </summary>
    string? BaseLibValue(string mod, string name);

    /// <summary>
    /// The text of a file under the mod's own folder (<paramref name="user"/> false) or the game's user data folder
    /// (true), by a relative path already checked by <see cref="DeclaredConfig.TryParseFile"/>. Null when it is missing.
    /// </summary>
    string? FileText(string mod, bool user, string relativePath);
}

/// <summary>
/// A source that lists a mod's settings by itself, so the mod need not declare them (spgn-spec E13 part C, scanned
/// config, ModState key 8). Each setting is a bare entry, read like a declared one.
/// </summary>
public interface ISettingsScan
{
    /// <summary>The settings the mod has in this source, in a stable order; null when the source has none for it.</summary>
    IReadOnlyList<string>? Settings(string mod);
}

/// <summary>
/// Part C of spgn-spec E13 (ModState key 4): the config values a mod declares in its manifest under
/// <c>"spgn": {"config": [...]}</c>. Each entry is a BaseLib config property name, or <c>mod:&lt;file&gt;#&lt;pointer&gt;</c> /
/// <c>user:&lt;file&gt;#&lt;pointer&gt;</c>, a JSON file in the mod's folder or the user data folder and an RFC 6901 pointer.
/// </summary>
public static class DeclaredConfig
{
    /// <summary>
    /// The declared entries of a manifest, or null when <paramref name="manifestJson"/> is not the manifest of
    /// <paramref name="id"/> or declares nothing. Entries that are not strings are ignored.
    /// </summary>
    public static List<string>? FromManifest(string manifestJson, string id)
    {
        JsonNode? root;
        try { root = JsonNode.Parse(manifestJson, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }); }
        catch (JsonException) { return null; }
        if (root is not JsonObject obj || obj["id"] is not JsonValue idValue || idValue.GetValueKind() != JsonValueKind.String
            || idValue.GetValue<string>() != id)
            return null;
        if (obj["spgn"] is not JsonObject spgn || spgn["config"] is not JsonArray config) return null;
        var entries = config.OfType<JsonValue>().Where(v => v.GetValueKind() == JsonValueKind.String)
            .Select(v => v.GetValue<string>()).Where(s => s.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        return entries.Count == 0 ? null : entries;
    }

    /// <summary>
    /// Whether a manifest has an <c>"spgn"</c> key at all. A manifest that has one speaks for itself, even with an
    /// empty or missing <c>config</c>: the built-in list is then not used.
    /// </summary>
    public static bool HasSpgnKey(string manifestJson, string id)
    {
        try
        {
            return JsonNode.Parse(manifestJson, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip })
                is JsonObject obj && obj["id"] is JsonValue v && v.GetValueKind() == JsonValueKind.String && v.GetValue<string>() == id
                && obj.ContainsKey("spgn");
        }
        catch (JsonException) { return false; }
    }

    /// <summary>
    /// The built-in declarations (the recorder's <c>ModDeclarations.json</c>): for each mod ID, the <c>config</c>
    /// entries of its <c>spgn</c> block, for mods whose manifest has none yet. Mods without an <c>spgn</c> block (only
    /// asks for their authors) are left out.
    /// </summary>
    public static Dictionary<string, List<string>> FromBuiltIn(string json)
    {
        var result = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        if (JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip })
                is not JsonObject root || root["mods"] is not JsonObject mods)
            return result;
        foreach (var (id, entry) in mods)
        {
            if (entry is not JsonObject mod || mod["spgn"] is not JsonObject spgn) continue;
            // The same shape as a manifest's block, so it goes through the manifest's own parser.
            var asManifest = new JsonObject { ["id"] = id, ["spgn"] = spgn.DeepClone() };
            if (FromManifest(asManifest.ToJsonString(), id) is { } entries) result[id] = entries;
        }
        return result;
    }

    /// <summary>
    /// A mod's entries: the declared ones first, in their order, then the scanned settings not declared too. Null when
    /// there are none.
    /// </summary>
    public static List<string>? Merge(IReadOnlyList<string>? declared, IReadOnlyList<string>? scanned)
    {
        var result = new List<string>(declared ?? Array.Empty<string>());
        var seen = new HashSet<string>(result, StringComparer.Ordinal);
        foreach (string s in scanned ?? Array.Empty<string>())
            if (s.Length > 0 && seen.Add(s)) result.Add(s);
        return result.Count == 0 ? null : result;
    }

    /// <summary>
    /// Parses a file entry, <c>mod:&lt;file&gt;#&lt;pointer&gt;</c> or <c>user:&lt;file&gt;#&lt;pointer&gt;</c>. False for a BaseLib
    /// property name. <paramref name="valid"/> is false for a file entry whose path is refused: empty, rooted, with a
    /// drive letter or a <c>..</c> segment, or with a pointer that does not start with <c>/</c> (an empty pointer is
    /// the whole file).
    /// </summary>
    public static bool TryParseFile(string entry, out bool user, out string path, out string pointer, out bool valid)
    {
        user = false;
        path = pointer = "";
        valid = false;
        string rest;
        if (entry.StartsWith("mod:", StringComparison.Ordinal)) rest = entry[4..];
        else if (entry.StartsWith("user:", StringComparison.Ordinal)) { user = true; rest = entry[5..]; }
        else return false;
        int hash = rest.IndexOf('#');
        path = hash < 0 ? rest : rest[..hash];
        pointer = hash < 0 ? "" : rest[(hash + 1)..];
        valid = path.Length > 0 && !path.Contains(':') && !path.StartsWith('/') && !path.StartsWith('\\')
                && path.Split('/', '\\').All(s => s != ".." && s.Length > 0)
                && (pointer.Length == 0 || pointer.StartsWith('/'));
        return true;
    }

    /// <summary>The node an RFC 6901 pointer names, or null when it names none.</summary>
    public static bool TryResolve(JsonNode? root, string pointer, out JsonNode? found)
    {
        found = root;
        if (pointer.Length == 0) return true;
        foreach (string raw in pointer[1..].Split('/'))
        {
            string token = raw.Replace("~1", "/").Replace("~0", "~");
            switch (found)
            {
                case JsonObject obj when obj.TryGetPropertyValue(token, out var child):
                    found = child;
                    break;
                case JsonArray arr when int.TryParse(token, System.Globalization.NumberStyles.None, null, out int i) && i < arr.Count
                                        && (token == "0" || !token.StartsWith('0')):
                    found = arr[i];
                    break;
                default:
                    found = null;
                    return false;
            }
        }
        return true;
    }

    /// <summary>
    /// The declared values of each mod, as ModState key 4: mod ID → entry → value (BaseLib values as text, file values
    /// as JSON in CBOR form), in the order given. Null when there are none. A value under a private name, holding a
    /// local path, or over <see cref="ModStateRecord.MaxValueBytes"/> of CBOR is left out and named in
    /// <paramref name="left"/> as <c>"&lt;mod ID&gt; config &lt;entry&gt;: &lt;reason&gt;"</c>. Entries that cannot be read are
    /// added to <paramref name="unread"/> (for the log), not to the tape.
    /// </summary>
    public static TMap? Read(IEnumerable<(string Mod, IReadOnlyList<string> Entries)> declared, IDeclaredConfigSource source,
        ModStatePrivacy privacy, List<string> left, List<string> unread)
    {
        var result = new TMap();
        foreach (var (mod, entries) in declared)
        {
            var values = new TMap();
            foreach (string entry in entries)
            {
                string at = $"{mod} config {entry}";
                JsonNode? value;
                string? reason = null;
                try
                {
                    if (TryParseFile(entry, out bool user, out string path, out string pointer, out bool valid))
                    {
                        if (!valid) { unread.Add($"{at}: path refused"); continue; }
                        if (source.FileText(mod, user, path) is not { } text) { unread.Add($"{at}: file not found"); continue; }
                        if (!TryResolve(JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }),
                                pointer, out value)) { unread.Add($"{at}: pointer not found"); continue; }
                        if (Private(path + pointer, value, privacy) is { } why) reason = why;
                    }
                    else
                    {
                        if (source.BaseLibValue(mod, entry) is not { } text) { unread.Add($"{at}: no such BaseLib config property"); continue; }
                        value = JsonValue.Create(text);
                        if (Private(entry, value, privacy) is { } why) reason = why;
                    }
                }
                catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    unread.Add($"{at}: {ex.Message}");
                    continue;
                }
                if (reason != null) { left.Add($"{at}: {reason}"); continue; }
                object? cbor = ModStateJson.ToCbor(value);
                int size = CborEncoder.Encode(cbor).Length;
                if (size > ModStateRecord.MaxValueBytes) { left.Add($"{at}: too large ({size} bytes)"); continue; }
                values.Add(entry, cbor);
            }
            if (values.Count > 0) result.Add(mod, values);
        }
        return result.Count == 0 ? null : result;
    }

    /// <summary>Why a declared value is left out by the privacy rules (E13 section 6), or null when it is kept.</summary>
    private static string? Private(string name, JsonNode? value, ModStatePrivacy privacy)
    {
        if (ModStatePrivacy.IsPrivateName(name)) return "private name";
        return Walk(value);

        string? Walk(JsonNode? node)
        {
            switch (node)
            {
                case JsonObject obj:
                    foreach (var (k, v) in obj)
                    {
                        if (ModStatePrivacy.IsPrivateName(k)) return "private name";
                        if (Walk(v) is { } why) return why;
                    }
                    return null;
                case JsonArray arr:
                    foreach (var item in arr)
                        if (Walk(item) is { } why) return why;
                    return null;
                case JsonValue v when v.GetValueKind() == JsonValueKind.String && privacy.HasLocalPath(v.GetValue<string>()):
                    return "local path";
                default:
                    return null;
            }
        }
    }

    /// <summary>The key 6 entry that says a mod's state was left out by the recorder config <c>mod_state_exclude</c>.</summary>
    public static string Excluded(string mod) => $"{mod}: excluded";
}
