using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Spgn;

namespace SpgnDiff;

/// <summary>
/// Expected differences read from a JSON file (<c>--rules</c>), for comparisons the built-in rules do not cover, such
/// as a tape against its own re-record (a replay recorded again). Every difference no rule covers is unexpected.
/// The built-in rules (<see cref="ExpectedRules"/>, Spirebird against Cairn Recorder) apply on top only when
/// <see cref="BuiltinWhenRecordersDiffer"/> is set and the two tapes come from different recorders.
/// </summary>
public sealed class RuleFile
{
    [JsonPropertyName("description")] public string? Description { get; set; }

    /// <summary>Recorder names (header key 6) that are one recorder under different names, for example after a rename.</summary>
    [JsonPropertyName("same_recorder")] public List<string> SameRecorder { get; set; } = new();

    /// <summary>Also apply the built-in Spirebird-against-Cairn rules when the tapes come from different recorders.</summary>
    [JsonPropertyName("builtin_when_recorders_differ")] public bool BuiltinWhenRecordersDiffer { get; set; }

    /// <summary>
    /// When set, a key, or a record type (kind and key 2) the left tape never has, present only on the right is
    /// expected if the left tape's recorder is an older version of the same recorder (it did not write those yet) or
    /// another recorder. The value is the reason shown.
    /// </summary>
    [JsonPropertyName("newer_recorder_keys")] public string? NewerRecorderKeys { get; set; }

    /// <summary>
    /// When set, the left tape's records a replay does not perform are set aside before aligning, as expected: those a
    /// save and quit undid (<see cref="StepRole.Discarded"/>), the boundaries a resume re-emits
    /// (<see cref="StepRole.ResumeEcho"/>) and the session records themselves. The value is the reason shown.
    /// </summary>
    [JsonPropertyName("set_aside_replay_skipped")] public string? SetAsideReplaySkipped { get; set; }

    /// <summary>
    /// When set, two neighbouring records that are identical (timing keys aside) but in the other order on each side
    /// are expected: simultaneous inputs of co-op players can reach the game in either order. The value is the reason.
    /// </summary>
    [JsonPropertyName("swapped_neighbours")] public string? SwappedNeighbours { get; set; }

    [JsonPropertyName("rules")] public List<Rule> Rules { get; set; } = new();

    /// <summary>What a rule can depend on besides the values.</summary>
    /// <param name="LeftOlder">The left tape's recorder is an older version of the right tape's.</param>
    /// <param name="RightInProgress">The right tape is in progress (result 3): its replay stopped before the run's end.</param>
    /// <param name="AfterResume">The left record comes after a session record (a resume) on the left tape.</param>
    /// <param name="ByTeammate">
    /// The left record is a choice, action, claim or message of a player other than the one whose machine recorded the
    /// left tape (a co-op teammate).
    /// </param>
    public sealed record Context(bool LeftOlder, bool RightInProgress, bool AfterResume = false, bool ByTeammate = false);

    public sealed class Rule
    {
        /// <summary><c>header</c>, <c>record</c> (a key inside two aligned records) or <c>one_sided</c> (a record on one side only).</summary>
        [JsonPropertyName("where")] public string Where { get; set; } = "record";

        /// <summary>Record kind: a number or a <see cref="RecordKind"/> name; <c>*</c> or absent for every kind.</summary>
        [JsonPropertyName("kind")] public JsonElement? Kind { get; set; }

        /// <summary>
        /// The record's type (key 2): a boundary type name (<c>RunEnd</c>), an aux type (<c>action_resumed</c>), or for
        /// other kinds key 2 as text. Absent: any.
        /// </summary>
        [JsonPropertyName("type")] public string? Type { get; set; }
        /// <summary>Record keys (top level) whose value, as text, must equal the given one on the left record: <c>{"5": "NetMoveToMapCoordAction"}</c>.</summary>
        [JsonPropertyName("match")] public Dictionary<string, string> Match { get; set; } = new();

        internal bool MatchMatches(TapeRecord? record) => Match.Count == 0 || record != null && Match.All(kv =>
            long.TryParse(kv.Key, out long key) && record.Raw.Get(key)?.ToString() == kv.Value);


        /// <summary>Key path inside the header or the record (<c>9.1</c>, <c>22</c>); it covers everything inside it.</summary>
        [JsonPropertyName("path")] public string? Path { get; set; }

        /// <summary>
        /// <c>left</c> or <c>right</c>: for one_sided, the side the record is on; for header and record, the side the
        /// key is on while absent on the other. Absent: any difference.
        /// </summary>
        [JsonPropertyName("only_on")] public string? OnlyOn { get; set; }

        /// <summary>
        /// header and record: a regular expression. The rule covers a difference only when both values are strings that
        /// are equal once every match is removed (for example run-time object numbers inside a description).
        /// </summary>
        [JsonPropertyName("ignore_pattern")] public string? IgnorePattern { get; set; }

        /// <summary>Conditions that must all hold: <c>right_in_progress</c>, <c>after_resume</c>, <c>by_teammate</c>.</summary>
        [JsonPropertyName("when")] public List<string> When { get; set; } = new();

        [JsonPropertyName("reason")] public string Reason { get; set; } = "";

        private Regex? _pattern;

