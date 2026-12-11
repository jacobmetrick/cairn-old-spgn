using System.Buffers;
using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

// Measures for spec/design/next-format.md. Args: <dataDir>. Test data only (copies).
var data = args[0];
var tapes = Path.Combine(data, "tapes");
var savesRoot = Path.Combine(data, "saves");

void P(string s) { Console.WriteLine(s); }
string K(long n) => (n / 1024.0).ToString("0.0") + " KB";

// ---------- SPGN parsing (container + CBOR skipper) ----------
static List<byte[]> Records(byte[] f, out byte[] header)
{
    int h = BitConverter.ToInt32(f, 6);
    header = f[10..(10 + h)];
    int p = 10 + h + 1 + 4;
    int n = (int)ReadHead(f, ref p, out int major);
    if (major != 4) throw new Exception("body not array");
    var list = new List<byte[]>(n);
    for (int i = 0; i < n; i++) { int s = p; Skip(f, ref p); list.Add(f[s..p]); }
    return list;
}
static ulong ReadHead(byte[] b, ref int p, out int major)
{
    byte ib = b[p++]; major = ib >> 5; int ai = ib & 31;
    if (ai < 24) return (ulong)ai;
    if (ai == 24) return b[p++];
    if (ai == 25) { ulong v = (ulong)(b[p] << 8 | b[p + 1]); p += 2; return v; }
    if (ai == 26) { ulong v = (ulong)b[p] << 24 | (ulong)b[p + 1] << 16 | (ulong)b[p + 2] << 8 | b[p + 3]; p += 4; return v; }
    if (ai == 27) { ulong v = 0; for (int i = 0; i < 8; i++) v = v << 8 | b[p + i]; p += 8; return v; }
    if (ai == 31) return ulong.MaxValue;
    throw new Exception("bad ai");
}
static void Skip(byte[] b, ref int p)
{
    ulong v = ReadHead(b, ref p, out int m);
    switch (m)
    {
        case 0: case 1: case 7: return;
        case 2: case 3:
            if (v == ulong.MaxValue) { while (b[p] != 0xFF) Skip(b, ref p); p++; } else p += (int)v; return;
        case 4:
            if (v == ulong.MaxValue) { while (b[p] != 0xFF) Skip(b, ref p); p++; } else for (ulong i = 0; i < v; i++) Skip(b, ref p); return;
        case 5:
            if (v == ulong.MaxValue) { while (b[p] != 0xFF) { Skip(b, ref p); Skip(b, ref p); } p++; } else for (ulong i = 0; i < 2 * v; i++) Skip(b, ref p); return;
        case 6: Skip(b, ref p); return;
    }
}

// ---------- Brotli with flush points and window resets ----------
// pieces are encoded in order; flushAfter(i) ends a chunk after piece i (BrotliEncoder.Flush, window kept);
// resetBefore(i) finishes the stream and starts a new encoder before piece i (a keyframe chunk, decodable alone).
// Returns compressed bytes, chunk count and encode seconds.
static (long Bytes, int Chunks, double Secs) Encode(IReadOnlyList<byte[]> pieces, int q, int w, Func<int, bool> flushAfter, Func<int, bool> resetBefore)
{
    long total = 0; int chunks = 0;
    var sw = Stopwatch.StartNew();
    var enc = new BrotliEncoder(q, w);
    var outBuf = new byte[1 << 22];
    bool open = false;
    void Drain(ReadOnlySpan<byte> src, bool final)
    {
        while (true)
        {
            var st = enc.Compress(src, outBuf, out int used, out int wrote, final);
            total += wrote; src = src[used..];
            if (st == OperationStatus.Done && src.Length == 0) return;
            if (st == OperationStatus.InvalidData) throw new Exception("brotli");
        }
    }
    void FlushAll() { OperationStatus st; do { st = enc.Flush(outBuf, out int wrote); total += wrote; } while (st == OperationStatus.DestinationTooSmall); }
    for (int i = 0; i < pieces.Count; i++)
    {
        if (i > 0 && resetBefore(i) && open) { Drain(ReadOnlySpan<byte>.Empty, true); enc.Dispose(); enc = new BrotliEncoder(q, w); chunks++; open = false; }
        Drain(pieces[i], false); open = true;
        if (flushAfter(i) && i < pieces.Count - 1) { FlushAll(); chunks++; }
    }
    Drain(ReadOnlySpan<byte>.Empty, true); chunks++;
    enc.Dispose();
    return (total, chunks, sw.Elapsed.TotalSeconds);
}
static long Gzip(byte[] b) { using var ms = new MemoryStream(); using (var gz = new GZipStream(ms, CompressionLevel.SmallestSize, leaveOpen: true)) gz.Write(b); return ms.Length; }
static long Brotli1(byte[] b, int q = 11, int w = 24) { var o = new byte[BrotliEncoder.GetMaxCompressedLength(b.Length)]; BrotliEncoder.TryCompress(b, o, out int n, q, w); return n; }

