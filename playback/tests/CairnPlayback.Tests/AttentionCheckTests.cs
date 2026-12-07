using CairnPlayback;
using Xunit;

namespace CairnPlayback.Tests;

/// <summary>
/// A check's <c>--cairn-check-attention[=off|on]</c> (<see cref="BulkCheck.ParseAttention"/>) and the comparison of the
/// two replays' state checksums (<see cref="BulkCheck.CompareChecksums"/>).
/// </summary>
public class AttentionCheckTests
{
    [Fact]
    public void BareOrOffRunsOffFirst()
    {
        Assert.Equal(new BulkCheck.AttentionPlan(false), BulkCheck.ParseAttention(new[] { "--cairn-check", "x.spgn", "--cairn-check-attention" }));
        Assert.Equal(new BulkCheck.AttentionPlan(false), BulkCheck.ParseAttention(new[] { "--cairn-check-attention=off" }));
        Assert.Equal(new BulkCheck.AttentionPlan(false), BulkCheck.ParseAttention(new[] { "--cairn-check-attention=\"off\"" }));
    }

    [Fact]
    public void OnRunsOnFirst() =>
        Assert.Equal(new BulkCheck.AttentionPlan(true), BulkCheck.ParseAttention(new[] { "--headless", "--cairn-check-attention=on" }));

    [Fact]
    public void TheFirstOneCounts() =>
        Assert.Equal(new BulkCheck.AttentionPlan(true), BulkCheck.ParseAttention(new[] { "--cairn-check-attention=on", "--cairn-check-attention" }));

    [Theory]
    [InlineData("")]
    [InlineData("--cairn-check|x.spgn")]
    [InlineData("--cairn-check-attention=")]
    [InlineData("--cairn-check-attention=yes")]
    [InlineData("--cairn-check-attention=ON")]
    [InlineData("--cairn-check-attentionx")]
    [InlineData("--cairn-show-attention")]
    public void AnythingElseIsOff(string args) =>
        Assert.Null(BulkCheck.ParseAttention(args.Split('|', StringSplitOptions.RemoveEmptyEntries)));

    private static readonly (string, string)[] Run = { ("11", "turn 1"), ("22", "play Strike"), ("33", "end turn") };

    [Fact]
    public void EqualChecksumsCompareEqual()
    {
        Assert.Null(BulkCheck.CompareChecksums(Run, "off", Run.ToList(), "on"));
        Assert.Null(BulkCheck.CompareChecksums(Array.Empty<(string, string)>(), "off", Array.Empty<(string, string)>(), "on"));
    }

    [Fact]
    public void ADifferentValueOrContextIsReportedWhereItIs()
    {
        var other = Run.ToArray();
        other[1] = ("23", "play Strike");
        Assert.Equal("checksum 2 of 3/3 differs: off 22 after play Strike, on 23 after play Strike",
            BulkCheck.CompareChecksums(Run, "off", other, "on"));
        other[1] = ("22", "play Defend");
        Assert.StartsWith("checksum 2 of 3/3 differs", BulkCheck.CompareChecksums(Run, "off", other, "on"));
    }

    [Fact]
    public void AnExtraChecksumIsReported()
    {
        var longer = Run.Append(("44", "turn 2")).ToArray();
        Assert.Equal("off made 3 checksums, on 4; the first 3 are equal, then on made 44 after turn 2",
            BulkCheck.CompareChecksums(Run, "off", longer, "on"));
        Assert.Equal("off made 4 checksums, on 3; the first 3 are equal, then off made 44 after turn 2",
            BulkCheck.CompareChecksums(longer, "off", Run, "on"));
    }
}
