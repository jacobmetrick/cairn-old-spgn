using Spgn;
using SpgnWriter;
using Xunit;

/// <summary>
/// The game's build (spgn-spec E20): preamble key 36 and header key 122 hold the platform and the build's
/// main_assembly_hash. The hash differs between the Windows and Linux builds of one release (v0.114.0: -1918903744 on
/// Windows, -18123171 on Linux), so it is recorded for information and the game version (header key 2) is unchanged.
/// </summary>
public class GameBuildTests
{
    private static readonly Dictionary<int, long> Rng = new() { { 0, 1 } };
    private static readonly Dictionary<ulong, IReadOnlyDictionary<int, long>> Players = new() { { 1, Rng } };

    private static CMap Preamble(GameBuildInfo? build, string recorder = Recorder.Name) => TapeRecords.Preamble(new PreambleInfo
    {
        Seed = "BUILD",
        GameVersion = "v0.114.0",
        GitCommit = "a7b9a9c0",
        RecorderName = recorder,
        RunParams = new RunParamsInfo { Characters = new() { "CHARACTER.IRONCLAD" } },
        Build = build,
    });

    private static (byte[] Bytes, SpgnTape Tape) Finish(CMap preamble) =>
        TapeBuilder.FromJournal(JournalReader.Read(new[] { preamble, TapeRecords.Boundary(1, BoundaryType.RunStart, Rng, Players, 0, 0, "") }
            .SelectMany(r => CborEncoder.Encode(r)).ToArray()), _ => new FinalizeInfo { Result = TapeResult.Defeat });

    [Fact]
    public void ALinuxTapeSaysSoAndKeepsItsGameVersion()
    {
        var (bytes, tape) = Finish(Preamble(new GameBuildInfo { Platform = "Linux", MainAssemblyHash = -18123171 }));
        Assert.True(SpgnTape.Parse(bytes).CrcValid);
        Assert.Equal("v0.114.0", tape.Header.GameVersion);
        Assert.Equal("a7b9a9c0", tape.Header.GitCommit);
        Assert.Equal("net:v0.114.0", tape.Header.Raw.String(103));
        Assert.Equal("Linux", tape.Header.Platform);
        Assert.Equal(-18123171, tape.Header.MainAssemblyHash);
        var key122 = tape.Header.Raw.Map(122)!;
        Assert.Equal("Linux", key122.String(1));
        Assert.Equal(-18123171L, key122.Long(2));
    }

    [Fact]
    public void WindowsAndLinuxTapesOfOneReleaseDifferOnlyInKey122()
    {
        var (_, windows) = Finish(Preamble(new GameBuildInfo { Platform = "Windows", MainAssemblyHash = -1918903744 }));
        var (_, linux) = Finish(Preamble(new GameBuildInfo { Platform = "Linux", MainAssemblyHash = -18123171 }));
        Assert.Equal(windows.Header.GameVersion, linux.Header.GameVersion);
        Assert.Equal(windows.Header.GitCommit, linux.Header.GitCommit);
        Assert.Equal(windows.Header.ModelIdHash, linux.Header.ModelIdHash);
        Assert.NotEqual(windows.Header.MainAssemblyHash, linux.Header.MainAssemblyHash);
        Assert.Equal(windows.Header.Raw.Map(9)!.Bool(7), linux.Header.Raw.Map(9)!.Bool(7));
    }

    [Fact]
    public void ThePreambleRoundTripKeepsIt()
    {
        var read = TapeRecords.ReadPreamble(new CborMap((Dictionary<object, object?>)new CborReader(
            CborEncoder.Encode(Preamble(new GameBuildInfo { Platform = "Linux", MainAssemblyHash = -18123171 })), 0).Read()!));
        Assert.Equal("Linux", read.Build!.Platform);
        Assert.Equal(-18123171, read.Build.MainAssemblyHash);
    }

    [Fact]
    public void EitherValueMayBeMissing()
    {
        var (_, tape) = Finish(Preamble(new GameBuildInfo { Platform = "Linux" }));
        Assert.Equal("Linux", tape.Header.Platform);
        Assert.Null(tape.Header.MainAssemblyHash);
        Assert.Null(tape.Header.Raw.Map(122)!.Long(2));
    }

    [Fact]
    public void LeftOutWhenUnknown()
    {
        var preamble = Preamble(null);
        Assert.DoesNotContain(preamble, kv => kv.Key == 36);
        var (_, tape) = Finish(preamble);
        Assert.Null(tape.Header.Raw.Map(122));
        Assert.Null(tape.Header.Platform);
    }

    [Fact]
    public void OtherProducersKey122IsNotOurs()
    {
        var (_, tape) = Finish(Preamble(new GameBuildInfo { Platform = "Linux", MainAssemblyHash = 1 }, recorder: "example-recorder"));
        Assert.Null(tape.Header.Platform);
        Assert.Null(tape.Header.MainAssemblyHash);
    }
}
