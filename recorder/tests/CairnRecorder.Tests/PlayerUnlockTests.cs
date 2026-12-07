using Spgn;
using SpgnWriter;
using Xunit;

/// <summary>
/// Each player's own unlocks (preamble key 20, header key 120, session key 20): card offers use the owning player's
/// unlocks, which in co-op differ from the run's merged unlock state in keys 104/105.
/// </summary>
public class PlayerUnlockTests
{
    private const ulong Host = 76561190000000001;
    private const ulong Mate = 76561190000000002;

    private static Dictionary<ulong, PlayerUnlockInfo> TwoPlayers() => new()
    {
        [Mate] = new PlayerUnlockInfo { UnlockedEpochs = new() { "FOOL1_EPOCH" }, EncountersSeen = new(), NumberOfRuns = 3 },
        [Host] = new PlayerUnlockInfo
        {
            UnlockedEpochs = new() { "FOOL1_EPOCH", "FOOL2_EPOCH", "FOOL5_EPOCH" },
            EncountersSeen = new() { "ENCOUNTER.SHRINKER_BEETLE_WEAK" },
            NumberOfRuns = 41,
        },
    };

    [Fact]
    public void PreambleAndHeaderCarryEveryPlayersUnlocks()
    {
        var preamble = new PreambleInfo { Seed = "COOP", Multiplayer = true, PlayerUnlocks = TwoPlayers() };
        var record = CborEncoder.Encode(TapeRecords.Preamble(preamble));
        var read = TapeRecords.ReadPreamble(new CborMap((Dictionary<object, object?>)new CborReader(record, 0).Read()!));
        Assert.Equal(new[] { Host, Mate }, read.PlayerUnlocks.Keys.OrderBy(k => k));
        Assert.Equal(41, read.PlayerUnlocks[Host].NumberOfRuns);
        Assert.Equal(new[] { "FOOL1_EPOCH" }, read.PlayerUnlocks[Mate].UnlockedEpochs);

        var tape = SpgnTape.Parse(TapeBuilder.Build(TapeBuilder.Header(read, new FinalizeInfo()), new[] { record }));
        Assert.True(tape.CrcValid);
        var host = tape.Header.PlayerUnlocks[Host];
        Assert.Equal(new[] { "FOOL1_EPOCH", "FOOL2_EPOCH", "FOOL5_EPOCH" }, host.UnlockedEpochs);
        Assert.Equal(new[] { "ENCOUNTER.SHRINKER_BEETLE_WEAK" }, host.EncountersSeen);
        Assert.Equal(3, tape.Header.PlayerUnlocks[Mate].NumberOfRuns);
    }

    [Fact]
    public void KeysAreLeftOutWithoutUnlocks()
    {
        var preamble = TapeRecords.Preamble(new PreambleInfo { Seed = "S" });
        Assert.DoesNotContain(preamble, kv => kv.Key == 20);
        Assert.DoesNotContain(TapeBuilder.Header(new PreambleInfo { Seed = "S" }, new FinalizeInfo()), kv => kv.Key == 120);
        var tape = SpgnTape.Parse(TapeBuilder.Build(TapeBuilder.Header(new PreambleInfo { Seed = "S" }, new FinalizeInfo()),
            Array.Empty<byte[]>()));
        Assert.Empty(tape.Header.PlayerUnlocks);
    }

    [Fact]
    public void SessionRecordCarriesUnlocksOnResume()
    {
        var empty = new Dictionary<ulong, IReadOnlyDictionary<int, long>>();
        var tape = SpgnTape.Parse(TapeBuilder.Build(
            TapeBuilder.Header(new PreambleInfo { Seed = "S" }, new FinalizeInfo()),
            new[]
            {
                CborEncoder.Encode(TapeRecords.Session(1, 1796000000, new Dictionary<int, long>(), empty, TwoPlayers())),
                CborEncoder.Encode(TapeRecords.Session(1, 1796000100, new Dictionary<int, long>(), empty)),
            }));
        var withUnlocks = Assert.IsType<SessionRecord>(tape.Records[0]);
        Assert.Equal(41, withUnlocks.PlayerUnlocks[Host].NumberOfRuns);
        Assert.Empty(Assert.IsType<SessionRecord>(tape.Records[1]).PlayerUnlocks);
    }
}
