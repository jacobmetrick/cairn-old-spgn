using CairnPlayback;
using MegaCrit.Sts2.Core.Models;
using Xunit;

/// <summary>
/// The fallback that answers a card screen a mod shows without asking the card selector: which completion it sets,
/// and how a recorded index picks the offered cards. Plain classes stand in for the screens.
/// </summary>
public class ScreenAnswerTests
{
    private class OwnScreen
    {
        public readonly TaskCompletionSource<IEnumerable<CardModel>> CompletionSource = new();
    }

    private class GridBase
    {
        protected readonly TaskCompletionSource<IEnumerable<CardModel>> _completionSource = new();
    }

    private class DerivedGrid : GridBase { }

    private class TwoCompletions
    {
        public readonly TaskCompletionSource<IEnumerable<CardModel>> First = new();
        private readonly TaskCompletionSource<IEnumerable<CardModel>> _second = new();
    }

    private class OtherResult
    {
        private readonly TaskCompletionSource<int?> _completionSource = new();
    }

    [Fact]
    public void FindsThePublicCompletionOfAModsScreen()
    {
        var screen = new OwnScreen();
        Assert.Same(screen.CompletionSource, ScreenAnswer.PendingCompletion(screen));
    }

    [Fact]
    public void FindsACompletionDeclaredOnABaseType()
    {
        Assert.NotNull(ScreenAnswer.PendingCompletion(new DerivedGrid()));
    }

    [Fact]
    public void IgnoresACompletionThatHasAResult()
    {
        var screen = new OwnScreen();
        screen.CompletionSource.SetResult(Array.Empty<CardModel>());
        Assert.Null(ScreenAnswer.PendingCompletion(screen));
    }

    [Fact]
    public void DoesNotGuessBetweenTwoPendingCompletions()
    {
        Assert.Null(ScreenAnswer.PendingCompletion(new TwoCompletions()));
    }

    [Fact]
    public void TakesTheOtherWhenOneOfTwoIsDone()
    {
        var screen = new TwoCompletions();
        screen.First.SetResult(Array.Empty<CardModel>());
        Assert.NotNull(ScreenAnswer.PendingCompletion(screen));
    }

    [Fact]
    public void IgnoresCompletionsOfOtherResultTypes()
    {
        Assert.Null(ScreenAnswer.PendingCompletion(new OtherResult()));
    }

    [Fact]
    public void AnIndexPicksTheOfferedCardsInRecordedOrder()
    {
        var (picked, error) = ScreenAnswer.Pick(new[] { 2, 0 }, new[] { "a", "b", "c" }, "Screen");
        Assert.Null(error);
        Assert.Equal(new[] { "c", "a" }, picked);
    }

    [Fact]
    public void NoIndexIsASkip()
    {
        var (picked, error) = ScreenAnswer.Pick(Array.Empty<int>(), (IReadOnlyList<string>?)null, "Screen");
        Assert.Null(error);
        Assert.Empty(picked!);
    }

    [Fact]
    public void AnIndexOnAScreenWithUnknownOrderIsReported()
    {
        var (picked, error) = ScreenAnswer.Pick(new[] { 1 }, (IReadOnlyList<string>?)null, "NGemUpgradeSelectScreen");
        Assert.Null(picked);
        Assert.Contains("does not know the order", error);
    }

    [Fact]
    public void AnIndexPastTheOffersIsReported()
    {
        var (picked, error) = ScreenAnswer.Pick(new[] { 3 }, new[] { "a", "b" }, "Screen");
        Assert.Null(picked);
        Assert.Contains("offers 2 cards", error);
    }
}
