using System.Text;
using Spgn;

namespace SpgnDiff;

public enum DiffKind
{
    /// <summary>A difference between the two recorders that is known and intended (see <see cref="ExpectedRules"/>).</summary>
    Expected,
    /// <summary>A difference nobody explained: a candidate recording mismatch.</summary>
    Unexpected,
}

/// <summary>One difference. <see cref="Path"/> reads like <c>header.9.2</c> or <c>#41/#41 Boundary.9.3</c>.</summary>
public sealed record Difference(DiffKind Kind, string Path, string Left, string Right, string? Reason = null)
{
    public override string ToString() =>
        $"{(Kind == DiffKind.Expected ? "expected  " : "UNEXPECTED")} {Path}: {Left} | {Right}" + (Reason != null ? $"  ({Reason})" : "");
}

/// <summary>The result of comparing two tapes. "Left" is usually Spirebird's tape and "right" this recorder's.</summary>
public sealed class DiffResult
{
    public List<Difference> Differences { get; } = new();
    public int MatchedRecords { get; set; }
    public int IdenticalRecords { get; set; }
    public int LeftRecords { get; set; }
    public int RightRecords { get; set; }
    public Dictionary<string, (int Left, int Right)> KindCounts { get; } = new();

    public int Unexpected => Differences.Count(d => d.Kind == DiffKind.Unexpected);
    public int Expected => Differences.Count(d => d.Kind == DiffKind.Expected);
}

/// <summary>
/// Known, intended differences between Spirebird 1.1.0 (spirebird-recorder 0.8.0) and Cairn Recorder tapes of the same
/// run. Each rule names the path it covers and why. Everything not covered is reported as unexpected.
/// </summary>
public static class ExpectedRules
{
    private static readonly Dictionary<string, string> HeaderRules = new()
    {
        ["header.6"] = "recorder name and version",
        ["header.9.2"] = "rollbacks: Spirebird always writes 0 (its scan stops at the preamble); Cairn Recorder counts them",
        ["header.9.3"] = "discarded decisions: Spirebird always writes 0; Cairn Recorder counts them",
        ["header.9.7"] = "unaudited version: each recorder applies its own list of audited game builds",
        ["header.5.7"] = "custom-run flag: a Cairn Recorder extension",
        ["header.107"] = "Autoslay flag: written by Spirebird only",
        ["header.120"] = "each player's own unlocks: a Cairn Recorder extension",
        ["header.5.8"] = "modifier settings: a Cairn Recorder extension (spgn-spec E10)",
        ["header.121"] = "branched-tape source: a Cairn Recorder extension (spgn-spec E11)",
        ["header.130"] = "mod builds: copy written by Cairn Recorder 0.4.1 and earlier (spgn-spec E13)",
        ["header.131"] = "Harmony patches no loaded mod owns: copy written by Cairn Recorder 0.4.1 and earlier (spgn-spec E13)",
    };

    private static readonly Dictionary<(int Kind, string Key), string> RecordRules = new()
    {
        [(0, "6")] = "recorder name and version",
        [(0, "8")] = "start time: each recorder reads its own clock",
        [(0, "11")] = "unaudited version: each recorder applies its own list of audited game builds",
        [(0, "5.7")] = "custom-run flag: a Cairn Recorder extension",
        [(0, "20")] = "each player's own unlocks: a Cairn Recorder extension",
        [(0, "5.8")] = "modifier settings: a Cairn Recorder extension (spgn-spec E10)",
        [(0, "21")] = "branched-tape source: a Cairn Recorder extension (spgn-spec E11)",
        [(0, "30")] = "mod builds: copy written by Cairn Recorder 0.4.1 and earlier (spgn-spec E13)",
        [(0, "31")] = "Harmony patches no loaded mod owns: copy written by Cairn Recorder 0.4.1 and earlier (spgn-spec E13)",
        [(4, "30")] = "mod builds of the resumed game: a Cairn Recorder extension (spgn-spec E13)",
        [(4, "2")] = "resume time: each recorder reads its own clock",
        [(4, "20")] = "each player's own unlocks: a Cairn Recorder extension",
        [(7, "5")] = "combat-state dump (base64): on by default in Spirebird, off by default in Cairn Recorder",
        [(7, "6")] = "combat-state dump (text): on by default in Spirebird, off by default in Cairn Recorder",
        [(1, "6")] = "game action ID: a Cairn Recorder extension",
        [(3, "12")] = "per-player state anchors: a Cairn Recorder extension (multiplayer runs)",
        [(5, "8")] = "game action ID: a Cairn Recorder extension",
        [(5, "9")] = "hook ID: a Cairn Recorder extension",
        [(5, "10")] = "game action type: a Cairn Recorder extension",
        [(8, "9")] = "reward owner: a Cairn Recorder extension",
        [(9, "8")] = "buyer: a Cairn Recorder extension",
        [(10, "5")] = "rest-site player: a Cairn Recorder extension",
    };

