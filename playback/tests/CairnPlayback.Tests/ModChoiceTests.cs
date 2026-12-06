using CairnPlayback;
using MegaCrit.Sts2.Core.Models;
using Xunit;

/// <summary>
/// E13 part E (kind 16): how a recorded result becomes a value of the screen task's type. Reading kind 16 and its roles
/// are tested with written tapes in Cairn Recorder's ModChoiceTests.
/// </summary>
public class ModChoiceTests
{
    [Theory]
    [InlineData(typeof(IEnumerable<RelicModel>), typeof(RelicModel), true)]
    [InlineData(typeof(List<int>), typeof(int), true)]
    [InlineData(typeof(IReadOnlyList<CardModel>), typeof(CardModel), true)]
    [InlineData(typeof(string[]), typeof(string), true)]
    [InlineData(typeof(bool), typeof(bool), false)]
    [InlineData(typeof(string), typeof(string), false)]
    [InlineData(typeof(RelicModel), typeof(RelicModel), false)]
    public void FindsTheElementType(Type type, Type element, bool isList)
    {
        Assert.Equal((element, isList), ModChoiceReplay.ElementType(type));
    }

    [Fact]
    public void BuildsListsArraysAndSingleValues()
    {
        var list = ModChoiceReplay.Build(typeof(IEnumerable<int>), typeof(int), true, new object?[] { 3L, 5L });
        Assert.Equal(new[] { 3, 5 }, Assert.IsType<List<int>>(list));

        var array = ModChoiceReplay.Build(typeof(string[]), typeof(string), true, new object?[] { "a" });
        Assert.Equal(new[] { "a" }, Assert.IsType<string[]>(array));

        // An empty list for "none".
        Assert.Empty(Assert.IsType<List<RelicModel>>(ModChoiceReplay.Build(typeof(IEnumerable<RelicModel>), typeof(RelicModel), true, Array.Empty<object?>())));

        Assert.Equal(true, ModChoiceReplay.Build(typeof(bool), typeof(bool), false, new object?[] { true }));
        Assert.Equal(7, ModChoiceReplay.Build(typeof(int), typeof(int), false, new object?[] { 7L }));
        Assert.Equal(7, ModChoiceReplay.Build(typeof(int?), typeof(int?), false, new object?[] { 7L }));
        Assert.Equal(false, ModChoiceReplay.Build(typeof(bool), typeof(bool), false, Array.Empty<object?>()));
        Assert.Null(ModChoiceReplay.Build(typeof(string), typeof(string), false, Array.Empty<object?>()));
    }
}
