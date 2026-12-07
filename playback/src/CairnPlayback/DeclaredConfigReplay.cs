using System.ComponentModel;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using HarmonyLib;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Nodes;

namespace CairnPlayback;

/// <summary>
/// Cairn E13 part C in a replay: the config values mods declare in their manifests (ModState key 4).
/// <list type="bullet">
/// <item>A BaseLib config property is set in memory to its recorded value before the run starts (mods such as Downfall
/// read their config when the run launches), and again at a later record's place if it differs there. The player's
/// own value is put back when the replay stops and before the game quits, ahead of BaseLib's quit-time save, so the
/// replayed value never reaches the player's config file.</item>
/// <item>A <c>mod:</c> or <c>user:</c> file value is compared with the file and reported; Playback never writes the
/// player's files, and has no general way to hand a file value to a mod.</item>
/// <item>The values are the recording player's. A co-op tape watched from another player's seat applies none of them:
/// the local seat is that teammate's, whose config the tape does not hold (<see cref="OtherSeatLine"/>).</item>
/// </list>
/// </summary>
internal static class DeclaredConfigReplay
{
    private sealed record Applied(string Mod, string Name, PropertyInfo Property, object? PlayerValue, object? ReplayValue);

    // Properties set by the replay, with the player's own values; one per property, the first value kept.
    private static readonly List<Applied> AppliedValues = new();
    private static readonly object Lock = new();

    /// <summary>
    /// The one log line for declared config not applied because the replay is seen from a seat other than the recording
    /// player's; null from the recording player's own seat, where the values are applied.
    /// </summary>
    internal static string? OtherSeatLine(bool viewsAnotherPlayer, int recordingSlot, int localSlot, int values) =>
        viewsAnotherPlayer
            ? $"Mod config declared by the mods ({values} value(s)): the recorded config belongs to player {recordingSlot + 1}, who recorded the tape, "
              + $"not to player {localSlot + 1}, whose seat this replay is seen from; not applied (the local game keeps its own config)."
            : null;

