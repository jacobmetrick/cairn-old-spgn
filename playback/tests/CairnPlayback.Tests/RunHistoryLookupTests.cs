using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CairnPlayback;
using Spgn;
using Xunit;

namespace CairnPlayback.Tests;

public class RunHistoryLookupTests
{
    private static string History(string seed, long start, string build = "v0.111.0", int ascension = 1, string character = "CHARACTER.NECROBINDER") =>
        $$"""
        {"acts":["ACT.OVERGROWTH"],"ascension":{{ascension}},"build_id":"{{build}}","game_mode":"custom",
         "map_point_history":[[]],"players":[{"character":"{{character}}","deck":[],"id":1}],
         "schema_version":10,"seed":"{{seed}}","start_time":{{start}},"win":true}
        """;

    private static RunHistoryLookup.RunKey Key(string seed = "3Y1JJ59BFHV1", DateTimeOffset? at = null, long? start = null) =>
        new(seed, "v0.111.0", 1, new[] { "CHARACTER.NECROBINDER" }, at, start);

    [Fact]
    public void PicksTheFileWithTheTapesSeedAndPassesItAsIs()
    {
        var files = new[]
        {
            ("1791000000.run", History("AAAAAAAAAAAA", 1791000000)),
            ("1791409887.run", History("3Y1JJ59BFHV1", 1791409887)),
        };
        var m = RunHistoryLookup.Pick(files, Key());
        Assert.NotNull(m);
        Assert.Equal("1791409887.run", m!.FileName);
        Assert.Equal(1791409887, m.StartTime);
        Assert.Equal("3Y1JJ59BFHV1", m.History["seed"]!.GetValue<string>());
        Assert.NotNull(m.History["map_point_history"]);
    }

    [Fact]
    public void NoMatchingFileIsNull()
    {
        var files = new[] { ("1.run", History("AAAAAAAAAAAA", 1)), ("bad.run", "{not json \"3Y1JJ59BFHV1\"") };
        Assert.Null(RunHistoryLookup.Pick(files, Key()));
        Assert.Null(RunHistoryLookup.Pick(Array.Empty<(string, string)>(), Key()));
    }

    [Fact]
    public void OtherBuildAscensionOrCharacterIsAnotherRun()
    {
        Assert.Null(RunHistoryLookup.Pick(new[] { ("1.run", History("3Y1JJ59BFHV1", 1, build: "v0.114.0")) }, Key()));
        Assert.Null(RunHistoryLookup.Pick(new[] { ("1.run", History("3Y1JJ59BFHV1", 1, ascension: 5)) }, Key()));
        Assert.Null(RunHistoryLookup.Pick(new[] { ("1.run", History("3Y1JJ59BFHV1", 1, character: "CHARACTER.IRONCLAD")) }, Key()));
    }

    [Fact]
    public void SameSeedTwiceTakesTheLatestRunStartedBeforeTheTape()
    {
        // Played on 2026-10-07 21:51 UTC and again a week later; the tape was written 2026-10-08 02:53 UTC.
        var files = new[]
        {
            ("1791409887.run", History("3Y1JJ59BFHV1", 1791409887)),
            ("1792000000.run", History("3Y1JJ59BFHV1", 1792000000)),
            ("1791000000.run", History("3Y1JJ59BFHV1", 1791000000)),
        };
        var at = RunHistoryLookup.RecordedAt("3Y1JJ59BFHV1_20261008T025313Z_victory.spgn");
        Assert.Equal(new DateTimeOffset(2026, 10, 8, 2, 53, 13, TimeSpan.Zero), at);
        Assert.Equal("1791409887.run", RunHistoryLookup.Pick(files, Key(at: at))!.FileName);
        // Without a time in the tape's name: the latest.
        Assert.Equal("1792000000.run", RunHistoryLookup.Pick(files, Key())!.FileName);
    }

    [Fact]
    public void RecordedAtNeedsTheRecorderNameShape()
    {
        Assert.Null(RunHistoryLookup.RecordedAt("tape.spgn"));
        Assert.Null(RunHistoryLookup.RecordedAt("3Y1JJ59BFHV1_2026100_victory.spgn"));
    }

    [Fact]
    public void ReadAllOnlyReadsRunFiles()
    {
        string dir = Path.Combine(Path.GetTempPath(), "cairn-history-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "1791409887.run"), History("3Y1JJ59BFHV1", 1791409887));
            File.WriteAllText(Path.Combine(dir, "1791409887.run.corrupt"), "x");
            var before = Directory.GetFiles(dir).Select(f => (f, File.GetLastWriteTimeUtc(f))).ToList();
            var all = RunHistoryLookup.ReadAll(new[] { dir, Path.Combine(dir, "missing") }).ToList();
            Assert.Equal(new[] { "1791409887.run" }, all.Select(a => a.Name));
            Assert.Equal("1791409887.run", RunHistoryLookup.Pick(all, Key())!.FileName);
            Assert.Equal(before, Directory.GetFiles(dir).Select(f => (f, File.GetLastWriteTimeUtc(f))).ToList());
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void TheTapesStartTimePicksThatRunOverTheHeuristic()
    {
        // The same seed played three times; the tape says which run it is (E16), here not the one the heuristic takes.
        var files = new[]
        {
            ("1791409887.run", History("3Y1JJ59BFHV1", 1791409887)),
            ("1792000000.run", History("3Y1JJ59BFHV1", 1792000000)),
            ("1791000000.run", History("3Y1JJ59BFHV1", 1791000000)),
        };
        var at = RunHistoryLookup.RecordedAt("3Y1JJ59BFHV1_20261008T025313Z_victory.spgn");
        Assert.Equal("1791000000.run", RunHistoryLookup.Pick(files, Key(at: at, start: 1791000000))!.FileName);
        Assert.Equal("1792000000.run", RunHistoryLookup.Pick(files, Key(start: 1792000000))!.FileName);
        // The exact run still has to be the tape's run (seed, build, ascension, characters).
        var other = new[] { ("1791000000.run", History("3Y1JJ59BFHV1", 1791000000, ascension: 5)) };
        Assert.Null(RunHistoryLookup.Pick(other, Key(start: 1791000000)));
    }

    [Fact]
    public void NoFileWithTheTapesStartTimeFallsBackToTheHeuristic()
    {
        var files = new[]
        {
            ("1791409887.run", History("3Y1JJ59BFHV1", 1791409887)),
            ("1792000000.run", History("3Y1JJ59BFHV1", 1792000000)),
        };
        var at = RunHistoryLookup.RecordedAt("3Y1JJ59BFHV1_20261008T025313Z_victory.spgn");
        Assert.Equal("1791409887.run", RunHistoryLookup.Pick(files, Key(at: at, start: 1234))!.FileName);
        Assert.Equal("1791409887.run", RunHistoryLookup.Pick(new[] { files[0] }, Key(start: 1234))!.FileName);
    }

    [Fact]
    public void RunParamsKey9IsTheStartTimeOnCairnTapesOnly()
    {
        var raw = new Dictionary<object, object?> { [1L] = new List<object?> { "CHARACTER.NECROBINDER" }, [9L] = 1791409887L };
        Assert.Equal(1791409887L, new RunParams(new CborMap(raw), ours: true).StartTime);
        Assert.Null(new RunParams(new CborMap(raw), ours: false).StartTime);
        Assert.Null(new RunParams(new CborMap(new Dictionary<object, object?>()), ours: true).StartTime);
    }
}
