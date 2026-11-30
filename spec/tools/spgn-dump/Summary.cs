// SPDX-License-Identifier: MIT
namespace SpgnDump;

using Map = List<KeyValuePair<object, object?>>;

/// <summary>Prints a tape's structure without its values (safe to share: no seeds beyond the header, no net IDs).</summary>
public static class Summary
{
    public static void Print(Tape t)
    {
        Console.WriteLine($"format {t.Major}.{t.Minor}, profile '{t.Profile}', header {t.HeaderLength} B, body {t.BodyLength} B, {t.DeclaredCount} records, crc_valid={t.CrcValid}");
        foreach (var p in t.Problems) Console.WriteLine("PROBLEM " + p);
        var h = (Map)t.Header!;
        Console.WriteLine("header keys (in order): " + string.Join(",", h.Select(kv => kv.Key)));
        foreach (var (k, v) in h)
            if (v is Map m) Console.WriteLine($"  header {k} subkeys: " + string.Join(",", m.Select(x => x.Key)));
        if (Tape.Get(h, 6) is List<object?> rec) Console.WriteLine("  recorder: " + string.Join(" ", rec));
        Console.WriteLine("  game version: " + Tape.Get(h, 2));
        if (Tape.Get(h, 7) is Map claims) Console.WriteLine("  result: " + Tape.Key(claims, 1));

        var byKind = new SortedDictionary<long, List<Map>>();
        foreach (var r in t.Records) { var m = (Map)r!; long kind = Tape.Key(m, 0) ?? -1; (byKind.TryGetValue(kind, out var l) ? l : byKind[kind] = new()).Add(m); }
        foreach (var (kind, list) in byKind)
        {
            var orders = list.GroupBy(m => string.Join(",", m.Select(kv => kv.Key))).OrderByDescending(g => g.Count()).ToList();
            Console.WriteLine($"kind {kind}: {list.Count} records, {orders.Count} key orders");
            foreach (var g in orders.Take(8)) Console.WriteLine($"    [{g.Key}] x{g.Count()}");
            if (kind == 5)
                foreach (var g in list.GroupBy(m => Tape.Get(m, 2) as string))
                    Console.WriteLine($"    aux {g.Key}: {g.Count()} keys {{{string.Join(",", g.SelectMany(m => m.Select(kv => kv.Key)).Distinct().OrderBy(x => (long)x))}}}");
            if (kind == 3)
                foreach (var g in list.GroupBy(m => Tape.Key(m, 2)).OrderBy(g => g.Key))
                    Console.WriteLine($"    boundary type {g.Key}: {g.Count()} keys {{{string.Join(",", g.SelectMany(m => m.Select(kv => kv.Key)).Distinct().OrderBy(x => (long)x))}}}" +
                        (g.Any(m => Tape.Get(m, 9) is Map) ? " state9 keys {" + string.Join(",", g.Select(m => Tape.Get(m, 9)).OfType<Map>().SelectMany(s => s.Select(kv => kv.Key)).Distinct()) + "}" : ""));
        }

        // Anchors: key 1 of every record except the preamble (whose key 1 is the seed).
        long prev = 0; int same = 0, back = 0, resetAfterSession = 0; var sameKinds = new Dictionary<long, int>();
        long prevKind = -1;
        foreach (var r in t.Records)
        {
            var m = (Map)r!; long kind = Tape.Key(m, 0) ?? -1;
            if (kind == 0) { Console.WriteLine($"preamble key 1 type: {Tape.Get(m, 1)?.GetType().Name}; preamble keys {string.Join(",", m.Select(kv => kv.Key))}"); prevKind = 0; continue; }
            long a = Tape.Key(m, 1) ?? -999;
            if (a == prev) { same++; sameKinds[kind] = sameKinds.GetValueOrDefault(kind) + 1; }
            else if (a < prev) { if (kind == 4) resetAfterSession++; else back++; Console.WriteLine($"  anchor went back to {a} at kind {kind} (prev kind {prevKind})"); }
            prev = a; prevKind = kind;
        }
        Console.WriteLine($"anchors: {same} repeats (by kind: {string.Join(",", sameKinds.Select(kv => $"{kv.Key}x{kv.Value}"))}), {resetAfterSession} resets at session records, {back} other decreases");
        var first = t.Records.Skip(1).Take(3).Select(r => $"kind {Tape.Key(r, 0)} anchor {Tape.Key(r, 1)}");
        Console.WriteLine("first records after preamble: " + string.Join("; ", first));
    }
}