    /// <summary>Applies the recorded values; one log line per value.</summary>
    public static List<string> Apply(IEnumerable<DeclaredValue> values)
    {
        var lines = new List<string>();
        var loaded = ModManager.GetLoadedMods().Where(m => m.manifest?.id != null)
            .GroupBy(m => m.manifest!.id!, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        foreach (var value in values)
        {
            string at = $"{value.Mod} config {value.Entry}";
            try
            {
                if (!loaded.TryGetValue(value.Mod, out var mod)) lines.Add($"{at}: the mod is not loaded; not applied");
                else if (value.IsFile) lines.Add($"{at}: {CompareFile(value, mod)}");
                else lines.Add($"{at}: {ApplyBaseLib(value)}");
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                lines.Add($"{at}: could not be applied: {(ex as TargetInvocationException)?.InnerException?.Message ?? ex.Message}");
            }
        }
        return lines;
    }

    /// <summary>
    /// One summary of <see cref="Apply"/>'s lines. It says how many values are in effect and which mods' values differ
    /// from the player's. It warns when some could not be applied: BaseLib not loaded, a mod missing, a property another
    /// version of the mod lacks, or a file value. <paramref name="scanned"/> is key 8, the mods whose settings are all on
    /// the tape. Null when there are no lines.
    /// </summary>
    internal static string? Summary(IReadOnlyList<string> lines, IReadOnlyCollection<string> scanned)
    {
        if (lines.Count == 0) return null;
        static string ModOf(string line) => line.Trim() is var t && t.IndexOf(" config ", StringComparison.Ordinal) is var i and > 0 ? t[..i] : t;
        static string Mods(IEnumerable<string> ls) => string.Join(", ", ls.Select(ModOf).Distinct(StringComparer.Ordinal));
        var failed = lines.Where(l => l.Contains("not applied", StringComparison.Ordinal) || l.Contains("could not be applied", StringComparison.Ordinal)
                                      || l.Contains("not compared", StringComparison.Ordinal)).ToList();
        var differed = lines.Where(l => l.Contains("applied for the replay (the player has", StringComparison.Ordinal)).ToList();
        string text = $"Mod config: {lines.Count - failed.Count} of {lines.Count} value(s) in effect for the replay";
        if (scanned.Count > 0) text += $" (all BaseLib settings of {string.Join(", ", scanned)} are on the tape)";
        if (differed.Count > 0)
            text += $"; {differed.Count} differ from the player's own ({Mods(differed)}), and a mod that reads its settings only when the game launches may still use the player's";
        if (failed.Count > 0)
            text += $". Warning: {failed.Count} could not be applied ({Mods(failed)}); the replay may diverge where they matter";
        return text + ".";
    }

    /// <summary>Puts the player's own values back. Null when the replay set none.</summary>
    public static string? Restore()
    {
        lock (Lock)
        {
            if (AppliedValues.Count == 0) return null;
            var restored = new List<string>();
            var kept = new List<string>();
            foreach (var a in AppliedValues)
            {
                try
                {
                    // A value the player changed during the replay (in the mod's settings) is theirs: left as it is.
                    if (Equals(a.Property.GetValue(null), a.ReplayValue))
                    {
                        a.Property.SetValue(null, a.PlayerValue);
                        restored.Add($"{a.Mod} {a.Name}");
                    }
                    else kept.Add($"{a.Mod} {a.Name}");
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    ModEntry.LogError($"Could not put back the player's {a.Mod} config {a.Name}: {ex.Message}");
                }
            }
            AppliedValues.Clear();
            return "Mod config: the player's own values put back" + (restored.Count > 0 ? $" ({string.Join(", ", restored)})" : "")
                   + (kept.Count > 0 ? $"; changed during the replay, left as they are: {string.Join(", ", kept)}" : "");
        }
    }

    /// <summary>
    /// Sets a BaseLib config property (<c>ModConfigRegistry.Get(mod)</c>, the static property of that name) from the
    /// invariant string BaseLib stores, through the property type's <c>TypeDescriptor</c> converter, as BaseLib loads it.
    /// </summary>
    private static string ApplyBaseLib(DeclaredValue value)
    {
        if (value.Value is not string text) return "the recorded value is not text; not applied";
        var registry = AccessTools.TypeByName("BaseLib.Config.ModConfigRegistry");
        if (registry == null) return "BaseLib is not loaded; not applied";
        var get = registry.GetMethod("Get", BindingFlags.Public | BindingFlags.Static, new[] { typeof(string) });
        if (get?.Invoke(null, new object?[] { value.Mod }) is not { } config) return "the mod has no BaseLib config; not applied";
        var property = config.GetType().GetProperty(value.Entry, BindingFlags.Public | BindingFlags.Static);
        if (property?.GetMethod == null || property.SetMethod == null) return "the mod's config has no such property; not applied";
        var converter = TypeDescriptor.GetConverter(property.PropertyType);
        object? recorded = converter.ConvertFromInvariantString(text);
        lock (Lock)
        {
            object? current = property.GetValue(null);
            var earlier = AppliedValues.FirstOrDefault(a => a.Property == property);
            if (Equals(current, recorded)) return earlier == null ? $"{text}, as recorded" : $"{text}, as already applied";
            property.SetValue(null, recorded);
            if (earlier != null) AppliedValues[AppliedValues.IndexOf(earlier)] = earlier with { ReplayValue = recorded };
            else AppliedValues.Add(new Applied(value.Mod, value.Entry, property, current, recorded));
            // After an earlier record, `current` is that record's value; the player's own is the one kept back then.
            object? player = earlier != null ? earlier.PlayerValue : current;
            return AppliedLine(text, recorded, player, converter.ConvertToInvariantString(player));
        }
    }

    /// <summary>The log line for a value the replay set, naming the player's own value (not an earlier record's).</summary>
    internal static string AppliedLine(string text, object? recorded, object? player, string? playerText) =>
        Equals(player, recorded)
            ? $"{text} applied for the replay (the player's own value as well)"
            : $"{text} applied for the replay (the player has {playerText}; put back when the replay stops)";

    /// <summary>Compares a recorded file value with the file the mod reads now. Nothing is written.</summary>
    private static string CompareFile(DeclaredValue value, Mod mod)
    {
        bool user = value.Entry.StartsWith("user:", StringComparison.Ordinal);
        string rest = value.Entry[(user ? 5 : 4)..];
        int hash = rest.IndexOf('#');
        string path = hash < 0 ? rest : rest[..hash], pointer = hash < 0 ? "" : rest[(hash + 1)..];
        if (path.Length == 0 || path.Contains(':') || path.StartsWith('/') || path.StartsWith('\\') || path.Split('/', '\\').Any(s => s == ".."))
            return "path refused; not compared";
        string root = user ? Godot.OS.GetUserDataDir() : mod.path;
        string full = Path.GetFullPath(Path.Combine(root, path));
        if (!File.Exists(full)) return "the file is missing in this game; not applied (Playback does not write the player's files)";
        JsonNode? live = JsonNode.Parse(File.ReadAllText(full), documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        foreach (string raw in pointer.Length == 0 ? Array.Empty<string>() : pointer[1..].Split('/'))
        {
            string token = ModStateJson.Unescape(raw);
            live = live switch
            {
                JsonObject o => o[token],
                JsonArray a when int.TryParse(token, out int i) && i >= 0 && i < a.Count => a[i],
                _ => null,
            };
        }
        return JsonNode.DeepEquals(live, ModStateJson.FromCbor(value.Value))
            ? "as recorded"
            : "differs from the recording; not applied (Playback does not write the player's files, so the mod uses this game's value)";
    }
}

/// <summary>
/// The player's own config values go back before BaseLib saves every mod's config on quit
/// (<c>NGameQuitModConfigSavePatch</c>, a prefix of <c>NGame.Quit</c>): this prefix runs first.
/// </summary>
[HarmonyPatch(typeof(NGame), "Quit")]
internal static class RestoreConfigBeforeQuit
{
    [HarmonyPrefix, HarmonyPriority(Priority.First)]
    public static void Prefix()
    {
        if (DeclaredConfigReplay.Restore() is { } line) ModEntry.Log(line);
    }
}
