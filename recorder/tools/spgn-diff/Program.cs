using Spgn;
using SpgnDiff;

// spgn-diff LEFT.spgn RIGHT.spgn [--expected] [--max N]
// Compares two tapes of the same run. Exit code 0: no unexpected differences; 1: unexpected differences; 2: usage error.
var files = args.Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToList();
bool showExpected = args.Contains("--expected");
int max = 200;
int maxAt = Array.IndexOf(args, "--max");
if (maxAt >= 0 && maxAt + 1 < args.Length && int.TryParse(args[maxAt + 1], out int m)) { max = m; files.Remove(args[maxAt + 1]); }

if (files.Count != 2)
{
    Console.Error.WriteLine("Usage: spgn-diff LEFT.spgn RIGHT.spgn [--expected] [--max N]");
    Console.Error.WriteLine("  LEFT is usually Spirebird's tape and RIGHT Cairn Recorder's tape of the same run.");
    Console.Error.WriteLine("  --expected  also list known, intended differences (summarized by default).");
    Console.Error.WriteLine("  --max N     list at most N differences (default 200).");
    return 2;
}

SpgnTape left, right;
try
{
    left = SpgnTape.Load(files[0]);
    right = SpgnTape.Load(files[1]);
}
catch (Exception ex) when (ex is IOException or FormatException or UnauthorizedAccessException)
{
    Console.Error.WriteLine($"Cannot read tape: {ex.Message}");
    return 2;
}

Console.WriteLine($"left : {Path.GetFileName(files[0])}  ({left.Header.Raw.List(6)?.ElementAtOrDefault(0)} {left.Header.Raw.List(6)?.ElementAtOrDefault(1)}, {left.Header.GameVersion})");
Console.WriteLine($"right: {Path.GetFileName(files[1])}  ({right.Header.Raw.List(6)?.ElementAtOrDefault(0)} {right.Header.Raw.List(6)?.ElementAtOrDefault(1)}, {right.Header.GameVersion})");
if (left.Header.Seed != right.Header.Seed)
    Console.WriteLine($"WARNING: different seeds ({left.Header.Seed} vs {right.Header.Seed}); these are probably not the same run.");
Console.WriteLine();
Console.WriteLine("Claims:");
Console.Write(TapeComparer.Claims(left, right));
Console.WriteLine();

var result = TapeComparer.Compare(left, right);

Console.WriteLine("Records per kind (left / right):");
foreach (var (kind, (a, b)) in result.KindCounts.OrderBy(k => k.Key))
    Console.WriteLine($"  {kind,-14} {a,6} / {b,-6}{(a != b ? "  <- differs" : "")}");
Console.WriteLine();

var listed = result.Differences.Where(d => showExpected || d.Kind == DiffKind.Unexpected).Take(max).ToList();
if (listed.Count > 0)
{
    Console.WriteLine(showExpected ? "Differences:" : "Unexpected differences:");
    foreach (var d in listed) Console.WriteLine("  " + d);
    int hidden = result.Differences.Count(d => showExpected || d.Kind == DiffKind.Unexpected) - listed.Count;
    if (hidden > 0) Console.WriteLine($"  … {hidden} more (raise --max)");
    Console.WriteLine();
}
if (!showExpected && result.Expected > 0)
{
    Console.WriteLine("Expected differences (by reason; --expected lists them):");
    foreach (var g in result.Differences.Where(d => d.Kind == DiffKind.Expected).GroupBy(d => d.Reason).OrderByDescending(g => g.Count()))
        Console.WriteLine($"  {g.Count(),5} x {g.Key}");
    Console.WriteLine();
}

Console.WriteLine($"Summary: {result.LeftRecords} / {result.RightRecords} records, {result.MatchedRecords} aligned, " +
                  $"{result.IdenticalRecords} identical, {result.Expected} expected differences, {result.Unexpected} unexpected.");
return result.Unexpected == 0 ? 0 : 1;
