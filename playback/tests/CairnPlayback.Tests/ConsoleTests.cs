using Spgn;
using Xunit;

/// <summary>Dev console commands (Cairn E14), read from the spgn-spec vector cairn-console.</summary>
public class ConsoleTests
{
    private static string Vector(string name) => Path.Combine(AppContext.BaseDirectory, "Vectors", name + ".spgn");

    [Fact]
    public void OnlyTheRunChangingCommandIsAnInput()
    {
        var tape = SpgnTape.Load(Vector("cairn-console"));
        Assert.True(tape.CrcValid);
        Assert.Equal(9, tape.Records.Count);

        var commands = tape.Records.OfType<ConsoleCommandRecord>().ToList();
        Assert.Equal(new[] { "gold 99", "unlock all", "log Generic Debug", "gld 5" }, commands.Select(c => c.Line));
        Assert.Equal(1UL, commands[0].Issuer);
        Assert.False(commands[3].Known);

        var inputs = ReplayScript.Build(tape).Steps.Where(s => s.Record is ConsoleCommandRecord && s.Role == StepRole.Input).ToList();
        Assert.Equal(4, Assert.Single(inputs).Record.Index);
        Assert.Equal(1, ReplayScript.Build(tape).DecisionCount);
    }

    [Fact]
    public void TheHeaderSaysTheRunUsedTheConsole()
    {
        var use = ConsoleUse.FromHeader(SpgnTape.Load(Vector("cairn-console")).Header)!;
        Assert.Equal(new ConsoleUse(false, true, 4, 1), use);
        Assert.True(use.Used);
    }

    [Fact]
    public void OlderTapesHaveNoConsoleSummary()
    {
        Assert.Null(ConsoleUse.FromHeader(SpgnTape.Load(Vector("cairn-custom-branch")).Header));
    }
}

/// <summary>
/// A command the game refuses or that throws is taken as refused in the recording too (E14 keeps no outcome): the
/// played custom run L865GRZWSP5A typed `card THE_HUNT+` (refused: no such card ID) and `card SURVIVOR` out of combat
/// (the game threw), and the run went on.
/// </summary>
public class ConsoleRefusalTests
{
    private static ConsoleCommandRecord Command(string line)
    {
        var tape = SpgnTape.Load(Path.Combine(AppContext.BaseDirectory, "Vectors", "cairn-console.spgn"));
        return tape.Records.OfType<ConsoleCommandRecord>().First(c => c.Line == line);
    }

    [Fact]
    public void AnUnsuccessfulResultIsARefusal()
    {
        var refusal = CairnPlayback.ConsoleReplay.Refusal(Command("gold 99"), null, false, "Card 'THE_HUNT+' not found", null);
        Assert.Equal("console `gold 99` was refused: Card 'THE_HUNT+' not found", refusal);
    }

    [Fact]
    public void AThrownExceptionIsARefusal()
    {
        var refusal = CairnPlayback.ConsoleReplay.Refusal(Command("gold 99"), new NullReferenceException("boom"), true, "", null);
        Assert.Equal("console `gold 99` threw NullReferenceException: boom", refusal);
    }

    [Fact]
    public void AFailedTaskIsARefusal()
    {
        var refusal = CairnPlayback.ConsoleReplay.Refusal(Command("gold 99"), null, true, "", Task.FromException(new InvalidOperationException("no pile")));
        Assert.Equal("console `gold 99` failed: no pile", refusal);
    }

    [Fact]
    public void ACommandThatWorkedIsNoRefusal()
    {
        Assert.Null(CairnPlayback.ConsoleReplay.Refusal(Command("gold 99"), null, true, "Added 99 gold", Task.CompletedTask));
    }
}
