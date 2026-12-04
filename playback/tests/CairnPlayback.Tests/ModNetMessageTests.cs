using CairnPlayback;
using Spgn;
using Xunit;

/// <summary>A mod's own network messages (Cairn E1 keys 7 and 8), read from the spgn-spec vector cairn-mod-netmessage.</summary>
public class ModNetMessageTests
{
    private static SpgnTape Vector() => SpgnTape.Load(Path.Combine(AppContext.BaseDirectory, "Vectors", "cairn-mod-netmessage.spgn"));

    [Fact]
    public void TheModKeysAreRead()
    {
        var tape = Vector();
        Assert.True(tape.CrcValid);
        Assert.Equal(9, tape.Records.Count);
        var messages = tape.Records.OfType<NetMessageRecord>().ToDictionary(m => m.Index);
        Assert.Equal(new[] { 3, 5, 6, 7 }, messages.Keys.Order());
        Assert.Equal(("ExampleMod", true), (messages[3].Mod, messages[3].BeforeRun));
        Assert.Null(messages[5].Mod);
        Assert.Equal(("ExampleMod", false), (messages[6].Mod, messages[6].BeforeRun));
        Assert.Equal("", messages[7].Mod);
        Assert.Contains("from mod ExampleMod", messages[6].Describe());
        Assert.Contains("before the run", messages[3].Describe());
        Assert.Contains("(unknown)", messages[7].Describe());
    }

    [Fact]
    public void ATeammatesModMessageIsAnInputAndTheirOwnSeatLeavesItToTheirMod()
    {
        var tape = Vector();
        static StepRole Role(ReplayScript s, int index) => s.Steps.Single(x => x.Record.Index == index).Role;
        var host = ReplayScript.Build(tape);
        foreach (int i in new[] { 3, 5, 6, 7 }) Assert.Equal(StepRole.Input, Role(host, i));
        // Viewed from player 2, who sent them: their own mod sends its messages itself; the game message stays an input.
        var mate = ReplayScript.Build(tape, 2);
        foreach (int i in new[] { 3, 6, 7 }) Assert.Equal(StepRole.Info, Role(mate, i));
        Assert.Equal(StepRole.Input, Role(mate, 5));
    }

    [Fact]
    public void AMissingModTypeIsReportedByItsMod()
    {
        var tape = Vector();
        var decoded = TapeDecoder.DecodeMessages(tape).ToDictionary(m => m.Record.Index);
        Assert.False(decoded[6].Ok);
        Assert.Contains("ExampleMod", decoded[6].Error);
        Assert.Contains("This game build has no message type OrphanMessage", decoded[7].Error);
    }
}
