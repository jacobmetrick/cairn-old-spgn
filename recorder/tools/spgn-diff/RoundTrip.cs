using System.Text;
using Spgn;

namespace SpgnDiff;

/// <summary>The text report of one comparison (the single-pair output, also written per pair by <see cref="RoundTrip"/>).</summary>
public static class Report
{
    public static void Write(TextWriter o, string leftPath, string rightPath, SpgnTape left, SpgnTape right, DiffResult result,
        bool showExpected, int max)
    {
        o.WriteLine($"left : {Path.GetFileName(leftPath)}  ({left.Header.RecorderName} {left.Header.RecorderVersion}, {left.Header.GameVersion})");
        o.WriteLine($"right: {Path.GetFileName(rightPath)}  ({right.Header.RecorderName} {right.Header.RecorderVersion}, {right.Header.GameVersion})");
        if (left.Header.Seed != right.Header.Seed)
            o.WriteLine($"WARNING: different seeds ({left.Header.Seed} vs {right.Header.Seed}); these are probably not the same run.");
        o.WriteLine();
        o.WriteLine("Claims:");
        o.Write(TapeComparer.Claims(left, right));
        o.WriteLine();

        o.WriteLine("Records per kind (left / right):");
        foreach (var (kind, (a, b)) in result.KindCounts.OrderBy(k => k.Key))
            o.WriteLine($"  {kind,-14} {a,6} / {b,-6}{(a != b ? "  <- differs" : "")}");
        o.WriteLine();

        var listed = result.Differences.Where(d => showExpected || d.Kind == DiffKind.Unexpected).Take(max).ToList();
        if (listed.Count > 0)
        {
            o.WriteLine(showExpected ? "Differences:" : "Unexpected differences:");
            foreach (var d in listed) o.WriteLine("  " + d);
            int hidden = result.Differences.Count(d => showExpected || d.Kind == DiffKind.Unexpected) - listed.Count;
            if (hidden > 0) o.WriteLine($"  … {hidden} more (raise --max)");
            o.WriteLine();
        }
        if (!showExpected && result.Expected > 0)
        {
            o.WriteLine("Expected differences (by reason; --expected lists them):");
            foreach (var g in ExpectedByReason(result)) o.WriteLine($"  {g.Count,5} x {g.Reason}");
            o.WriteLine();
        }

        o.WriteLine($"Summary: {result.LeftRecords} / {result.RightRecords} records, {result.MatchedRecords} aligned, " +
                    $"{result.IdenticalRecords} identical, {result.Expected} expected differences, {result.Unexpected} unexpected.");
    }

    public static IEnumerable<(int Count, string Reason)> ExpectedByReason(DiffResult result) =>
        result.Differences.Where(d => d.Kind == DiffKind.Expected).GroupBy(d => d.Reason ?? "")
            .OrderByDescending(g => g.Count()).Select(g => (g.Count(), g.Key));
}

/// <summary>
/// The round-trip check: each re-record (a replay recorded again by Cairn Recorder's <c>record_replays</c>) is paired
/// with the tape it replayed, by seed and recording player, and compared with it. A co-op tape is replayed from every
/// seat, so the re-record from seat P is paired with the original recorded by P when there is one.
/// </summary>
public static class RoundTrip
{
    private sealed record Tape(string Path, SpgnTape Data, string Seed, ulong? Player);

