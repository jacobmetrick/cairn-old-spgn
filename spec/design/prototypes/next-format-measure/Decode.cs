using System.Diagnostics;
using System.IO.Compression;
public static class DecodeBench
{
    // Time to decode a whole Brotli stream (q11, w24) of a file: what a seek pays with a shared window and no keyframes.
    public static void Run(string file)
    {
        var raw = File.ReadAllBytes(file);
        var comp = new byte[BrotliEncoder.GetMaxCompressedLength(raw.Length)];
        BrotliEncoder.TryCompress(raw, comp, out int n, 5, 24);
        var outBuf = new byte[raw.Length];
        double best = double.MaxValue;
        for (int i = 0; i < 5; i++)
        {
            var sw = Stopwatch.StartNew();
            if (!BrotliDecoder.TryDecompress(comp.AsSpan(0, n), outBuf, out int w) || w != raw.Length) throw new Exception("decode");
            best = Math.Min(best, sw.Elapsed.TotalMilliseconds);
        }
        Console.WriteLine($"decode {Path.GetFileName(file)[..12]}: {raw.Length / 1024} KB raw from {n / 1024} KB in {best:0.0} ms");
    }
}
