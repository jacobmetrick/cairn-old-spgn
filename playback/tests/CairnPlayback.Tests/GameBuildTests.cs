using CairnPlayback;
using Xunit;

public class GameBuildTests
{
    [Fact]
    public void AcceptsOnlyItsOwnBuild()
    {
        string own = GameBuild.Target;
        Assert.True(GameBuild.Matches("v" + own + ".0"));
        Assert.True(GameBuild.Matches("v" + own + ".1"));
        Assert.True(GameBuild.Matches(own + ".0"));
        Assert.False(GameBuild.Matches(null));
        Assert.False(GameBuild.Matches(""));
        Assert.False(GameBuild.Matches("UNKNOWN"));
        Assert.False(GameBuild.Matches(own == "0.111" ? "v0.114.0" : "v0.111.0"));
        Assert.False(GameBuild.Matches("v" + own + "1.0"));
    }

#if !STS2_0113_OR_LATER
    [Fact]
    public void V0111BuildTargetsV0111() => Assert.Equal("0.111", GameBuild.Target);
#elif !STS2_0114_OR_LATER
    [Fact]
    public void V0113BuildTargetsV0113() => Assert.Equal("0.113", GameBuild.Target);
#else
    [Fact]
    public void DefaultBuildTargetsV0114() => Assert.Equal("0.114", GameBuild.Target);
#endif
}
