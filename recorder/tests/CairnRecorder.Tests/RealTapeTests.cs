using MegaCrit.Sts2.Core.Entities.Models;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using Spgn;
using SpgnWriter;
using Xunit;
using Xunit.Abstractions;

/// <summary>
/// Locates test tapes. Tapes are the user's own recordings and are not committed; copy them into
/// <c>tapes/</c> at the repository root (never use the originals in Spirebird's outbox).
/// </summary>
internal static class TestTapes
{
    public static readonly string Directory = FindDirectory();

    private static string FindDirectory()
    {
        // recorder\tapes of this checkout, else (from a worktree under the monorepo's .claude\worktrees) the main
        // checkout's recorder\tapes, found as <monorepo>\recorder\tapes on the way up.
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            foreach (string candidate in new[] { Path.Combine(dir.FullName, "tapes"), Path.Combine(dir.FullName, "recorder", "tapes") })
                if (System.IO.Directory.Exists(candidate)) return candidate;
        }
        return "";
    }

    public static IEnumerable<string> All() =>
        Directory.Length == 0 ? Array.Empty<string>() : System.IO.Directory.GetFiles(Directory, "*.spgn").OrderBy(p => p);

    /// <summary>Journals of runs still in progress, copied into <c>tapes/</c> like the tapes.</summary>
    public static IEnumerable<string> Journals() =>
        Directory.Length == 0 ? Array.Empty<string>() : System.IO.Directory.GetFiles(Directory, "*.journal").OrderBy(p => p);
}

public class RealTapeTests
{
    private readonly ITestOutputHelper _out;

    public RealTapeTests(ITestOutputHelper output) => _out = output;

    /// <summary>
    /// Re-encodes every record of every tape in tapes/ with this recorder's encoder and checks that the result is
    /// byte-identical to the original record, then rebuilds the whole container and parses it back. This shows the
    /// writer produces exactly the encoding the reader and replayer were built against. Skips when tapes/ is empty.
    /// </summary>
    [Fact]
    public void EncoderReproducesRecordedTapesByteForByte()
    {
        var tapes = TestTapes.All().ToList();
        if (tapes.Count == 0)
        {
            _out.WriteLine("No tapes in tapes/; nothing to compare.");
            return;
        }
        foreach (string path in tapes)
        {
            byte[] original = File.ReadAllBytes(path);
            var tape = SpgnTape.Parse(original);
            Assert.True(tape.CrcValid, path);
            int bodyEnd = original.Length - 4;
            var reencoded = new List<byte[]>(tape.Records.Count);
            for (int i = 0; i < tape.Records.Count; i++)
            {
                int start = tape.Records[i].Offset;
                int end = i + 1 < tape.Records.Count ? tape.Records[i + 1].Offset : bodyEnd;
                byte[] mine = CborEncoder.Encode(tape.Records[i].Raw.Raw);
                Assert.True(original.AsSpan(start, end - start).SequenceEqual(mine),
                    $"{Path.GetFileName(path)} record #{i} ({tape.Records[i].Describe()}) encodes differently.");
                reencoded.Add(mine);
            }
            byte[] rebuilt = TapeBuilder.Build(ToCMap(tape.Header.Raw.Raw), reencoded);
            Assert.Equal(original, rebuilt);
            var again = SpgnTape.Parse(rebuilt);
            Assert.True(again.CrcValid);
            Assert.Equal(tape.Records.Select(r => r.Describe()), again.Records.Select(r => r.Describe()));
            _out.WriteLine($"{Path.GetFileName(path)}: {tape.Records.Count} records, byte-identical.");
        }
    }

    /// <summary>
    /// The session count computed from the records equals what Spirebird wrote. Spirebird's rollback field is 0 on
    /// every tape: its scan reads key 3 of each record as an RNG map and stops at the first record where it is not,
    /// which is the preamble (key 3 is the commit). This recorder counts rollbacks from all records instead, so its
    /// own tapes must carry the count computed from their records.
    /// </summary>
    [Fact]
    public void SessionCountsMatchRecordedHeaders()
    {
        foreach (string path in TestTapes.All())
        {
            var tape = SpgnTape.Load(path);
            var journal = JournalReader.Read(tape.Records.SelectMany(r => CborEncoder.Encode(r.Raw.Raw)).ToArray());
            var summary = JournalSummary.Of(journal);
            Assert.Equal(tape.Header.Sessions, summary.Sessions);
            if (Recorder.IsOwnName(tape.Header.Raw.List(6)?.FirstOrDefault() as string))
                Assert.Equal(summary.Rollbacks, tape.Header.Rollbacks); // this recorder's own tapes
            else
                Assert.Equal(0, tape.Header.Rollbacks);
            _out.WriteLine($"{Path.GetFileName(path)}: sessions {summary.Sessions}, rollbacks {summary.Rollbacks}, " +
                           $"discarded decisions {summary.DiscardedDecisions} (Spirebird wrote {tape.Header.Raw.Map(9)?.Int(3)}).");
        }
    }

    private static CMap ToCMap(Dictionary<object, object?> raw)
    {
        var map = new CMap();
        foreach (var (k, v) in raw) map.Add((long)k, v);
        return map;
    }

    /// <summary>
    /// A choice payload made by the installed game's own <see cref="PacketWriter"/> decodes with the reader's
    /// <see cref="NetChoiceDecoder"/>, so choice records the recorder writes in the game read back outside it.
    /// </summary>
    [Fact]
    public void GameSerializedIndexChoiceDecodes()
    {
        var result = new NetPlayerChoiceResult { type = PlayerChoiceType.Index, indexes = new List<int> { 2, 0 } };
        var writer = new PacketWriter();
        result.Serialize(writer);
        byte[] payload = writer.Buffer.AsSpan(0, writer.BytePosition).ToArray();

        var tape = SpgnTape.Parse(TapeBuilder.Build(
            TapeBuilder.Header(new PreambleInfo { Seed = "S" }, new FinalizeInfo()),
            new[] { CborEncoder.Encode(TapeRecords.Choice(1, 3, 1, payload, (int)result.type, null)) }));
        var choice = Assert.IsType<ChoiceRecord>(tape.Records[0]);
        Assert.Equal(new[] { 2, 0 }, choice.Indexes);
        Assert.Equal((int)PlayerChoiceType.Index, choice.ChoiceType);
    }
}