    /// <summary>Record keys 22–28: think time, time since the previous record, segment start, paused, unfocused, input lag, game speed.</summary>
    private static readonly HashSet<string> TimingKeys = new() { "22", "23", "24", "25", "26", "27", "28" };

    private static string TopKey(string path)
    {
        int end = path.IndexOfAny(new[] { '.', '[' });
        return end < 0 ? path : path[..end];
    }

    /// <summary>A rule covers its own path and everything inside it (<c>6</c> covers <c>6[0]</c> and <c>6.1</c>).</summary>
    private static IEnumerable<string> SelfAndParents(string path)
    {
        yield return path;
        for (int i = path.Length - 1; i > 0; i--)
            if (path[i] is '.' or '[') yield return path[..i];
    }

    public static string? ForHeader(string path) =>
        SelfAndParents(path).Select(p => HeaderRules.GetValueOrDefault(p)).FirstOrDefault(r => r != null);

    /// <summary>The reason a difference at <paramref name="keyPath"/> inside a record of <paramref name="kind"/> is expected, or null.</summary>
    public static string? ForRecord(int kind, string keyPath, object? left, object? right)
    {
        // A dump present on both sides must match; only a dump missing on one side is expected.
        if (kind == (int)RecordKind.Checksum && keyPath is "5" or "6" && left != null && right != null) return null;
        // Decision timing (E12) is on every record and differs between any two recordings, even of the same run.
        if (TimingKeys.Contains(TopKey(keyPath))) return "decision timing: a Cairn Recorder extension (spgn-spec E12)";
        // Attention (key 34) differs between any two recordings; offers (key 35) ride on whichever record comes next.
        if (TopKey(keyPath) is "34" or "35") return "attention and offers: a Cairn Recorder extension (spgn-spec E17)";
        foreach (string p in SelfAndParents(keyPath))
            if (RecordRules.TryGetValue((kind, p), out string? reason)) return reason;
        // The ID table's first comment line names the recorder; the rest must be identical.
        if (kind == (int)RecordKind.NetIdTable && keyPath == "2" && left is string a && right is string b
            && DropFirstLine(a) == DropFirstLine(b))
            return "ID table title line names the recorder";
        return null;
    }

    /// <summary>The reason a record present on one side only is expected, or null.</summary>
    public static string? ForOneSided(TapeRecord record, bool onRight)
    {
        if (onRight && record is FaultRecord f &&
            (f.Message.StartsWith("resumed a saved run with no journal", StringComparison.Ordinal) ||
             f.Message.StartsWith("journal truncated:", StringComparison.Ordinal)))
            return "Cairn Recorder writes a fault for a resume without a journal or a cut journal tail";
        if (onRight && record is NetMessageRecord)
            return "teammate network messages (kind 13): a Cairn Recorder extension";
        if (onRight && record is AuxRecord { AuxType: AuxRecord.ActionResumed })
            return "action resumes: a Cairn Recorder extension";
        return null;
    }

    /// <summary>
    /// Cairn's <c>shop_purchase</c> aux names the buyer in key 3 (Spirebird always wrote player 0 there, E2) and adds
    /// the bought model in key 4.
    /// </summary>
    public static string? ForAux(TapeRecord record, string keyPath, object? left)
    {
        if (record is not AuxRecord { AuxType: AuxRecord.ShopPurchase }) return null;
        if (keyPath == "3") return "shop buyer: Spirebird writes player 0, Cairn Recorder the buyer (E2)";
        if (keyPath == "4" && left == null) return "bought model ID: written by Cairn Recorder only";
        return null;
    }

    public const string ResetPolicyId = "spirebird-reset-policy";

