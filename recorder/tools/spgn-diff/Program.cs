using Spgn;
using SpgnDiff;

// spgn-diff LEFT.spgn RIGHT.spgn [--expected] [--max N] [--rules FILE] [--width N]
// spgn-diff --pairs ORIGINALS_DIR RERECORDS_DIR [--rules FILE] [--out DIR] [--title TEXT] [--max N] [--width N]
// Compares two tapes of the same run. Exit code 0: no unexpected differences; 1: unexpected differences; 2: usage error.
var rest = args.ToList();
string? Option(string name)
{
    int at = rest.IndexOf(name);
    if (at < 0 || at + 1 >= rest.Count) return null;
    string value = rest[at + 1];
    rest.RemoveRange(at, 2);
    return value;
}
bool Flag(string name) => rest.Remove(name);

int max = int.TryParse(Option("--max"), out int m) ? m : 200;
if (int.TryParse(Option("--width"), out int w)) TapeComparer.Width = w;
string? rulesPath = Option("--rules");
string? outDir = Option("--out");
string? title = Option("--title");
bool showExpected = Flag("--expected");
bool pairs = Flag("--pairs");
var files = rest.Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToList();

if (files.Count != 2)
{
    Console.Error.WriteLine("Usage: spgn-diff LEFT.spgn RIGHT.spgn [--expected] [--max N] [--rules FILE] [--width N]");
    Console.Error.WriteLine("       spgn-diff --pairs ORIGINALS_DIR RERECORDS_DIR [--rules FILE] [--out DIR] [--title TEXT]");
    Console.Error.WriteLine("  LEFT is usually Spirebird's tape and RIGHT Cairn Recorder's tape of the same run.");
    Console.Error.WriteLine("  --expected  also list known, intended differences (summarized by default).");
    Console.Error.WriteLine("  --max N     list at most N differences (default 200).");
    Console.Error.WriteLine("  --rules F   expected differences from a JSON rule file instead of the built-in Spirebird/Cairn rules.");
    Console.Error.WriteLine("  --width N   cut strings longer than N characters (default 60).");
    Console.Error.WriteLine("  --pairs     pair each tape in RERECORDS_DIR (a replay recorded again) with the tape in ORIGINALS_DIR");
    Console.Error.WriteLine("              it replayed (same seed and recording player), compare each pair and write summary.md");
    Console.Error.WriteLine("              and one diff file per pair to --out (default RERECORDS_DIR).");
    return 2;
}

RuleFile? rules = null;
if (rulesPath != null)
{
    try { rules = RuleFile.Load(rulesPath); }
    catch (Exception ex) when (ex is IOException or FormatException or System.Text.Json.JsonException or UnauthorizedAccessException)
    {
        Console.Error.WriteLine($"Cannot read rules: {ex.Message}");
        return 2;
    }
}

if (pairs) return RoundTrip.Run(files[0], files[1], rules, rulesPath, outDir ?? files[1], title, max);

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

var result = TapeComparer.Compare(left, right, rules);
Report.Write(Console.Out, files[0], files[1], left, right, result, showExpected, max);
return result.Unexpected == 0 ? 0 : 1;