// ---------- saves ----------
var opts = new JsonSerializerOptions { WriteIndented = false };
var tapeOf = new Dictionary<string, string>();
var savesByTape = new Dictionary<string, List<(int Record, byte[] Compact, string Indented, JsonNode Node)>>();
foreach (var dir in Directory.GetDirectories(savesRoot))
{
    var list = new List<(int, byte[], string, JsonNode)>();
    string tape = null;
    foreach (var f in Directory.GetFiles(dir, "*.cairnstart.json").OrderBy(x => int.Parse(Path.GetFileName(x)[1..4])))
    {
        var root = JsonNode.Parse(File.ReadAllText(f));
        tape ??= (string)root["tape"];
        var save = root["save"];
        var keep = new JsonObject { ["save"] = save.DeepClone(), ["counters"] = root["cairn_counters"]?.DeepClone() };
        var compact = Encoding.UTF8.GetBytes(keep.ToJsonString(opts));
        var indented = keep.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        list.Add(((int)root["record"], compact, indented, keep));
    }
    savesByTape[tape] = list;
}

P("# Measurements (" + DateTime.Now.ToString("yyyy-MM-dd") + ")");
foreach (var (tape, saves) in args.Length > 1 ? new() : savesByTape)
{
    var seed = tape[..12];
    P($"\n## {seed}: {saves.Count} room-entry saves");
    long raw = saves.Sum(s => (long)s.Compact.Length), rawInd = saves.Sum(s => (long)Encoding.UTF8.GetByteCount(s.Indented));
    P($"raw compact {K(raw)}, raw indented {K(rawInd)}, mean compact {K(raw / saves.Count)}");
    P($"each gzipped alone {K(saves.Sum(s => Gzip(s.Compact)))}; each brotli q11 alone {K(saves.Sum(s => Brotli1(s.Compact)))}");
    var pieces = saves.Select(s => s.Compact).ToList();
    foreach (var q in new[] { 11, 9, 5 })
    {
        var one = Encode(pieces, q, 24, _ => false, _ => false);
        var flush = Encode(pieces, q, 24, _ => true, _ => false);
        var key8 = Encode(pieces, q, 24, _ => true, i => i % 8 == 0);
        var key16 = Encode(pieces, q, 24, _ => true, i => i % 16 == 0);
        P($"q{q} w24: one stream {K(one.Bytes)} ({one.Secs:0.00}s) | flush per save {K(flush.Bytes)} ({flush.Secs:0.00}s) | + keyframe every 8 {K(key8.Bytes)} | every 16 {K(key16.Bytes)}");
    }
    var w22 = Encode(pieces, 11, 22, _ => true, _ => false);
    var w20 = Encode(pieces, 11, 20, _ => true, _ => false);
    P($"q11 flush per save, window 22 (4 MB): {K(w22.Bytes)}; window 20 (1 MB): {K(w20.Bytes)}");

    // JSON structural diff (RFC 6902 style replace/add/remove; arrays of different length replaced whole)
    var diffs = new List<byte[]>();
    long ops = 0;
    for (int i = 1; i < saves.Count; i++)
    {
        var d = new JsonArray();
        JsonDiff(saves[i - 1].Node, saves[i].Node, "", d);
        ops += d.Count;
        diffs.Add(Encoding.UTF8.GetBytes(d.ToJsonString(opts)));
    }
    long dRaw = diffs.Sum(x => (long)x.Length);
    var seq = new List<byte[]> { saves[0].Compact }; seq.AddRange(diffs);
    var dOne = Encode(seq, 11, 24, _ => false, _ => false);
    var dFlush = Encode(seq, 11, 24, _ => true, _ => false);
    P($"JSON patch: {diffs.Count} diffs, {ops} ops, raw {K(dRaw)} (mean {K(dRaw / diffs.Count)}), each gzipped {K(diffs.Sum(Gzip))}; full + diffs brotli q11 one stream {K(dOne.Bytes)}, flush per save {K(dFlush.Bytes)}");
    // keyframes every 8 saves: full save, then diffs; each keyframe resets the window
    var kseq = new List<byte[]>();
    for (int i = 0; i < saves.Count; i++) kseq.Add(i % 8 == 0 ? saves[i].Compact : diffs[i - 1]);
    var kd = Encode(kseq, 11, 24, _ => true, i => i % 8 == 0);
    P($"JSON patch, full every 8 + diffs, flush per save, window reset at each full: {K(kd.Bytes)}");

    // line diff on indented JSON (a text binary-diff stand-in): copy/insert ops
    var ldiffs = new List<byte[]>();
    for (int i = 1; i < saves.Count; i++) ldiffs.Add(Encoding.UTF8.GetBytes(LineDiff(saves[i - 1].Indented, saves[i].Indented)));
    var lseq = new List<byte[]> { Encoding.UTF8.GetBytes(saves[0].Indented) }; lseq.AddRange(ldiffs);
    var lFlush = Encode(lseq, 11, 24, _ => true, _ => false);
    P($"line diff (indented): raw {K(ldiffs.Sum(x => (long)x.Length))}, each gzipped {K(ldiffs.Sum(Gzip))}; full + diffs brotli q11 flush per save {K(lFlush.Bytes)}");

    // lean tape + saves interleaved
    var lean = Directory.GetFiles(tapes, seed + "*").Select(f => File.ReadAllBytes(f)).OrderBy(b => b.Length).First();
    var recs = Records(lean, out var hdr);
    P($"lean tape {K(lean.Length)}, {recs.Count} records, header {hdr.Length} B; one stream q11 {K(Brotli1(lean))}, gzip {K(Gzip(lean))}");
    var mixed = new List<byte[]> { hdr }; var isSave = new List<bool> { false };
    int si = 0;
    for (int r = 0; r < recs.Count; r++)
    {
        while (si < saves.Count && saves[si].Record <= r) { mixed.Add(saves[si].Compact); isSave.Add(true); si++; }
        mixed.Add(recs[r]); isSave.Add(false);
    }
    var leanPieces = new List<byte[]> { hdr }; leanPieces.AddRange(recs);
    long leanOne = Encode(leanPieces, 11, 24, _ => false, _ => false).Bytes;
    var mOne = Encode(mixed, 11, 24, _ => false, _ => false);
    var mRoom = Encode(mixed, 11, 24, i => i + 1 < mixed.Count && isSave[i + 1], _ => false);
    var mRoomSave = Encode(mixed, 11, 24, i => isSave[i] || (i + 1 < mixed.Count && isSave[i + 1]), _ => false);
    var m64 = Encode(mixed, 11, 24, i => i % 64 == 63, _ => false);
    var mRec = Encode(mixed, 11, 24, _ => true, _ => false);
    var mRoom5 = Encode(mixed, 5, 24, i => i + 1 < mixed.Count && isSave[i + 1], _ => false);
    var mRecLean = Encode(leanPieces, 11, 24, _ => true, _ => false);
    P($"lean records only q11: one stream {K(leanOne)}, flush per record {K(mRecLean.Bytes)}");
    P($"lean + saves q11: one stream {K(mOne.Bytes)} (+{100.0 * (mOne.Bytes - leanOne) / leanOne:0}% over lean one stream; {mOne.Secs:0.0}s) | chunk per room {K(mRoom.Bytes)} ({mRoom.Chunks} chunks) | room + save chunks {K(mRoomSave.Bytes)} | every 64 records {K(m64.Bytes)} | flush per record {K(mRec.Bytes)} ({mRec.Chunks} chunks)");
    P($"lean + saves q5 chunk per room: {K(mRoom5.Bytes)} ({mRoom5.Secs:0.00}s)");
    // with JSON patches in place of all but every 8th save
    var mixedD = new List<byte[]> { hdr }; var isSaveD = new List<bool> { false }; si = 0;
    for (int r = 0; r < recs.Count; r++)
    {
        while (si < saves.Count && saves[si].Record <= r) { mixedD.Add(si % 8 == 0 ? saves[si].Compact : diffs[si - 1]); isSaveD.Add(true); si++; }
        mixedD.Add(recs[r]); isSaveD.Add(false);
    }
    var mdRoom = Encode(mixedD, 11, 24, i => i + 1 < mixedD.Count && isSaveD[i + 1], _ => false);
    P($"lean + (full every 8, JSON patch between) q11 chunk per room: {K(mdRoom.Bytes)}");
    // per-save encode cost (q5, q11) as a recorder would pay it at each map move
    var swq = Stopwatch.StartNew(); foreach (var s in saves) Brotli1(s.Compact, 5, 24); var t5 = swq.Elapsed.TotalMilliseconds / saves.Count;
    swq.Restart(); foreach (var s in saves) Brotli1(s.Compact, 11, 24); var t11 = swq.Elapsed.TotalMilliseconds / saves.Count;
    swq.Restart(); foreach (var s in saves) JsonSerializer.Serialize(s.Node); var tj = swq.Elapsed.TotalMilliseconds / saves.Count;
    P($"cost per save (this machine): JSON serialize {tj:0.0} ms; brotli alone q5 {t5:0.0} ms, q11 {t11:0.0} ms");
}

