using CairnPlayback;
using Spgn;
using Xunit;

/// <summary>
/// The game's build (Cairn E20, header key 122), read from the spgn-spec vector cairn-linux-build: a tape recorded on the
/// native Linux build of v0.114.0, whose main_assembly_hash differs from the Windows build's. The platform is shown,
/// never compared: the same game version on another platform is the same game.
/// </summary>
public class PlatformTests
{
    private static SpgnTape Vector(string name) => SpgnTape.Load(Path.Combine(AppContext.BaseDirectory, "Vectors", name + ".spgn"));

    [Fact]
    public void ReadsTheLinuxBuildFromTheHeader()
    {
        var tape = Vector("cairn-linux-build");
        Assert.True(tape.CrcValid);
        Assert.Equal(5, tape.Records.Count);
        Assert.Equal("v0.114.0", tape.Header.GameVersion);
        Assert.Equal("Linux", tape.Header.Platform);
        Assert.Equal(-18123171, tape.Header.MainAssemblyHash);
        Assert.Equal("Linux", ReplaySource.FromTape(tape).Platform);
    }

    [Fact]
    public void TapesWithoutItHaveNoPlatform()
    {
        var header = Vector("cairn-console").Header;
        Assert.Null(header.Platform);
        Assert.Null(header.MainAssemblyHash);
    }

    [Theory]
    [InlineData("v0.114.0")]
    [InlineData("V0.114.0")]
    public void ALinuxTapeIsTheSameGameVersionOnWindows(string running)
    {
        // The Windows build of v0.114.0 has main_assembly_hash -1918903744; only the version is compared.
        var linux = Vector("cairn-linux-build").Header;
        var windows = Vector("cairn-console").Header;
        Assert.True(GameBuild.SameGameVersion(linux.GameVersion, running));
        Assert.True(GameBuild.SameGameVersion(windows.GameVersion, running));
        Assert.True(GameBuild.SameGameVersion(linux.GameVersion, windows.GameVersion));
    }

    [Fact]
    public void AnotherVersionIsAnotherGame()
    {
        Assert.False(GameBuild.SameGameVersion("v0.113.1", "v0.114.0"));
        Assert.False(GameBuild.SameGameVersion("", "v0.114.0"));
        Assert.False(GameBuild.SameGameVersion("v0.114.0", null));
    }

    [Fact]
    public void ALinuxTapeReplaysLikeAnyOther()
    {
        // The replay script does not look at the platform: same steps as the tape's records say.
        var tape = Vector("cairn-linux-build");
        var script = ReplayScript.Build(tape);
        Assert.Equal(tape.Records.Count, script.Steps.Count);
        Assert.Equal(TapeProducer.Ours, tape.Header.Producer);
    }

    [Theory]
    [InlineData("v0.114.0", "a7b9a9c0", "Linux", "v0.114.0 (a7b9a9c0, Linux)")]
    [InlineData("v0.114.0", "a7b9a9c0", null, "v0.114.0 (a7b9a9c0)")]
    [InlineData("v0.114.0", null, "Windows", "v0.114.0 (Windows)")]
    [InlineData("v0.114.0", "", null, "v0.114.0")]
    [InlineData(null, null, null, "an unknown version")]
    public void DescribesTheBuildForTheLog(string? version, string? commit, string? platform, string expected) =>
        Assert.Equal(expected, GameBuild.Describe(version, commit, platform));
}
