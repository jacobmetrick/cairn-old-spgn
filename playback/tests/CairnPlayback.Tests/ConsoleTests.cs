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
