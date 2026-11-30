using CairnPlayback;
using Xunit;

/// <summary>
/// A run that ends in a death or a win ends inside the game after the last input, so the replay waits for the run
/// to end before checking it; abandoned and in-progress tapes are checked at once.
/// </summary>
public class RunEndTests
{
    [Theory]
    [InlineData("Defeat", true)]
    [InlineData("Victory", true)]
    [InlineData("defeat", true)]
    [InlineData("Abandoned", false)]
    [InlineData("InProgress", false)]
    [InlineData(null, false)]
    public void WaitsForTheRunToEndOnlyWhenPlayEndedIt(string? result, bool waits) =>
        Assert.Equal(waits, ReplayController.RunEndIsPlayed(result));
}
