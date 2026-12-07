using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using HarmonyLib;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Managers;
using MegaCrit.Sts2.Core.Saves.Runs;
using Spgn;

namespace CairnPlayback;

/// <summary>
/// Cairn E13 part B in a replay: the mod-owned parts of the run save (ModState, record kind 14) and their digest on
/// room-entry boundaries (boundary key 30). One per replay of a tape that has either.
/// <list type="bullet">
/// <item>Each ModState record is applied at its place in the tape: the recorded saved properties of each entry are put
/// back on the live model its pointer names with the game's <c>SavedProperties.Fill</c>. Members other than
/// <c>props</c> (BaseLib <c>save_dict_*</c>, RitsuLib's <c>_ritsulib</c>) are reported and not applied: only a reload
/// through the game's resume path reaches them.</item>
/// <item>The replay runs with saving off, so at each point the game would save, the run's own <c>ToSave()</c> stands in
/// for the save file. At each room entry its digest is compared with the recorded one.</item>
/// </list>
/// </summary>
internal sealed class ModStateReplay
{
    private static readonly Dictionary<string, SavedModel?> Models = new(StringComparer.Ordinal);

    private readonly ModSaveWalker _walker = new(LookupModel);
    private readonly ModStatePrivacy _privacy = new(LocalFolders());
    // Each save as JSON, taken at its save point: a SerializableRun shares some lists with the live run (the map point
    // history), so a later change (a reward taken after the fight-end save) would show in it if it were read later
    // (D666EULNXUTP floor 17: the act's first room has no entry save, so the fight-end save is compared).
    private string? _sinceRoomEntry;
    private readonly List<string?> _roomEntrySaves = new();
    private TapeModState? _lastRecorded;

    // The tape's built-up mod state up to the record applied last (occasion 1 or 2, then each occasion 3).
    private readonly ModStateBuiltUp _builtUp;

    private ModStateReplay(int records, int digests, HashSet<string> excluded, TapeModState? firstConfig, string? otherSeatLine,
        IReadOnlyList<TapeModifierProps?>? e10)
    {
        _builtUp = new ModStateBuiltUp(e10);
        Records = records;
        Digests = digests;
        Excluded = excluded;
        _firstConfig = firstConfig;
        OtherSeatLine = otherSeatLine;
    }

    /// <summary>
    /// Set when a co-op replay is seen from a teammate's seat: the declared config is the recording player's, so none of
    /// it is applied to the local game, and this is the one line that says so.
    /// </summary>
    public string? OtherSeatLine { get; }

    // The first record with declared config (part C), applied before the run starts.
    private readonly TapeModState? _firstConfig;

    /// <summary>
    /// Mods whose state the recorder's <c>mod_state_exclude</c> left out (key 6 <c>"&lt;id&gt;: excluded"</c>): not
    /// recorded on purpose, and left out of the replay's digests as they were out of the recorded ones.
    /// </summary>
    public HashSet<string> Excluded { get; }

    /// <summary>Declared config values in the first record that has any (part C).</summary>
    public int ConfigValues => _firstConfig?.Config.Count ?? 0;

    /// <summary>
    /// Applies the first recorded config (part C) before the run starts: mods read their config when the run launches
    /// (Downfall's <c>PrismaticOption</c> in a <c>RunManager.Launch</c> postfix), so a record's own place is too late.
    /// </summary>
    public IEnumerable<string> ApplyConfigBeforeRun()
    {
        if (_firstConfig == null || OtherSeatLine != null) return Array.Empty<string>();
        var lines = DeclaredConfigReplay.Apply(_firstConfig.Config);
        var result = lines.Select(l => "  " + l).ToList();
        if (DeclaredConfigReplay.Summary(lines, _firstConfig.Scanned) is { } summary) result.Add(summary);
        return result;
    }

    /// <summary>ModState records on the tape.</summary>
    public int Records { get; }

    /// <summary>Room-entry boundaries with a digest on the tape.</summary>
    public int Digests { get; }

