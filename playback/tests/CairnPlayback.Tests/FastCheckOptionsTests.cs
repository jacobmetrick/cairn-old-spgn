using CairnPlayback;
using Xunit;

/// <summary>The speed switches of an unattended check, read from fast-check.json (docs/FAST-HEADLESS.md).</summary>
public class FastCheckOptionsTests
{
    [Fact]
    public void AnEmptyFileKeepsEveryDefault() =>
        Assert.Equal(new FastCheckOptions(), FastCheckOptions.Parse("{}"));

    [Fact]
    public void EachSwitchCanBeSetAlone()
    {
        var d = new FastCheckOptions();
        var o = FastCheckOptions.Parse("""
            // comments and trailing commas are fine
            { "TimeScale": 25, "nonInteractive": true, "noHitStop": false, "noCombatReplays": true, "skipCombatPreload": true, }
            """);
        Assert.Equal(25, o.TimeScale);
        Assert.True(o.NonInteractive);
        Assert.False(o.NoHitStop);
        Assert.True(o.NoCombatReplays);
        Assert.True(o.SkipCombatPreload);
        Assert.Equal(d.NonInteractive, FastCheckOptions.Parse("""{ "timeScale": 8 }""").NonInteractive);
    }

    [Theory]
    [InlineData("""{ "timeScale": 0 }""")]
    [InlineData("""{ "timeScale": 1000 }""")]
    [InlineData("""{ "timeScale": "fast" }""")]
    [InlineData("not json")]
    public void ABadFileIsRefused(string json) =>
        Assert.ThrowsAny<Exception>(() => FastCheckOptions.Parse(json));

    [Fact]
    public void AWatchedFastForwardKeepsItsOwnTimeScale() =>
        Assert.Equal(FastSeek.TimeScale, FastCheckOptions.Watched.TimeScale);
}