    /// <summary>
    /// Spirebird Stats 1.3.0 appends <c>["spirebird-reset-policy", "v1:&lt;runId&gt;:&lt;resets&gt;:&lt;outcome&gt;"]</c> to header
    /// key 3 (the mods list) when its floor-reset rules are on. It is run metadata, not a mod: its run id is new for
    /// every run, and Cairn Recorder never writes it. Returns why a difference in the mods list is expected, or null.
    /// The two flags at the end must still match.
    /// </summary>
    public static string? ForMods(string path, object? leftMods, object? rightMods)
    {
        if (leftMods is not List<object?> a || rightMods is not List<object?> b) return null;
        if (path == "header.3" && a.Count != b.Count)
        {
            // Only the reset-policy entry may be missing on one side.
            var left = a.Where(e => !IsResetPolicy(e)).Select(Key).ToList();
            var right = b.Where(e => !IsResetPolicy(e)).Select(Key).ToList();
            return left.SequenceEqual(right) ? "Spirebird's reset-policy entry: written by Spirebird only" : null;
        }
        var m = System.Text.RegularExpressions.Regex.Match(path, @"^header\.3\[(\d+)\]\[1\]$");
        if (!m.Success) return null;
        int i = int.Parse(m.Groups[1].Value);
        if (i >= a.Count || i >= b.Count || !IsResetPolicy(a[i]) || !IsResetPolicy(b[i])) return null;
        return Flags(a[i]) == Flags(b[i]) ? "reset-policy run id: new for every run" : null;
    }

    private static bool IsResetPolicy(object? entry) =>
        entry is List<object?> { Count: >= 1 } e && e[0] is string id && id == ResetPolicyId;

    private static string Key(object? entry) =>
        entry is List<object?> e ? string.Join("|", e.Select(x => x?.ToString())) : entry?.ToString() ?? "";

    // "v1:<runId>:no_resets:clean" -> "v1|no_resets|clean": everything but the run id.
    private static string Flags(object? entry)
    {
        if (entry is not List<object?> { Count: >= 2 } e || e[1] is not string v) return "";
        var parts = v.Split(':');
        return parts.Length < 4 ? v : $"{parts[0]}|{parts[^2]}|{parts[^1]}";
    }

    private static string DropFirstLine(string s)
    {
        int nl = s.IndexOf('\n');
        return nl < 0 ? "" : s[(nl + 1)..];
    }
}

/// <summary>
/// Compares two tapes: header field by field, then the records in order. Records are aligned by a signature
/// (kind plus key 2: the action type, boundary type, aux name, choice ID…); when the signatures disagree, the
/// aligner looks ahead on both sides for the nearest match and reports the records it skips as one-sided.
/// Anchors (key 1) are not compared, since one extra record shifts every later anchor.
/// </summary>
public static class TapeComparer
{
    public const int LookAhead = 64;

    public static DiffResult Compare(SpgnTape left, SpgnTape right)
    {
        var result = new DiffResult { LeftRecords = left.Records.Count, RightRecords = right.Records.Count };
        if (!left.CrcValid) result.Differences.Add(new(DiffKind.Unexpected, "container.crc", "invalid", "-", "left tape fails its CRC"));
        if (!right.CrcValid) result.Differences.Add(new(DiffKind.Unexpected, "container.crc", "-", "invalid", "right tape fails its CRC"));

        var leftMods = left.Header.Raw.Raw.GetValueOrDefault(3L);
        var rightMods = right.Header.Raw.Raw.GetValueOrDefault(3L);
        CompareValues("header", left.Header.Raw.Raw, right.Header.Raw.Raw, result,
            (path, _, _) => ExpectedRules.ForHeader(path) ?? ExpectedRules.ForMods(path, leftMods, rightMods));

        foreach (var r in left.Records) Count(result, r, isLeft: true);
        foreach (var r in right.Records) Count(result, r, isLeft: false);

        // Records only Cairn writes in co-op (teammates' reward claims, network messages, action resumes) are set aside
        // before aligning, so they don't pull the shared records out of step.
        ulong? local = LocalPlayer(right) ?? LocalPlayer(left);
        var l = WithoutCoopOnly(left.Records, onRight: false, local, result);
        var r2 = WithoutCoopOnly(right.Records, onRight: true, local, result);
        int i = 0, j = 0;
        while (i < l.Count || j < r2.Count)
        {
            if (i < l.Count && j < r2.Count && Signature(l[i]) == Signature(r2[j]))
            {
                CompareRecords(l[i], r2[j], result);
                i++; j++;
                continue;
            }
            // Find the nearest realignment: skip k records on one side.
            int skipLeft = FindAhead(l, i, j < r2.Count ? Signature(r2[j]) : null);
            int skipRight = FindAhead(r2, j, i < l.Count ? Signature(l[i]) : null);
            if (i < l.Count && (j >= r2.Count || (skipLeft >= 0 && (skipRight < 0 || skipLeft <= skipRight)) || (skipLeft < 0 && skipRight < 0)))
            {
                OneSided(l[i], onRight: false, result);
                i++;
            }
            else
            {
                OneSided(r2[j], onRight: true, result);
                j++;
            }
        }
        return result;
    }