    /// <summary>Null when the tape has no mod state: no ModState record and no room-entry digest.</summary>
    public static ModStateReplay? For(ReplayScript script)
    {
        if (script.Tape is not { } tape) return null;
        var modStates = tape.Records.Select(TapeModState.From).OfType<TapeModState>().ToList();
        int digests = tape.Records.Count(r => r is BoundaryRecord { Type: BoundaryType.RoomEnter } b && RecordedDigest(b) != null);
        var excluded = modStates.SelectMany(m => m.Excluded).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var firstConfig = modStates.FirstOrDefault(m => m.Config.Count > 0);
        string? otherSeat = firstConfig == null || script.RecordingPlayerId is not { } recording || script.LocalPlayerId is not { } local
            ? null
            : DeclaredConfigReplay.OtherSeatLine(script.ViewsAnotherPlayer, script.SlotOf(recording), script.SlotOf(local), firstConfig.Config.Count);
        return modStates.Count + digests == 0
            ? null
            : new ModStateReplay(modStates.Count, digests, excluded, firstConfig, otherSeat, tape.Header.RunParams.ModifierProps);
    }

    /// <summary>
    /// Refuses a tape that keeps run state of a mod this game has not loaded (spgn-spec E13 design 7.1): its replay
    /// would start that state from nothing.
    /// </summary>
    public static void CheckMods(ReplayScript script)
    {
        if (script.Tape is not { } tape) return;
        var loaded = LoadedModIds();
        var missing = tape.Records.Select(TapeModState.From).OfType<TapeModState>()
            .SelectMany(m => m.Mods).Distinct(StringComparer.Ordinal).Where(id => !loaded.Contains(id)).ToList();
        if (missing.Count > 0)
            throw new InvalidOperationException($"This tape keeps run state of {string.Join(", ", missing)}, which this game has not loaded. " +
                                                "Load the same mods to replay it.");
    }

    // ---------------------------------------------------------------- the save the game would write

    /// <summary>The game would save now (a replay runs with saving off): keep the run as it would have been saved.</summary>
    public void OnSave(AbstractRoom? preFinishedRoom)
    {
        try { _sinceRoomEntry = JsonSerializationUtility.ToJson(RunManager.Instance.ToSave(preFinishedRoom)); }
        catch (Exception ex) { ModEntry.LogError($"Mod state: could not take the run's save: {ex.Message}"); }
    }

    /// <summary>Called on each room entry, before the boundary is observed: the latest save is that room's entry save.</summary>
    public void OnRoomEntered()
    {
        _roomEntrySaves.Add(_sinceRoomEntry);
        _sinceRoomEntry = null;
    }

    /// <summary>
    /// Compares the recorded digest of a room-entry boundary with the replay's (the <paramref name="ordinal"/>-th room
    /// entry, from 0). Null when they agree or cannot be compared (the replay's game did not save on the way in, as on a
    /// loaded start); otherwise what differs.
    /// </summary>
    public string? CheckRoomEntry(BoundaryRecord boundary, int ordinal)
    {
        if (boundary.Producer != TapeProducer.Ours) return null;
        var save = ordinal >= 0 && ordinal < _roomEntrySaves.Count ? _roomEntrySaves[ordinal] : null;
        if (save == null) { _notCompared++; return null; }
        List<SaveEntry> live;
        try { live = Entries(save); }
        catch (Exception ex) { _differing++; return $"mod state could not be read from the replay's run: {ex.Message}"; }
        uint? replayed = ModStateDigest.Compute(live), recorded = RecordedDigest(boundary);
        _compared++;
        if (replayed == recorded) return null;
        _differing++;
        string what = recorded == null
            ? $"the replay has mod state ({string.Join(", ", live.Select(e => e.Pointer))}), the recording had none"
            : replayed == null
                ? $"mod state digest {recorded:x8} recorded, the replay has no mod state"
                : $"mod state digest {replayed:x8}, recorded {recorded:x8}";
        if (_lastRecorded is { } last && FirstDifference(last.Entries, live) is { } diff)
            what += $"; against ModState #{last.Record.Index}: {diff}";
        return what;
    }

    private int _compared, _differing, _notCompared;
    private bool _summaryLogged;