foreach (var f in Directory.GetFiles(tapes, "*.spgn")) DecodeBench.Run(f);
if (args.Length > 1) return;
// ---------- dump tapes: chunk size ----------
foreach (var f in Directory.GetFiles(tapes, "*.spgn").Where(f => new FileInfo(f).Length > 1_000_000).OrderBy(f => new FileInfo(f).Length))
{
    var b = File.ReadAllBytes(f);
    var recs = Records(b, out var hdr);
    var pieces = new List<byte[]> { hdr }; pieces.AddRange(recs);
    bool big = b.Length > 20_000_000;
    P($"\n## dump tape {Path.GetFileName(f)[..12]}{(big ? " (largest Spirebird tape)" : "")}: {K(b.Length)}, {recs.Count} records");
    foreach (var q in big ? new[] { 5, 9 } : new[] { 11, 5 })
    {
        var line = new StringBuilder($"q{q} w24: ");
        var one = Encode(pieces, q, 24, _ => false, _ => false);
        line.Append($"one stream {K(one.Bytes)} ({one.Secs:0.0}s)");
        foreach (var cs in new[] { 16 << 10, 64 << 10, 256 << 10, 1 << 20 })
        {
            long acc = 0; var flushAt = new HashSet<int>();
            for (int i = 0; i < pieces.Count; i++) { acc += pieces[i].Length; if (acc >= cs) { flushAt.Add(i); acc = 0; } }
            var r = Encode(pieces, q, 24, flushAt.Contains, _ => false);
            line.Append($" | flush per {cs >> 10} KB raw {K(r.Bytes)} ({r.Chunks})");
        }
        var pr = Encode(pieces, q, 24, _ => true, _ => false);
        line.Append($" | per record {K(pr.Bytes)}");
        P(line.ToString());
    }
}