    /// <summary>
    /// The player whose machine recorded a Cairn co-op tape: the only key-12 entry equal to key 9, at the first
    /// boundary where just one matches (at the start of a run two players of the same character have the same
    /// state). Null for Spirebird tapes and single-player tapes.
    /// </summary>
    internal static ulong? LocalPlayer(SpgnTape tape)
    {
        foreach (var b in tape.Records.OfType<BoundaryRecord>())
        {
            if (b.Raw.Raw.GetValueOrDefault(9L) is not Dictionary<object, object?> mine) continue;
            if (b.Raw.Raw.GetValueOrDefault(12L) is not Dictionary<object, object?> all) continue;
            var matches = all.Where(kv => Equal(kv.Value, mine)).Select(kv => AsId(kv.Key)).ToList();
            if (matches.Count == 1 && matches[0] is { } id) return id;
        }
        return null;
    }

    private static ulong? AsId(object? v) => v switch
    {
        long n => (ulong)n,
        ulong u => u,
        int n => (ulong)n,
        _ => null,
    };

    /// <summary>Takes out, as expected one-sided records, those only Cairn Recorder writes in co-op.</summary>
    private static List<TapeRecord> WithoutCoopOnly(IReadOnlyList<TapeRecord> records, bool onRight, ulong? local, DiffResult result)
    {
        var kept = new List<TapeRecord>(records.Count);
        foreach (var r in records)
        {
            string? reason = onRight ? ExpectedRules.ForOneSided(r, onRight: true) : null;
            // Spirebird records only the local player's reward claims; Cairn records every player's (key 9 = owner).
            if (onRight && reason == null && r is RewardClaimRecord && local is { } me
                && AsId(r.Raw.Raw.GetValueOrDefault(9L)) is { } owner && owner != me)
                reason = "a teammate's reward claim: Cairn Recorder records every player's (E2)";
            if (reason != null && r is not FaultRecord)
            {
                result.Differences.Add(new(DiffKind.Expected, $"right #{r.Index}", "(missing)", r.Describe(), reason));
                continue;
            }
            kept.Add(r);
        }
        return kept;
    }

    private static void Count(DiffResult result, TapeRecord r, bool isLeft)
    {
        string name = r.Kind?.ToString() ?? $"kind {r.KindValue}";
        var (a, b) = result.KindCounts.GetValueOrDefault(name);
        result.KindCounts[name] = isLeft ? (a + 1, b) : (a, b + 1);
    }

    /// <summary>How far ahead in <paramref name="records"/> the signature appears, or -1.</summary>
    private static int FindAhead(IReadOnlyList<TapeRecord> records, int from, string? signature)
    {
        if (signature == null) return -1;
        for (int k = 1; k <= LookAhead && from + k < records.Count; k++)
            if (Signature(records[from + k]) == signature) return k;
        return -1;
    }

    public static string Signature(TapeRecord r) => r.KindValue switch
    {
        (int)RecordKind.Preamble or (int)RecordKind.NetIdTable or (int)RecordKind.Session or (int)RecordKind.Fault => $"{r.KindValue}",
        _ => $"{r.KindValue}:{Format(r.Raw.Get(2))}",
    };

    private static void OneSided(TapeRecord record, bool onRight, DiffResult result)
    {
        string? reason = ExpectedRules.ForOneSided(record, onRight);
        string where = onRight ? $"right #{record.Index}" : $"left #{record.Index}";
        result.Differences.Add(new(reason != null ? DiffKind.Expected : DiffKind.Unexpected, where,
            onRight ? "(missing)" : record.Describe(), onRight ? record.Describe() : "(missing)",
            reason ?? $"only in the {(onRight ? "right" : "left")} tape"));
    }

