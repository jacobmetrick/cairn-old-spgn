using CairnPlayback;
using Spgn;
using Xunit;

/// <summary>Which rooms before a landing the engine's states are kept for (<see cref="EngineStates"/>, §8.11).</summary>
public class EngineStatesTests
{
    [Fact]
    public void KeepsWholeRoomsUntilFifteenDecisions()
    {
        // Rooms start at 300, 200, 100, 0 (nearest first); 6 decisions in the nearest, 0 in an event room, 12 before it.
        var starts = new List<int> { 300, 200, 100, 0 };
        var states = Enumerable.Range(301, 6).Concat(Enumerable.Range(101, 12)).Concat(Enumerable.Range(1, 9));
        Assert.Equal(new[] { 300, 200, 100 }, EngineStates.RoomsToKeep(starts, states));
    }

    [Fact]
    public void OneLongFightIsEnough()
    {
        var starts = new List<int> { 300, 200 };
        Assert.Equal(new[] { 300 }, EngineStates.RoomsToKeep(starts, Enumerable.Range(301, 40)));
    }

    [Fact]
    public void KeepsAllWhenTheRunIsShort()
    {
        var starts = new List<int> { 50, 10 };
        Assert.Equal(new[] { 50, 10 }, EngineStates.RoomsToKeep(starts, new[] { 11, 12, 51 }));
    }

    [TapeFact("0VSKKWZQY9D2")]
    public void RoomStartsAreTheRoomEntriesBeforeTheLanding()
    {
        var tape = SpgnTape.Load(TestTapes.Path("0VSKKWZQY9D2"));
        int landing = EngineStates.RoomStartAt(tape, 15) ?? throw new Xunit.Sdk.XunitException("no floor 15");
        var starts = EngineStates.RoomStartsBefore(tape.Records, landing, EngineStates.MaxRooms);
        Assert.Equal(EngineStates.MaxRooms, starts.Count);
        Assert.True(starts.SequenceEqual(starts.OrderByDescending(s => s)));
        Assert.All(starts, s => Assert.True(s < landing));
        var floors = starts.Select(s => ((BoundaryRecord)tape.Records.First(r => r.Index == s)).TotalFloor).ToList();
        Assert.Equal(14, floors[0]);
    }
}