    /// <summary>
    /// One line for the replay log, the first time it is asked for (null after that): how many room-entry digests were
    /// compared. A room entry with no save to compare is counted, since it is skipped without a divergence.
    /// </summary>
    public string? Summary()
    {
        if (_summaryLogged) return null;
        _summaryLogged = true;
        return $"Mod state digests: {_compared} of {Digests} recorded compared, {_differing} differ"
               + (_notCompared > 0 ? $", {_notCompared} not compared (the replay's game did not save on the way in)" : "");
    }

    private static uint? RecordedDigest(BoundaryRecord b) =>
        b.Producer == TapeProducer.Ours && b.Raw.Long(30) is long v ? (uint)v : null;

    /// <summary>The mod-owned entries of a run save, after the privacy rules, as the recorder picks them.</summary>
    internal List<SaveEntry> Entries(string saveJson) => EntriesOf(saveJson, _walker, _privacy, Excluded);

    /// <summary>
    /// The mod-owned entries of a run save, without those of <paramref name="excluded"/> mods (as the recorder leaves
    /// out the mods its <c>mod_state_exclude</c> names), after the privacy rules.
    /// </summary>
    internal static List<SaveEntry> EntriesOf(string saveJson, ModSaveWalker walker, ModStatePrivacy privacy, ISet<string>? excluded = null)
    {
        var root = JsonNode.Parse(saveJson, documentOptions: new JsonDocumentOptions { MaxDepth = 256 })
                   ?? throw new JsonException("The run save is empty.");
        var omitted = new List<string>();
        return walker.Walk(root)
            .Where(e => e.Mod == null || excluded == null || !excluded.Contains(e.Mod))
            .Select(e => privacy.Filter(e, omitted)).OfType<SaveEntry>().ToList();
    }

    /// <summary>
    /// The first entry where the replay differs from a ModState record, by location and saved-property names only.
    /// A hint: the record may be older than the room entry, and a recorded entry may lack what the size cap left out.
    /// </summary>
    internal static string? FirstDifference(IEnumerable<SaveEntry> recorded, IEnumerable<SaveEntry> live)
    {
        var liveBy = live.ToDictionary(e => e.Pointer, StringComparer.Ordinal);
        foreach (var r in recorded)
        {
            if (!liveBy.TryGetValue(r.Pointer, out var l)) return $"{r.Pointer} is missing in the replay";
            foreach (var (name, value) in r.Members)
            {
                var other = l.Members[name];
                if (name == "props" && value is JsonObject rp && other is JsonObject lp)
                {
                    var names = UnequalProps(rp, lp);
                    if (names.Count > 0) return $"{r.Pointer} saved properties {string.Join(", ", names)} differ";
                }
                else if (!JsonNode.DeepEquals(value, other)) return $"{r.Pointer}/{ModStateJson.Escape(name)} differs";
            }
        }
        return null;
    }

    /// <summary>Names of the recorded saved properties whose value is not the same in <paramref name="live"/>.</summary>
    /// <summary>
    /// For an entry with no live model: the same entry in the replay's own save, if it is there. A mod may add a model
    /// only to the save it writes, not to the live run (seen: a modifier added in a <c>RunManager.ToSave</c> postfix
    /// [source]). There is nothing live to put its state back into; the mod builds it again from its own state, so the
    /// replay's save is compared instead. Null when the replay's save lacks it too.
    /// </summary>
    private (string Line, bool Differs)? SaveOnly(SaveEntry entry)
    {
        SaveEntry? saved;
        try { saved = Entries(JsonSerializationUtility.ToJson(RunManager.Instance.ToSave(null))).FirstOrDefault(e => e.Pointer == entry.Pointer); }
        catch (Exception ex) { ModEntry.LogError($"Mod state: could not take the run's save: {ex.Message}"); return null; }
        if (saved == null) return null;
        var differing = entry.Members["props"] is JsonObject props ? UnequalProps(props, saved.Members["props"] as JsonObject) : new List<string>();
        return differing.Count == 0
            ? ($"{entry.Pointer}: only in the run's save, not a live model (the mod adds it when the run is saved); the replay's save has it as recorded", false)
            : ($"{entry.Pointer}: only in the run's save, not a live model (the mod adds it when the run is saved); the replay's save differs now in {string.Join(", ", differing)}, which the room-entry digests check", true);
    }

