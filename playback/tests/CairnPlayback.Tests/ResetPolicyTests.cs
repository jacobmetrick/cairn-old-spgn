using Spgn;
using Xunit;

/// <summary>
/// Spirebird Stats 1.3.0 puts its floor-reset rules in the mods list as <c>spirebird-reset-policy</c>. It is run
/// metadata, not a mod, so the replay must not list it as a gameplay mod.
/// </summary>
public class ResetPolicyTests
{
    [Fact]
    public void ResetPolicyEntryIsMetadataNotAMod()
    {
        Assert.True(new TapeMod("spirebird-reset-policy", "v1:abc:no_resets:clean").IsRunMetadata);
        Assert.False(new TapeMod("spirebird_stats", "1.3.0").IsRunMetadata);
        Assert.False(new TapeMod("UltimateCustomRun", "1.7.1").IsRunMetadata);
    }

    [Theory]
    [InlineData("v1:run42:no_resets:clean", "run42", false, false)]
    [InlineData("v1:run42:allowed:clean", "run42", true, false)]
    [InlineData("v1:run42:no_resets:loss", "run42", false, true)]
    [InlineData("v1:a:b:no_resets:clean", "a:b", false, false)]
    public void ParsesVersionOne(string value, string runId, bool allowed, bool violated)
    {
        var policy = SpirebirdResetPolicy.Parse(value);
        Assert.NotNull(policy);
        Assert.Equal(runId, policy.Value.RunId);
        Assert.Equal(allowed, policy.Value.ResetsAllowed);
        Assert.Equal(violated, policy.Value.Violated);
    }

    [Theory]
    [InlineData("")]
    [InlineData("v2:run42:no_resets:clean")]
    [InlineData("v1:run42:maybe:clean")]
    [InlineData("v1:run42:no_resets:draw")]
    [InlineData("v1:no_resets:clean")]
    public void RejectsAnythingElse(string value) => Assert.Null(SpirebirdResetPolicy.Parse(value));

    [Fact]
    public void FindsThePolicyAmongTheMods()
    {
        var mods = new[]
        {
            new TapeMod("spirebird_stats", "1.3.0"),
            new TapeMod("spirebird-reset-policy", "v1:r1:no_resets:loss"),
        };
        var policy = SpirebirdResetPolicy.From(mods);
        Assert.NotNull(policy);
        Assert.True(policy.Value.Violated);
        Assert.Null(SpirebirdResetPolicy.From(new[] { new TapeMod("spirebird_stats", "1.1.0") }));
    }
}