static void JsonDiff(JsonNode a, JsonNode b, string path, JsonArray ops)
{
    if (a is JsonObject oa && b is JsonObject ob)
    {
        foreach (var kv in oa) if (!ob.ContainsKey(kv.Key)) ops.Add(new JsonArray("-", path + "/" + kv.Key));
        foreach (var kv in ob)
        {
            if (!oa.TryGetPropertyValue(kv.Key, out var av)) ops.Add(new JsonArray("+", path + "/" + kv.Key, kv.Value?.DeepClone()));
            else JsonDiff(av, kv.Value, path + "/" + kv.Key, ops);
        }
        return;
    }
    if (a is JsonArray aa && b is JsonArray ab && aa.Count == ab.Count)
    {
        for (int i = 0; i < aa.Count; i++) JsonDiff(aa[i], ab[i], path + "/" + i, ops);
        return;
    }
    if (!JsonNode.DeepEquals(a, b)) ops.Add(new JsonArray("=", path, b?.DeepClone()));
}

// Myers-free LCS-ish line diff: common prefix/suffix, then greedy matching through a line-hash index.
static string LineDiff(string a, string b)
{
    var la = a.Split('\n'); var lb = b.Split('\n');
    var idx = new Dictionary<string, List<int>>();
    for (int i = 0; i < la.Length; i++) { if (!idx.TryGetValue(la[i], out var l)) idx[la[i]] = l = new(); l.Add(i); }
    var sb = new StringBuilder();
    int j = 0;
    while (j < lb.Length)
    {
        int bestI = -1, bestLen = 0;
        if (idx.TryGetValue(lb[j], out var cands))
            foreach (var i0 in cands)
            {
                int n = 0; while (i0 + n < la.Length && j + n < lb.Length && la[i0 + n] == lb[j + n]) n++;
                if (n > bestLen) { bestLen = n; bestI = i0; }
                if (cands.Count > 64 && bestLen > 4) break;
            }
        if (bestLen >= 2) { sb.Append('c').Append(bestI).Append(',').Append(bestLen).Append('\n'); j += bestLen; }
        else { sb.Append('+').Append(lb[j]).Append('\n'); j++; }
    }
    return sb.ToString();
}