    internal static List<string> UnequalProps(JsonObject recorded, JsonObject? live)
    {
        var names = new List<string>();
        foreach (var (group, list) in recorded)
        {
            if (list is not JsonArray items) continue;
            var liveItems = (live?[group] as JsonArray)?.OfType<JsonObject>().ToList() ?? new List<JsonObject>();
            foreach (var item in items.OfType<JsonObject>())
            {
                string name = item["name"]?.GetValue<string>() ?? "";
                var match = liveItems.FirstOrDefault(i => i["name"]?.GetValue<string>() == name);
                if (match == null || !JsonNode.DeepEquals(item["value"], match["value"])) names.Add(name);
            }
        }
        return names;
    }

    // ---------------------------------------------------------------- applying a ModState record

    /// <summary>Puts each entry's recorded saved properties back on the live model its pointer names.</summary>
    public async Task<bool> ApplyAsync(ReplayController controller, ReplayStep step, TapeModState record)
    {
        _lastRecorded = record;
        string occasion = record.Occasion switch
        {
            TapeModState.OccasionRunStart => "run start",
            TapeModState.OccasionResume => "resume",
            TapeModState.OccasionChanged => "changed",
            _ => $"occasion {record.Occasion}",
        };
        var leftOut = record.Left.Where(l => !record.Excluded.Any(x => l == x + ": excluded")).ToList();
        controller.Log.Line($"#{record.Record.Index} step {step.Number}: mod state ({occasion}), {record.Entries.Count} entr{(record.Entries.Count == 1 ? "y" : "ies")}"
            + (record.Removed.Count > 0 ? $", {record.Removed.Count} removed" : "")
            + (record.Config.Count > 0 ? $", {record.Config.Count} mod config value(s)" + (OtherSeatLine != null ? " (the recording player's; not applied)" : "") : "")
            + (record.Excluded.Count > 0 ? $"; not recorded on purpose (the recorder's mod_state_exclude): {string.Join(", ", record.Excluded)}" : "")
            + (leftOut.Count > 0 ? $"; the recording left out {string.Join("; ", leftOut)}" : ""));
        // Part C: the config this record holds. The first such record was applied before the run started; a later one
        // (a resume) is applied here, and only what differs changes.
        if (record.Config.Count > 0 && record.Record.Index != _firstConfig?.Record.Index && OtherSeatLine == null)
        {
            var lines = DeclaredConfigReplay.Apply(record.Config);
            foreach (string line in lines) controller.Log.Line("  " + line);
            if (DeclaredConfigReplay.Summary(lines, record.Scanned) is { } summary) controller.Log.Line(summary);
        }
        // Entries a replay cannot put back are listed once, by member: ones with no saved properties (BaseLib's
        // save_dict_* on every card), and ones outside the run's live models (cards copied into the map point history,
        // which the replay writes itself). The room-entry digest still compares them.
        var notApplied = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var entry in record.Entries)
        {
            if (entry.Members["props"] is not JsonObject || !IsLivePointer(entry.Pointer))
            {
                string where = IsLivePointer(entry.Pointer) ? "" : " outside the live run";
                foreach (var member in entry.Members.Select(kv => kv.Key))
                    notApplied[member + where] = notApplied.GetValueOrDefault(member + where) + 1;
                continue;
            }
            // A model that is only in the save (see SaveOnly) needs no wait. Otherwise a mod may add its model a little
            // after the game's own save (ARAM: Mayhem adds its modifier after
            // NGame.StartRun completes), so wait for it.
            AbstractModel? model = Resolve(RunManager.Instance.DebugOnlyGetState(), entry.Pointer);
            var saveOnly = model == null ? SaveOnly(entry) : null;
            if (model == null && saveOnly == null)
                await controller.WaitUntilAsync(() => (model = Resolve(RunManager.Instance.DebugOnlyGetState(), entry.Pointer)) != null, 10);
            if (model == null)
            {
                if ((saveOnly ?? SaveOnly(entry)) is { } only)
                {
                    // Nothing can be put back into it, and the replay's save is taken at another moment than the recorder's
                    // (a mod may fill it in a little later): the room-entry digests compare it. A note only.
                    controller.Log.Line("  " + only.Line);
                    continue;
                }
                controller.Diverge(step, "mod state", $"{entry.Pointer} is not in the replay's run; its recorded state is not applied", pause: false);
                continue;
            }
            foreach (var member in entry.Members.Select(kv => kv.Key).Where(k => k != "props"))
                notApplied[member] = notApplied.GetValueOrDefault(member) + 1;
            if (entry.Members["props"] is not JsonObject props) continue;
            try
            {
                int count = props.Sum(g => (g.Value as JsonArray)?.Count ?? 0);
                // Setters of saved properties can do more than set a value (ARAM: Mayhem restores its configuration in
                // one), so a model already as recorded is left alone.
                var differing = UnequalProps(props, LiveProps(model));
                if (differing.Count == 0)
                {
                    controller.Log.Line(record.Occasion == TapeModState.OccasionChanged
                        ? $"  {entry.Pointer} ({model.Id}): changed saved properties {string.Join(", ", ModStateChanges.PropNames(props))} already as recorded (the replay rebuilt them)"
                        : $"  {entry.Pointer} ({model.Id}): {count} saved properties already as recorded");
                    continue;
                }
                if (record.Occasion == TapeModState.OccasionChanged && differing.Count < count)
                {
                    // A change record: only the properties that differ are set; the others the replay rebuilt itself.
                    var same = ModStateChanges.PropNames(props).Where(n => !differing.Contains(n)).ToList();
                    controller.Log.Line($"  {entry.Pointer} ({model.Id}): changed saved properties {string.Join(", ", same)} already as recorded (the replay rebuilt them)");
                    props = OnlyProps(props, differing);
                    count = differing.Count;
                }
                var saved = JsonSerializer.Deserialize(props.ToJsonString(), SavedPropertiesInfo())
                            ?? throw new JsonException("no saved properties");
                saved.Fill(model);
                var unequal = UnequalProps(props, LiveProps(model));
                if (unequal.Count > 0)
                    controller.Diverge(step, "mod state", $"{entry.Pointer} ({model.Id}): saved properties {string.Join(", ", unequal)} did not take the recorded value", pause: false);
                else
                    controller.Log.Line($"  {entry.Pointer} ({model.Id}): {count} saved properties put back as recorded");
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException or NotSupportedException)
            {
                controller.Diverge(step, "mod state", $"{entry.Pointer} ({model.Id}): could not apply the recorded saved properties: {ex.Message}", pause: false);
            }
        }
        // Key 7 (occasion 3): what disappeared. A saved property of a live model is cleared to the value at which the
        // game leaves it out of the save; a whole entry or another member cannot be taken away during a replay.
        var before = _builtUp.State;
        _builtUp.Apply(record);
        foreach (var removed in record.Removed)
        {
            string pointer = removed[0];
            List<string> names = removed switch
            {
                [_, "props", var name] => new List<string> { name },
                [_, "props"] => ModStateChanges.PropNames(before.FirstOrDefault(e => e.Pointer == pointer)?.Members["props"]),
                _ => new List<string>(),
            };
            if (names.Count == 0 || !IsLivePointer(pointer))
            {
                string what = removed.Length == 1 ? "removed entry" : $"removed {removed[1]}";
                string where = IsLivePointer(pointer) ? "" : " outside the live run";
                notApplied[what + where] = notApplied.GetValueOrDefault(what + where) + 1;
                continue;
            }
            if (Resolve(RunManager.Instance.DebugOnlyGetState(), pointer) is not { } model)
            {
                controller.Diverge(step, "mod state", $"{pointer} is not in the replay's run; its removed saved properties are not cleared", pause: false);
                continue;
            }
            foreach (string name in names)
            {
                if (!ModStateChanges.PropNames(LiveProps(model)).Contains(name))
                {
                    controller.Log.Line($"  {pointer} ({model.Id}): saved property {name} already gone, as recorded (the replay rebuilt it)");
                    continue;
                }
                string? problem = ClearSavedProperty(model, name);
                if (problem == null && ModStateChanges.PropNames(LiveProps(model)).Contains(name))
                    problem = "it is still saved after clearing";
                if (problem != null)
                    controller.Diverge(step, "mod state", $"{pointer} ({model.Id}): saved property {name} disappeared in the recording, not in the replay: {problem}", pause: false);
                else
                    controller.Log.Line($"  {pointer} ({model.Id}): saved property {name} cleared, as recorded");
            }
        }
        if (notApplied.Count > 0)
            controller.Log.Line($"  not applied (only saved properties of the run's live models can be put back during a replay): "
                                + string.Join(", ", notApplied.Select(kv => $"{kv.Key} x{kv.Value}")));
        return true;
    }

    /// <summary>A copy of a <c>props</c> object with only the named saved properties.</summary>
    internal static JsonObject OnlyProps(JsonObject props, ICollection<string> names)
    {
        var result = new JsonObject();
        foreach (var (group, node) in props)
        {
            if (node is not JsonArray items) continue;
            var kept = items.OfType<JsonObject>().Where(i => i["name"] is JsonValue n && names.Contains(n.ToString())).Select(i => i.DeepClone()).ToArray();
            if (kept.Length > 0) result[group] = new JsonArray(kept);
        }
        return result;
    }

    /// <summary>
    /// Sets a <c>[SavedProperty]</c> to the value at which the game leaves it out of the save, as its condition says
    /// (<c>SerializationConditionExtensions.ShouldSerialize</c>): the property's default on a new instance, the type's
    /// default, or an empty collection. Null when done; otherwise why not (an always-saved property, or none by that name).
    /// </summary>
    internal static string? ClearSavedProperty(object model, string name)
    {
        var property = model.GetType().GetProperty(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
        if (property == null || property.SetMethod == null) return "no settable property by that name";
        if (property.GetCustomAttributes(typeof(SavedPropertyAttribute), true).FirstOrDefault() is not SavedPropertyAttribute saved)
            return "not a saved property";
        object? value;
        switch (saved.defaultBehaviour)
        {
            case SerializationCondition.SaveIfNotPropertyDefault:
                value = AccessTools.Method(typeof(SerializationConditionExtensions), "GetMemberDefaultValue")?.Invoke(null, new object[] { property })
                        ?? (property.PropertyType.IsValueType ? Activator.CreateInstance(property.PropertyType) : null);
                break;
            case SerializationCondition.SaveIfNotTypeDefault:
                value = property.PropertyType.IsValueType ? Activator.CreateInstance(property.PropertyType) : null;
                break;
            case SerializationCondition.SaveIfNotCollectionEmptyOrNull:
                var type = property.PropertyType;
                value = type.IsArray ? Array.CreateInstance(type.GetElementType()!, 0)
                    : type.GetConstructor(Type.EmptyTypes) != null ? Activator.CreateInstance(type) : null;
                break;
            default:
                return "the game always saves it";
        }
        property.SetValue(model, value);
        return null;
    }

    /// <summary>Whether a save pointer has the shape of a live model <see cref="Resolve"/> can find.</summary>
    internal static bool IsLivePointer(string pointer) =>
        System.Text.RegularExpressions.Regex.IsMatch(pointer, @"^/(modifiers/\d+|players/\d+/(relics/\d+|deck/\d+(/enchantment)?))$");

    private static JsonTypeInfo<SavedProperties> SavedPropertiesInfo() =>
        (JsonTypeInfo<SavedProperties>)JsonSerializationUtility.Options.GetTypeInfo(typeof(SavedProperties));

    /// <summary>
    /// A live model's props as the save writes them (its <c>ToSerializable().Props</c>), so values a mod adds there in a
    /// postfix count, as they do in the recorded save.
    /// </summary>
    private static JsonObject? LiveProps(AbstractModel model)
    {
        var props = model switch
        {
            ModifierModel m => m.ToSerializable().Props,
            RelicModel r => r.ToSerializable().Props,
            CardModel c => c.ToSerializable().Props,
            EnchantmentModel e => e.ToSerializable().Props,
            _ => SavedProperties.From(model),
        };
        return props is { } p ? JsonNode.Parse(JsonSerializer.Serialize(p, SavedPropertiesInfo())) as JsonObject : null;
    }

    /// <summary>
    /// The live model a save pointer names: <c>/modifiers/i</c>, <c>/players/p/relics/i</c>, <c>/players/p/deck/i</c>
    /// and <c>/players/p/deck/i/enchantment</c>, in the order <c>RunManager.ToSave</c> writes them. Null for anything
    /// else, or when it is not there.
    /// </summary>
    internal static AbstractModel? Resolve(RunState? state, string pointer)
    {
        if (state == null || !pointer.StartsWith('/')) return null;
        var t = pointer[1..].Split('/').Select(ModStateJson.Unescape).ToArray();
        static int? Index(string s) => int.TryParse(s, System.Globalization.NumberStyles.None, null, out int i) ? i : null;
        static T? At<T>(IReadOnlyList<T> list, int? i) where T : class => i is { } n && n < list.Count ? list[n] : null;
        switch (t)
        {
            case ["modifiers", var i]:
                return At(state.Modifiers, Index(i));
            case ["players", var p, "relics", var i]:
                return At(state.Players, Index(p)) is { } owner ? At(owner.Relics, Index(i)) : null;
            case ["players", var p, "deck", var i]:
                return At(state.Players, Index(p)) is { } player ? At(player.Deck.Cards, Index(i)) : null;
            case ["players", var p, "deck", var i, "enchantment"]:
                return At(state.Players, Index(p)) is { } holder ? At(holder.Deck.Cards, Index(i))?.Enchantment : null;
            default:
                return null;
        }
    }

    // ---------------------------------------------------------------- the game's models and mods

    private static HashSet<string> LoadedModIds() =>
        ModManager.GetLoadedMods().Select(m => m.manifest?.id).OfType<string>().ToHashSet(StringComparer.Ordinal);

    private static IEnumerable<string?> LocalFolders()
    {
        string? userData = null;
        try { userData = Godot.OS.GetUserDataDir(); }
        catch { /* only for the path rule; the home folder still applies */ }
        return new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), userData,
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        };
    }

    /// <summary>A model by its save ID, through <c>ModelDb</c>; the owning mod through <c>AssemblyInfo.ModForType</c>. As in the recorder.</summary>
    private static SavedModel? LookupModel(string id)
    {
        lock (Models)
        {
            if (Models.TryGetValue(id, out var cached)) return cached;
            SavedModel? model = null;
            try
            {
                if (ModelDb.GetByIdOrNull<AbstractModel>(ModelId.Deserialize(id)) is { } found)
                {
                    var type = found.GetType();
                    var mod = AssemblyInfo.ModForType(type, out bool isBaseGame);
                    model = new SavedModel(mod?.manifest?.id, !isBaseGame,
                        ModSaveWalker.GameSavedPropertyNames(type, typeof(AbstractModel).Assembly));
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                ModEntry.LogError($"Could not look up model {id} for mod state: {ex.Message}");
            }
            return Models[id] = model;
        }
    }
}

/// <summary>
/// The run save the game would write during a replay, which runs with saving off: <c>RunSaveManager.SaveRun</c> still
/// runs at every save point and writes nothing when the run should not save.
/// </summary>
[HarmonyPatch(typeof(RunSaveManager), nameof(RunSaveManager.SaveRun), new[] { typeof(AbstractRoom) })]
internal static class ReplaySavePoint
{
    [HarmonyPrefix]
    public static void Prefix(AbstractRoom? preFinishedRoom)
    {
        if (ReplayController.Active is { IsDrivingRun: true, ModState: { } modState } && !RunManager.Instance.ShouldSave)
            modState.OnSave(preFinishedRoom);
        if (ReplayController.Active is { IsDrivingRun: true } && !RunManager.Instance.ShouldSave)
            StepBack.OnSavePoint(preFinishedRoom);
    }
}
