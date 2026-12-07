using Spgn;
using Xunit;

/// <summary>
/// Each player's unlocks (spgn-spec core 4.5, Cairn extension E9: header key 120, preamble key 20, Session key 20).
/// No tape with E9 exists yet; the reader is checked on a map shaped as Cairn Recorder writes it, and the older tapes
/// on the fallback's inputs (header keys 104-106).
/// </summary>
public class PlayerUnlockTests
{
    [Fact]
    public void ReadsEachPlayersUnlocksByNetId()
    {
        var raw = new CborMap(new Dictionary<object, object?>
        {
            [1L] = new Dictionary<object, object?>
            {
                [1L] = new List<object?> { "FOOL1_EPOCH", "NEOW_EPOCH" },
                [2L] = new List<object?> { "ENCOUNTER.NIBBITS_WEAK" },
                [3L] = 12L,
            },
            [1000L] = new Dictionary<object, object?> { [1L] = new List<object?>(), [3L] = 0L },
            // Not a player entry: ignored.
            ["x"] = 5L,
        });
        var map = TapePlayerUnlocks.ReadMap(raw);
        Assert.Equal(2, map.Count);
        Assert.Equal(new[] { "FOOL1_EPOCH", "NEOW_EPOCH" }, map[1].UnlockedEpochs);
        Assert.Equal(new[] { "ENCOUNTER.NIBBITS_WEAK" }, map[1].EncountersSeen);
        Assert.Equal(12, map[1].NumberOfRuns);
        Assert.Empty(map[1000].UnlockedEpochs);
        Assert.Empty(map[1000].EncountersSeen);
        Assert.Equal(0, map[1000].NumberOfRuns);
        Assert.Empty(TapePlayerUnlocks.ReadMap(null));
    }

    /// <summary>
    /// Tapes recorded before E9 carry no per-player unlocks, only the merged state of keys 104-106. On the 3-player
    /// ULVJWWA3VLAL that union has every Fool epoch, so it cannot explain the Fool's smaller pool in the recorded run.
    /// </summary>
    [TapeFact("ULVJWWA3VLAL")]
    public void OlderCoopTapesHaveOnlyTheMergedUnlocks()
    {
        var header = SpgnTape.Load(TestTapes.Path("ULVJWWA3VLAL")).Header;
        Assert.Empty(header.PlayerUnlocks);
        Assert.DoesNotContain(header.LockedEpochs, e => e.StartsWith("FOOL", StringComparison.Ordinal));
        Assert.False(header.FirstRunProfile);
        Assert.Empty(SpgnTape.Load(TestTapes.Path("ULVJWWA3VLAL")).Records.OfType<SessionRecord>().SelectMany(s => s.PlayerUnlocks));
    }

    /// <summary>Run A's Cairn tapes (both sides) and Spirebird's: no per-player unlocks yet; Spirebird is never read for key 120.</summary>
    [CoopRunTheory]
    [InlineData("host", "cairn")]
    [InlineData("joiner", "cairn")]
    [InlineData("host", "spirebird")]
    public void RunATapesPredateEachPlayersUnlocks(string side, string recorder)
    {
        string path = CoopReplayTests.Find("GF3JAA623YPV", side, recorder)!;
        var tape = SpgnTape.Load(path);
        Assert.Empty(tape.Header.PlayerUnlocks);
        Assert.All(tape.Records.OfType<SessionRecord>(), s => Assert.Empty(s.PlayerUnlocks));
    }
}
