using CairnPlayback;
using Spgn;
using Xunit;

/// <summary>
/// Console commands typed while a fight's first player turn was starting (<see cref="TurnStartConsole"/>): the played
/// Hoarder + Midas custom run 188_REGENT_Standard_0 typed `kill all` at the start of 13 fights; two of them (#162 and
/// #176) came before the turn start's checksum, the fight ending first (CombatEnd #164, checksum #165, no TurnStart).
/// </summary>
public class TurnStartConsoleTests
{
    private static IReadOnlyList<ReplayStep> Steps() => ReplayScript.Build(SpgnTape.Load(TestTapes.Path("188"))).Steps;

    private static int At(IReadOnlyList<ReplayStep> steps, int record)
    {
        for (int i = 0; i < steps.Count; i++) if (steps[i].Record.Index == record) return i;
        throw new InvalidOperationException($"no step for record #{record}");
    }

    [TapeFact("188")]
    public void OnlyTheCommandsBeforeTheTurnStartChecksumAreHeld()
    {
        var steps = Steps();
        var consoles = Enumerable.Range(0, steps.Count)
            .Where(i => steps[i] is { Role: StepRole.Input, Record: ConsoleCommandRecord }).ToList();
        Assert.Equal(13, consoles.Count);
        var held = consoles.Where(i => TurnStartConsole.TypedDuringTurnStart(steps, i)).Select(i => steps[i].Record.Index);
        Assert.Equal(new[] { 162, 176 }, held);
    }

    [TapeFact("188")]
    public void TheTapeEndsTheFightBeforeTheTurnStartGoesOn()
    {
        var steps = Steps();
        Assert.True(TurnStartConsole.EndsFightFirst(steps, At(steps, 162)));
        Assert.True(TurnStartConsole.EndsFightFirst(steps, At(steps, 176)));
    }

    [TapeFact("188")]
    public void TheHoldIsArmedFromTheMapVoteIntoTheFight()
    {
        var steps = Steps();
        // #156 votes for the floor 14 fight; from there on the next decision is the `kill all` typed in its turn start.
        Assert.Equal(At(steps, 162), TurnStartConsole.CommandAhead(steps, At(steps, 156)));
        Assert.Equal(At(steps, 162), TurnStartConsole.CommandAhead(steps, At(steps, 161)));
        Assert.Equal(At(steps, 162), TurnStartConsole.CommandAhead(steps, At(steps, 162)));
        // The floor 13 fight's `kill all` (#150) came after its turn start (#148 checksum, #149 TurnStart).
        Assert.Null(TurnStartConsole.CommandAhead(steps, At(steps, 142)));
        Assert.False(TurnStartConsole.TypedDuringTurnStart(steps, At(steps, 150)));
    }
}