    public static int Run(string originalsDir, string rerecordsDir, RuleFile? rules, string? rulesPath, string outDir, string? title, int max)
    {
        var problems = new List<string>();
        var originals = Load(originalsDir, problems);
        var rerecords = Load(rerecordsDir, problems);
        Directory.CreateDirectory(outDir);

        var rows = new List<(Tape Re, Tape? Orig, DiffResult? Result, string Note)>();
        foreach (var re in rerecords)
        {
            var candidates = originals.Where(o => o.Seed == re.Seed).ToList();
            // Seat match: a co-op re-record goes with the original its own player recorded.
            var seat = candidates.Where(o => o.Player != null && o.Player == re.Player).ToList();
            if (seat.Count > 0) candidates = seat;
            if (candidates.Count == 0) { rows.Add((re, null, null, "no original with this seed")); continue; }
            // Several candidates (the same run kept twice, or a co-op tape without a seat match): the closest one.
            var best = candidates.Select(o => (o, r: TapeComparer.Compare(o.Data, re.Data, rules)))
                .OrderBy(x => x.r.Unexpected).First();
            string note = candidates.Count > 1 ? $"closest of {candidates.Count} originals with this seed" : "";
            if (re.Data.Header.Seed == best.o.Data.Header.Seed && re.Player != null && best.o.Player != null && re.Player != best.o.Player)
                note = "different recording player";
            rows.Add((re, best.o, best.r, note));
            string diffFile = System.IO.Path.Combine(outDir, System.IO.Path.GetFileNameWithoutExtension(re.Path) + ".diff.txt");
            using var w = new StreamWriter(diffFile, false, new UTF8Encoding(false));
            Report.Write(w, best.o.Path, re.Path, best.o.Data, re.Data, best.r, showExpected: false, max);
        }

        var md = new StringBuilder();
        md.AppendLine($"# Round-trip re-record check{(title != null ? $": {title}" : "")}");
        md.AppendLine();
        md.AppendLine($"{DateTime.Now:yyyy-MM-dd HH:mm}. Each re-record (a headless replay recorded again by Cairn Recorder with " +
                      "`record_replays`) is compared with the tape it replayed. **Real** differences are those no rule in " +
                      $"{(rulesPath != null ? $"`{System.IO.Path.GetFileName(rulesPath)}`" : "the built-in rules")} explains.");
        if (rules?.Description != null) md.AppendLine().AppendLine($"Rules: {rules.Description}");
        md.AppendLine();
        md.AppendLine("| Original | Re-record | Records (orig / re) | Aligned | Real differences | Expected | Note |");
        md.AppendLine("|---|---|---|---|---|---|---|");
        foreach (var (re, orig, r, note) in rows)
        {
            string real = r == null ? "-" : r.Unexpected == 0 ? "**none**" : $"**{r.Unexpected}**";
            md.AppendLine($"| {(orig != null ? Name(orig) : "-")} | {Name(re)} | {(r != null ? $"{r.LeftRecords} / {r.RightRecords}" : "-")} | " +
                          $"{r?.MatchedRecords.ToString() ?? "-"} | {real} | {r?.Expected.ToString() ?? "-"} | {note} |");
        }
        var unpaired = originals.Where(o => rows.All(x => x.Orig != o)).ToList();
        foreach (var o in unpaired) md.AppendLine($"| {Name(o)} | - | - | - | - | - | not re-recorded |");
        md.AppendLine();
        foreach (var p in problems) md.AppendLine($"- {p}");
        if (problems.Count > 0) md.AppendLine();

        foreach (var (re, orig, r, _) in rows.Where(x => x.Result != null))
        {
            md.AppendLine($"## {Name(orig!)} → {Name(re)}");
            md.AppendLine();
            md.AppendLine($"{r!.LeftRecords} / {r.RightRecords} records, {r.MatchedRecords} aligned, {r.IdenticalRecords} identical. " +
                          $"Full diff: `{System.IO.Path.GetFileNameWithoutExtension(re.Path)}.diff.txt`.");
            md.AppendLine();
            var real = r.Differences.Where(d => d.Kind == DiffKind.Unexpected).ToList();
            if (real.Count > 0)
            {
                md.AppendLine($"Real differences ({real.Count}{(real.Count > 20 ? ", first 20" : "")}):");
                md.AppendLine();
                md.AppendLine("```");
                foreach (var d in real.Take(20)) md.AppendLine(d.ToString());
                md.AppendLine("```");
                md.AppendLine();
            }
            if (r.Expected > 0)
            {
                md.AppendLine("Expected, by rule:");
                md.AppendLine();
                foreach (var (count, reason) in Report.ExpectedByReason(r)) md.AppendLine($"- {count} × {reason}");
                md.AppendLine();
            }
        }
        File.WriteAllText(System.IO.Path.Combine(outDir, "summary.md"), md.ToString(), new UTF8Encoding(false));
        Console.Write(md.ToString());
        bool clean = rows.Count > 0 && rows.All(x => x.Result is { Unexpected: 0 });
        return clean ? 0 : 1;
    }

    private static string Name(Tape t) =>
        $"`{System.IO.Path.GetFileName(t.Path)}`{(t.Player is { } p ? $" (player {p})" : "")}";

    private static List<Tape> Load(string dir, List<string> problems)
    {
        var list = new List<Tape>();
        foreach (string f in Directory.GetFiles(dir, "*.spgn").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var t = SpgnTape.Load(f);
                list.Add(new Tape(f, t, t.Header.Seed ?? "", TapeComparer.LocalPlayer(t)));
            }
            catch (Exception ex) when (ex is IOException or FormatException or UnauthorizedAccessException)
            {
                problems.Add($"`{System.IO.Path.GetFileName(f)}` cannot be read: {ex.Message}");
            }
        }
        // A replay that stopped before the run's end leaves its journal, which holds every record; the in-progress tape
        // beside it is rewritten only at room entries and at the run's close, so it can be behind. The journal wins.
        foreach (string j in Directory.GetFiles(dir, "*.journal").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var (_, t) = SpgnWriter.TapeBuilder.InProgressFromJournal(SpgnWriter.JournalReader.Read(j), incomplete: false);
                string stale = System.IO.Path.Combine(dir, SpgnWriter.TapeBuilder.InProgressFileName(j));
                list.RemoveAll(x => string.Equals(x.Path, stale, StringComparison.OrdinalIgnoreCase));
                list.Add(new Tape(j, t, t.Header.Seed ?? "", TapeComparer.LocalPlayer(t)));
            }
            catch (Exception ex) when (ex is IOException or FormatException or InvalidOperationException or UnauthorizedAccessException)
            {
                problems.Add($"`{System.IO.Path.GetFileName(j)}` cannot be read as a journal: {ex.Message}");
            }
        }
        return list;
    }
}
