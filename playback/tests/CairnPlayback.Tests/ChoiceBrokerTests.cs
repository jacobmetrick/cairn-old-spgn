using CairnPlayback;
using Xunit;

/// <summary>
/// A card selection the game asked for in a combat that has ended is dropped, not answered with the next choice record.
/// Seen on L865GRZWSP5A: a boss's curse choice was up when the fight ended by console <c>kill</c>, so the recording has
/// no choice for it; the next fight's start-of-turn hand choice must get the next record.
/// </summary>
public class ChoiceBrokerTests
{
    private static ChoiceRequest Request(string what, object? combat) => new()
    {
        Description = what,
        Fulfil = _ => null,
        Combat = combat != null ? new WeakReference<object>(combat) : null,
    };

    [Fact]
    public void RequestFromAnEndedCombatIsDroppedAndReported()
    {
        object boss = new(), next = new();
        object? now = boss;
        var dropped = new List<string>();
        var broker = new ChoiceBroker(() => now, r => dropped.Add(r.Description));

        broker.Enqueue(Request("curse", boss));
        now = null;  // the fight ends with the choice still up
        now = next;  // the next fight starts and asks at turn start
        broker.Enqueue(Request("hand", next));

        Assert.True(broker.HasPending);
        Assert.Equal("hand", broker.Dequeue().Description);
        Assert.Equal(new[] { "curse" }, dropped);
        Assert.False(broker.HasPending);
    }

    [Fact]
    public void RequestFromAnEndedCombatIsDroppedOnceCombatIsOver()
    {
        object fight = new();
        object? now = fight;
        var dropped = new List<string>();
        var broker = new ChoiceBroker(() => now, r => dropped.Add(r.Description));
        broker.Enqueue(Request("curse", fight));
        now = null;
        Assert.False(broker.HasPending);
        Assert.Null(broker.Peek());
        Assert.Single(dropped);
    }

    [Fact]
    public void RequestsOfTheCurrentCombatOrOutsideCombatAreKeptInOrder()
    {
        object fight = new();
        object? now = null;
        var dropped = new List<string>();
        var broker = new ChoiceBroker(() => now, r => dropped.Add(r.Description));
        broker.Enqueue(Request("event deck pick", null));
        now = fight;
        broker.Enqueue(Request("discard", fight));
        broker.Enqueue(Request("exhaust", fight));

        Assert.Equal("event deck pick", broker.Dequeue().Description);
        Assert.Equal("discard", broker.Peek()!.Description);
        Assert.Equal("discard", broker.Dequeue().Description);
        Assert.Equal("exhaust", broker.Dequeue().Description);
        Assert.Empty(dropped);
    }
}
