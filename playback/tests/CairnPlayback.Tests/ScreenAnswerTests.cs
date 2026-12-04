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
        Assert.Same(screen.CompletionSource, ScreenAnswer.Pending<IEnumerable<CardModel>>(screen));
    }

    [Fact]
    public void FindsACompletionDeclaredOnABaseType()
    {
        Assert.NotNull(ScreenAnswer.Pending<IEnumerable<CardModel>>(new DerivedGrid()));
    }

    [Fact]
    public void IgnoresACompletionThatHasAResult()
    {
        var screen = new OwnScreen();
        screen.CompletionSource.SetResult(Array.Empty<CardModel>());
        Assert.Null(ScreenAnswer.Pending<IEnumerable<CardModel>>(screen));
    }

    [Fact]
    public void DoesNotGuessBetweenTwoPendingCompletions()
    {
        Assert.Null(ScreenAnswer.Pending<IEnumerable<CardModel>>(new TwoCompletions()));
    }

    [Fact]
    public void TakesTheOtherWhenOneOfTwoIsDone()
    {
        var screen = new TwoCompletions();
        screen.First.SetResult(Array.Empty<CardModel>());
        Assert.NotNull(ScreenAnswer.Pending<IEnumerable<CardModel>>(screen));
    }

    [Fact]
    public void IgnoresCompletionsOfOtherResultTypes()
    {
        Assert.Null(ScreenAnswer.Pending<IEnumerable<CardModel>>(new OtherResult()));
    }

    [Fact]
    public void FindsAPendingCompletionOfItsOwnResultType()
    {
        Assert.NotNull(ScreenAnswer.Pending<int?>(new OtherResult()));
    }

    [Fact]
    public void ASingleResultScreenStillCountsAsWaiting()
    {
        // ARAM: Mayhem's rune screen waits on a TaskCompletionSource<RelicModel?>: no card answer fits it, but the replay
        // must still not move past it.
        Assert.Equal(new[] { "_completionSource" }, ScreenAnswer.PendingTasks(new OtherResult()));
    }

    [Fact]
    public void AScreenWithEveryTaskDoneIsNotWaiting()
    {
        var screen = new OwnScreen();
        screen.CompletionSource.SetResult(Array.Empty<CardModel>());
        Assert.Empty(ScreenAnswer.PendingTasks(screen));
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
