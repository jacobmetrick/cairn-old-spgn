using System.Text.Json;
using Spgn;
using Xunit;

/// <summary>
/// Reads every golden vector of the spgn-spec checkout beside this repository (<c>..\spgn-spec\vectors</c>) and checks
/// it against its <c>.json</c>, spgn-dump's independent reading: CRC validity, record count, and each record's kind and
/// anchor. <c>bad-crc</c> must fail its CRC. Skipped when there is no spgn-spec checkout beside this one; set
/// <c>SPGN_SPEC_VECTORS</c> to read another folder.
/// </summary>
public class SpecVectorTests
{
    internal static readonly string? Folder = Find();

    private static string? Find()
    {
        if (Environment.GetEnvironmentVariable("SPGN_SPEC_VECTORS") is { Length: > 0 } env) return Directory.Exists(env) ? env : null;
        // A worktree under .claude\worktrees still finds the spgn-spec beside the main checkout.
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, "spgn-spec", "vectors");
            if (Directory.Exists(candidate)) return candidate;
        }
        return null;
    }

    [SpecVectorsFact]
    public void EveryVectorReadsAsSpgnDumpReadsIt()
    {
        var paths = Directory.GetFiles(Folder!, "*.spgn").OrderBy(p => p, StringComparer.Ordinal).ToList();
        Assert.NotEmpty(paths);
        foreach (string path in paths)
        {
            string name = Path.GetFileName(path);
            var tape = SpgnTape.Load(path);
            using var json = JsonDocument.Parse(File.ReadAllText(Path.ChangeExtension(path, ".json")));
            bool crcValid = json.RootElement.GetProperty("container").GetProperty("crc_valid").GetBoolean();
            Assert.True(crcValid == tape.CrcValid, $"{name}: spgn-dump says crc_valid={crcValid}, Playback {tape.CrcValid}");
            var records = json.RootElement.GetProperty("records").EnumerateArray().ToList();
            Assert.True(records.Count == tape.Records.Count, $"{name}: spgn-dump reads {records.Count} records, Playback {tape.Records.Count}");
            for (int i = 0; i < records.Count; i++)
            {
                int kind = records[i].GetProperty("0").GetInt32();
                // Key 1 is the anchor on every kind but the preamble, where it is the seed.
                long anchor = records[i].TryGetProperty("1", out var a) && a.ValueKind == JsonValueKind.Number ? a.GetInt64() : -1;
                var record = tape.Records[i];
                Assert.True(kind == record.KindValue && anchor == record.Anchor,
                    $"{name} record {i}: spgn-dump kind {kind} anchor {anchor}, Playback kind {record.KindValue} anchor {record.Anchor}");
            }
        }
    }

    [SpecVectorsFact]
    public void TheBadCrcVectorFailsItsCrc()
    {
        var bad = SpgnTape.Load(Path.Combine(Folder!, "bad-crc.spgn"));
        var good = SpgnTape.Load(Path.Combine(Folder!, "core-minimal.spgn"));
        Assert.False(bad.CrcValid);
        Assert.True(good.CrcValid);
        Assert.Equal(good.Records.Count, bad.Records.Count);
    }
}

/// <summary>A fact that is skipped when there is no spgn-spec vectors folder beside this repository.</summary>
public sealed class SpecVectorsFactAttribute : FactAttribute
{
    public SpecVectorsFactAttribute()
    {
        if (SpecVectorTests.Folder == null) Skip = "No ..\\spgn-spec\\vectors beside this repository (set SPGN_SPEC_VECTORS to read another folder).";
    }
}
