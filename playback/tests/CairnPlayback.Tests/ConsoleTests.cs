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

/// <summary>
/// The game's answer to each command (Cairn E14 part B, kind 17), read from the spgn-spec vector cairn-console-result: the
/// seed a seedless `fight` rolled, and refusals recorded rather than inferred.
/// </summary>
public class ConsoleResultTests
{
    private static List<ConsoleCommandRecord> Commands()
    {
        var tape = SpgnTape.Load(Path.Combine(AppContext.BaseDirectory, "Vectors", "cairn-console-result.spgn"));
        Assert.True(tape.CrcValid);
        Assert.Equal(14, tape.Records.Count);
        return tape.Records.OfType<ConsoleCommandRecord>().ToList();
    }

    [Fact]
    public void EachCommandHasItsResult()
    {
        var commands = Commands();
        Assert.Equal(new[] { "card SURVIVOR", "card THE_HUNT+", "fight SLIMES_WEAK", "energy 3" }, commands.Select(c => c.Line));
        Assert.Equal(new bool?[] { true, true, false, false }, commands.Select(c => c.Refused));
        Assert.Equal("System.NullReferenceException", commands[0].Threw);
        Assert.Equal("Card 'THE_HUNT+' not found", commands[1].Message);
        // Above 2^63: read as unsigned. The room exit comes between the command and its result.
        Assert.Equal(12345678901234567890UL, commands[2].EncounterSeed);
        Assert.Equal(commands[2].Index + 2, commands[2].Result!.Index);
        Assert.Null(commands[3].EncounterSeed);
    }

    [Fact]
    public void ResultsAreNotInputs()
    {
        var tape = SpgnTape.Load(Path.Combine(AppContext.BaseDirectory, "Vectors", "cairn-console-result.spgn"));
        var script = ReplayScript.Build(tape);
        Assert.All(script.Steps.Where(s => s.Record is ConsoleResultRecord), s => Assert.Equal(StepRole.Info, s.Role));
        Assert.Equal(4, script.Steps.Count(s => s.Record is ConsoleCommandRecord && s.Role == StepRole.Input));
    }

    [Fact]
    public void RefusedBothTimesGoesOn()
    {
        var (divergence, note, inferred) = CairnPlayback.ConsoleReplay.Judge(Commands()[1], "console `card THE_HUNT+` was refused: Card 'THE_HUNT+' not found");
        Assert.Null(divergence);
        Assert.Contains("refused when it was recorded too", note);
        Assert.False(inferred);
    }

    [Fact]
    public void ARefusalOfACommandThatRanIsADivergence()
    {
        var (divergence, _, _) = CairnPlayback.ConsoleReplay.Judge(Commands()[3], "console `energy 3` was refused: This command only works in combat.");
        Assert.Contains("it ran when it was recorded", divergence);
    }

    [Fact]
    public void RunningACommandThatWasRefusedIsADivergence()
    {
        var (divergence, _, _) = CairnPlayback.ConsoleReplay.Judge(Commands()[0], null);
        Assert.Contains("did not run it when it was recorded (threw System.NullReferenceException)", divergence);
    }

    [Fact]
    public void WithoutAResultARefusalIsInferred()
    {
        var old = SpgnTape.Load(Path.Combine(AppContext.BaseDirectory, "Vectors", "cairn-console.spgn"))
            .Records.OfType<ConsoleCommandRecord>().First();
        Assert.Null(old.Refused);
        var (divergence, _, inferred) = CairnPlayback.ConsoleReplay.Judge(old, "console `gold 99` was refused: no run");
        Assert.Null(divergence);
        Assert.True(inferred);
        Assert.Equal((null, null, false), CairnPlayback.ConsoleReplay.Judge(old, null));
    }
}