        internal bool ValuesMatch(object? left, object? right)
        {
            if (IgnorePattern == null) return true;
            if (left is not string a || right is not string b) return false;
            _pattern ??= new Regex(IgnorePattern, RegexOptions.Multiline);
            return _pattern.Replace(a, "") == _pattern.Replace(b, "");
        }

        internal bool KindMatches(int kind)
        {
            if (Kind is not { } k || k.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) return true;
            if (k.ValueKind == JsonValueKind.Number) return k.GetInt32() == kind;
            string s = k.GetString() ?? "*";
            return s == "*" || (Enum.TryParse<RecordKind>(s, true, out var named) && (int)named == kind);
        }

        internal bool TypeMatches(TapeRecord? record) => Type == null || record != null && record switch
        {
            BoundaryRecord b => b.Type.ToString() == Type,
            AuxRecord a => a.AuxType == Type,
            _ => record.Raw.Get(2)?.ToString() == Type,
        };

        internal bool PathCovers(string path) =>
            Path == null || path == Path || path.StartsWith(Path + ".", StringComparison.Ordinal) || path.StartsWith(Path + "[", StringComparison.Ordinal);

        internal bool SideMatches(bool leftAbsent, bool rightAbsent) => OnlyOn switch
        {
            null => true,
            "left" => rightAbsent && !leftAbsent,
            "right" => leftAbsent && !rightAbsent,
            _ => false,
        };

        internal bool Holds(Context ctx) => When.All(w => w switch
        {
            "right_in_progress" => ctx.RightInProgress,
            "after_resume" => ctx.AfterResume,
            "by_teammate" => ctx.ByTeammate,
            _ => false,
        });
    }

    private static readonly string[] Conditions = { "right_in_progress", "after_resume", "by_teammate" };

    public static RuleFile Load(string path)
    {
        var rules = JsonSerializer.Deserialize<RuleFile>(File.ReadAllText(path),
            new JsonSerializerOptions { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })
            ?? throw new FormatException($"{path} holds no rules");
        foreach (var r in rules.Rules)
        {
            if (r.Where is not ("header" or "record" or "one_sided")) throw new FormatException($"{path}: unknown where '{r.Where}'");
            if (string.IsNullOrWhiteSpace(r.Reason)) throw new FormatException($"{path}: a rule has no reason");
            if (r.When.FirstOrDefault(w => !Conditions.Contains(w)) is { } bad) throw new FormatException($"{path}: unknown condition '{bad}'");
            if (r.OnlyOn is not (null or "left" or "right")) throw new FormatException($"{path}: only_on must be left or right");
        }
        return rules;
    }

    /// <summary>True when both tapes come from one recorder (allowing the names in <see cref="SameRecorder"/>).</summary>
    public bool SameRecorderFamily(SpgnTape left, SpgnTape right) => Family(left.Header.RecorderName) == Family(right.Header.RecorderName);

    private string Family(string? name) => name != null && SameRecorder.Contains(name) ? SameRecorder[0] : name ?? "";

    /// <summary>
    /// True when the left tape's recorder may not write every key the right tape's does: an older version of the same
    /// recorder, or another recorder altogether.
    /// </summary>
    public bool LeftIsOlder(SpgnTape left, SpgnTape right) =>
        !SameRecorderFamily(left, right) || left.Header.RecorderName != right.Header.RecorderName
        || CompareVersions(left.Header.RecorderVersion, right.Header.RecorderVersion) < 0;

    private static int CompareVersions(string? a, string? b) =>
        Version.TryParse(a?.TrimStart('v'), out var va) && Version.TryParse(b?.TrimStart('v'), out var vb) ? va.CompareTo(vb) : 0;

    public string? ForHeader(string path, object? left, object? right, Context ctx)
    {
        foreach (var r in Rules)
            if (r.Where == "header" && r.PathCovers(path) && r.SideMatches(left == null, right == null) && r.ValuesMatch(left, right) && r.Holds(ctx))
                return r.Reason;
        return Newer(left, right, ctx);
    }

    public string? ForRecord(TapeRecord record, string keyPath, object? left, object? right, Context ctx)
    {
        foreach (var r in Rules)
            if (r.Where == "record" && r.KindMatches(record.KindValue) && r.TypeMatches(record) && r.MatchMatches(record) && r.PathCovers(keyPath)
                && r.SideMatches(left == null, right == null) && r.ValuesMatch(left, right) && r.Holds(ctx))
                return r.Reason;
        return Newer(left, right, ctx);
    }

    public string? ForOneSided(TapeRecord record, bool onRight, Context ctx)
    {
        foreach (var r in Rules)
        {
            if (r.Where != "one_sided" || !r.KindMatches(record.KindValue) || !r.TypeMatches(record) || !r.MatchMatches(record) || !r.Holds(ctx)) continue;
            if (r.OnlyOn != null && r.OnlyOn != (onRight ? "right" : "left")) continue;
            return r.Reason;
        }
        return null;
    }

    // A key only the right tape has, when its recorder is newer than the left tape's.
    private string? Newer(object? left, object? right, Context ctx) =>
        NewerRecorderKeys != null && ctx.LeftOlder && left == null && right != null ? NewerRecorderKeys : null;
}