    private static void CompareRecords(TapeRecord a, TapeRecord b, DiffResult result)
    {
        result.MatchedRecords++;
        int before = result.Differences.Count;
        string prefix = $"#{a.Index}/#{b.Index} {a.Kind?.ToString() ?? a.KindValue.ToString()}";
        var left = a.Raw.Raw.Where(kv => !IsAnchor(a, kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);
        var right = b.Raw.Raw.Where(kv => !IsAnchor(b, kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);
        // Boundary key 9: Spirebird snapshots players[0] (the host), Cairn the local player. On a joiner's tape they
        // differ, so compare Spirebird's key 9 with the matching entry of Cairn's per-player key 12.
        if (a.KindValue == (int)RecordKind.Boundary && left.GetValueOrDefault(9L) is { } spire9 && right.GetValueOrDefault(9L) is { } cairn9
            && !Equal(spire9, cairn9) && right.GetValueOrDefault(12L) is Dictionary<object, object?> perPlayer)
        {
            var match = perPlayer.FirstOrDefault(kv => Equal(kv.Value, spire9));
            if (match.Key != null)
            {
                right[9L] = match.Value;
                result.Differences.Add(new(DiffKind.Expected, $"{prefix}.9", "player 0's state", $"local player's state",
                    $"Spirebird's key 9 is player {match.Key} (players[0]); Cairn's key 9 is the local player; matched Cairn's key 12 entry instead"));
            }
        }
        CompareValues(prefix, left, right, result, (path, lv, rv) =>
            ExpectedRules.ForRecord(a.KindValue, path[(prefix.Length + 1)..], lv, rv) ?? ExpectedRules.ForAux(a, path[(prefix.Length + 1)..], lv));
        if (result.Differences.Count == before) result.IdenticalRecords++;
    }

    // Key 1 is the anchor, except in the preamble where it is the seed.
    private static bool IsAnchor(TapeRecord r, object key) => key is long k && k == 1 && r.KindValue != (int)RecordKind.Preamble;

    private static void CompareValues(string path, object? a, object? b, DiffResult result, Func<string, object?, object?, string?> expected)
    {
        if (a is Dictionary<object, object?> da && b is Dictionary<object, object?> db)
        {
            foreach (object key in da.Keys.Union(db.Keys).OrderBy(k => k is long n ? n : long.MaxValue).ThenBy(k => k.ToString()))
            {
                string child = $"{path}.{key}";
                bool inA = da.TryGetValue(key, out var va), inB = db.TryGetValue(key, out var vb);
                if (inA && inB) { CompareValues(child, va, vb, result, expected); continue; }
                Add(result, child, inA ? Format(va) : "(absent)", inB ? Format(vb) : "(absent)", expected(child, va, vb));
            }
            return;
        }
        if (a is List<object?> la && b is List<object?> lb && la.Count == lb.Count)
        {
            // Same-length lists are compared item by item so the path points at the differing item.
            for (int k = 0; k < la.Count; k++) CompareValues($"{path}[{k}]", la[k], lb[k], result, expected);
            return;
        }
        if (Equal(a, b)) return;
        Add(result, path, Format(a), Format(b), expected(path, a, b));
    }

    private static void Add(DiffResult result, string path, string left, string right, string? reason) =>
        result.Differences.Add(new(reason != null ? DiffKind.Expected : DiffKind.Unexpected, path, left, right, reason));

    private static bool Equal(object? a, object? b) => (a, b) switch
    {
        (null, null) => true,
        (byte[] x, byte[] y) => x.AsSpan().SequenceEqual(y),
        (List<object?> x, List<object?> y) => x.Count == y.Count && x.Zip(y).All(p => Equal(p.First, p.Second)),
        (Dictionary<object, object?> x, Dictionary<object, object?> y) =>
            x.Count == y.Count && x.All(kv => y.TryGetValue(kv.Key, out var v) && Equal(kv.Value, v)),
        _ => Equals(a, b),
    };

    public static string Format(object? o) => o switch
    {
        null => "null",
        string s => "\"" + (s.Length > 60 ? s[..60] + $"…({s.Length} chars)" : s).Replace("\n", "\\n") + "\"",
        byte[] bytes => $"h'{Convert.ToHexString(bytes.Take(16).ToArray())}{(bytes.Length > 16 ? "…" : "")}'({bytes.Length} bytes)",
        List<object?> l => "[" + string.Join(",", l.Take(8).Select(Format)) + (l.Count > 8 ? $",…{l.Count} items" : "") + "]",
        Dictionary<object, object?> d => "{" + string.Join(", ", d.Take(6).Select(kv => $"{kv.Key}:{Format(kv.Value)}")) + (d.Count > 6 ? ",…" : "") + "}",
        bool b => b ? "true" : "false",
        _ => o.ToString() ?? "",
    };

    /// <summary>A short side-by-side of the run claims, for checking final floor, act and score at a glance.</summary>
    public static string Claims(SpgnTape left, SpgnTape right)
    {
        static string Of(TapeHeader h) =>
            $"result {h.Result}, floor {h.ClaimedFloor}, act {h.ClaimedAct}, score {h.ClaimedScore}, sessions {h.Sessions}, incomplete {h.Incomplete}";
        var sb = new StringBuilder();
        sb.AppendLine($"  left : {Of(left.Header)}");
        sb.AppendLine($"  right: {Of(right.Header)}");
        return sb.ToString();
    }
}
