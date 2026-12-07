using CairnPlayback;
using Xunit;

namespace CairnPlayback.Tests;

/// <summary>The value of a check's <c>--cairn-check-back=RECORD:COUNT[:auto]</c> (<see cref="BulkCheck.ParseBack"/>).</summary>
public class BackCheckTests
{
    [Fact]
    public void RecordAndCount()
    {
        Assert.Equal(new BulkCheck.BackPlan(304, 3, false), BulkCheck.ParseBack("304:3"));
        Assert.Equal(new BulkCheck.BackPlan(121, 1, true), BulkCheck.ParseBack("121:1:auto"));
        Assert.Equal(new BulkCheck.BackPlan(7, 10, false), BulkCheck.ParseBack("\"7:10\""));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("304")]
    [InlineData("304:0")]
    [InlineData("-1:2")]
    [InlineData("304:2:fast")]
    [InlineData("a:b")]
    [InlineData("1:2:auto:x")]
    public void AnythingElseIsOff(string? value) => Assert.Null(BulkCheck.ParseBack(value));
}
