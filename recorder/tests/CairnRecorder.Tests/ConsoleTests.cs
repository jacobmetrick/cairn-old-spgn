using Spgn;
using SpgnWriter;
using Xunit;

/// <summary>
/// Dev console commands (Cairn extension E14): kind-15 records, preamble and session key 32, header key 132.
/// </summary>
public class ConsoleTests
{
    private const ulong Me = 76561190000000001;
    private const ulong Mate = 76561190000000002;
    private static readonly Dictionary<int, long> Rng = new() { { 0, 1 } };
    private static readonly Dictionary<ulong, IReadOnlyDictionary<int, long>> Players = new() { { Me, Rng } };

    private static JournalReader.Result Journal(params CMap[] records) =>
        JournalReader.Read(records.SelectMany(r => CborEncoder.Encode(r)).ToArray());

    private static CMap Preamble(bool? fullConsole = false, bool? usedDebug = false) => TapeRecords.Preamble(new PreambleInfo
    {
        Seed = "CONSOLE",
        Console = new ConsoleStateInfo { FullConsole = fullConsole, UsedDebugCommand = usedDebug },
    });

    private static (byte[] Bytes, SpgnTape Tape) Finish(JournalReader.Result journal) =>
        TapeBuilder.FromJournal(journal, _ => new FinalizeInfo { Result = TapeResult.Defeat });

    [Fact]
    public void CommandsRoundTripAndAreCountedInTheHeader()
    {
        var journal = Journal(
            Preamble(fullConsole: true),
            TapeRecords.Boundary(1, BoundaryType.RunStart, Rng, Players, 0, 0, ""),
            TapeRecords.ConsoleCommand(2, "gold", new[] { "99" }, Me, null, networked: true, debugOnly: true),
            TapeRecords.ConsoleCommand(3, "help", Array.Empty<string>(), Me, null, networked: null, debugOnly: null),
            TapeRecords.ConsoleCommand(4, "log", new[] { "Generic", "Debug" }, Me, null, networked: false, debugOnly: false));
        var (bytes, tape) = Finish(journal);

        Assert.True(SpgnTape.Parse(bytes).CrcValid);
        var commands = tape.Records.OfType<ConsoleCommandRecord>().ToList();
        Assert.Equal(3, commands.Count);
        Assert.Equal("gold 99", commands[0].Line);
        Assert.Equal(Me, commands[0].Issuer);
        Assert.True(commands[0].ChangesRun);
        Assert.Null(commands[0].GameActionId);
        Assert.False(commands[1].Known);
        Assert.Empty(commands[1].Args);
        Assert.False(commands[2].ChangesRun);

        var use = ConsoleUse.FromHeader(tape.Header)!;
        Assert.Equal(new ConsoleUse(true, true, 3, 1), use);
        Assert.True(use.Used);

        // Only the run-changing command is an input; help and log are information.
        var roles = ReplayScript.Build(tape).Steps.ToDictionary(s => s.Record.Anchor, s => s.Role);
        Assert.Equal(StepRole.Input, roles[2]);
        Assert.Equal(StepRole.Info, roles[3]);
        Assert.Equal(StepRole.Info, roles[4]);
    }

    [Fact]
    public void ACommandRunByACoopActionIsInformation()
    {
        var journal = Journal(
            Preamble(),
            TapeRecords.Action(1, 40, Mate, new byte[] { 1 }, "ConsoleCmdGameAction", gameActionId: 17),
            TapeRecords.ConsoleCommand(2, "relic", new[] { "ANCHOR" }, Mate, 17, networked: true, debugOnly: true));
        var (_, tape) = Finish(journal);
        var command = tape.Records.OfType<ConsoleCommandRecord>().Single();
        Assert.Equal(17, command.GameActionId);
        Assert.Equal(Mate, command.Issuer);
        Assert.Equal(StepRole.Info, ReplayScript.Classify(command));
    }

    [Fact]
    public void ACleanRunSaysSoAndTheDebugFlagSurvivesAResume()
    {
        var (_, clean) = Finish(Journal(Preamble(), TapeRecords.Boundary(1, BoundaryType.RunStart, Rng, Players, 0, 0, "")));
        var cleanUse = ConsoleUse.FromHeader(clean.Header)!;
        Assert.Equal(new ConsoleUse(false, false, 0, 0), cleanUse);
        Assert.False(cleanUse.Used);

        // The flag the game keeps in the run save was set in a session this tape did not record.
        var (_, resumed) = Finish(Journal(
            Preamble(),
            TapeRecords.Session(1, 1, Rng, Players, console: new ConsoleStateInfo { FullConsole = false, UsedDebugCommand = true })));
        Assert.Equal(new ConsoleUse(false, true, 0, 0), ConsoleUse.FromHeader(resumed.Header));
        Assert.True(((SessionRecord)resumed.Records[1]).Raw.Map(32)!.Bool(2));
    }

    [Fact]
    public void ATapeFromAnOlderRecorderHasNoConsoleKeys()
    {
        var journal = Journal(TapeRecords.Preamble(new PreambleInfo { Seed = "OLD" }));
        var (_, tape) = Finish(journal);
        Assert.Null(ConsoleUse.FromHeader(tape.Header));
        Assert.False(tape.Header.Raw.Raw.ContainsKey(132L));
    }

    [Fact]
    public void ResultsPairWithTheCommandBeforeThem()
    {
        const ulong seed = 12345678901234567890UL;
        var journal = Journal(
            Preamble(),
            TapeRecords.Boundary(1, BoundaryType.RunStart, Rng, Players, 0, 0, ""),
            TapeRecords.ConsoleCommand(2, "card", new[] { "THE_HUNT+" }, Me, null, networked: true, debugOnly: true),
            TapeRecords.ConsoleResult(3, false, "  Card 'THE_HUNT+' not found\n", null, null),
            TapeRecords.ConsoleCommand(4, "fight", new[] { "SLIMES_WEAK" }, Me, null, networked: true, debugOnly: true),
            // The command's own effects come before its result.
            TapeRecords.Boundary(5, BoundaryType.RoomExit, Rng, Players, 1, 1, "EventRoom"),
            TapeRecords.ConsoleResult(6, true, $"Jumped to encounter: 'SLIMES_WEAK' (rng seed {seed})", seed, null),
            TapeRecords.ConsoleCommand(7, "card", new[] { "SURVIVOR" }, Me, null, networked: true, debugOnly: true),
            TapeRecords.ConsoleResult(8, null, null, null, "System.NullReferenceException"),
            TapeRecords.ConsoleCommand(9, "help", Array.Empty<string>(), Me, null, networked: null, debugOnly: null),
            TapeRecords.ConsoleResult(10, true, new string('x', 500), null, null));
        var (bytes, tape) = Finish(journal);

        Assert.True(SpgnTape.Parse(bytes).CrcValid);
        var commands = tape.Records.OfType<ConsoleCommandRecord>().ToList();
        Assert.Equal(4, tape.Records.OfType<ConsoleResultRecord>().Count());
        Assert.All(commands, c => Assert.NotNull(c.Result));

        Assert.True(commands[0].Refused);
        Assert.False(commands[0].Succeeded);
        Assert.Equal("Card 'THE_HUNT+' not found", commands[0].Message);
        Assert.Null(commands[0].EncounterSeed);

        Assert.False(commands[1].Refused);
        Assert.Equal(seed, commands[1].EncounterSeed);
        Assert.Equal(6, commands[1].Result!.Anchor);

        Assert.True(commands[2].Refused);
        Assert.Null(commands[2].Succeeded);
        Assert.Equal("System.NullReferenceException", commands[2].Threw);

        Assert.Equal(TapeRecords.ConsoleMessageLimit, commands[3].Message!.Length);

        // A result is information, never an input; the header counts commands, not results.
        Assert.All(tape.Records.OfType<ConsoleResultRecord>(), r => Assert.Equal(StepRole.Info, ReplayScript.Classify(r)));
        Assert.Equal(new ConsoleUse(false, true, 4, 3), ConsoleUse.FromHeader(tape.Header));
    }

    [Fact]
    public void ACommandWithoutAResultSaysNothingOfItsOutcome()
    {
        var journal = Journal(
            Preamble(),
            TapeRecords.ConsoleCommand(1, "gold", new[] { "99" }, Me, null, networked: true, debugOnly: true),
            TapeRecords.ConsoleCommand(2, "fight", new[] { "SLIMES_WEAK" }, Me, null, networked: true, debugOnly: true),
            TapeRecords.ConsoleResult(3, true, null, 7, null));
        var (_, tape) = Finish(journal);
        var commands = tape.Records.OfType<ConsoleCommandRecord>().ToList();
        Assert.Null(commands[0].Result);
        Assert.Null(commands[0].Refused);
        Assert.Equal(7UL, commands[1].EncounterSeed);
        Assert.Null(commands[1].Message);
        Assert.False(((ConsoleResultRecord)tape.Records[3]).Raw.Has(3));
    }

    [Fact]
    public void AnotherProducersKind17IsUnknown()
    {
        var header = new CMap { { 1, "S" }, { 6, new object[] { "example-recorder", "1.0" } } };
        var tape = SpgnTape.Parse(TapeBuilder.Build(header, new[]
        {
            CborEncoder.Encode(TapeRecords.ConsoleResult(1, true, "ok", 5, null)),
        }));
        Assert.IsNotType<ConsoleResultRecord>(tape.Records[0]);
        Assert.Null(tape.Records[0].Kind);
    }

    [Fact]
    public void AnotherProducersKind15IsUnknown()
    {
        var header = new CMap { { 1, "S" }, { 6, new object[] { "example-recorder", "1.0" } } };
        var tape = SpgnTape.Parse(TapeBuilder.Build(header, new[]
        {
            CborEncoder.Encode(TapeRecords.ConsoleCommand(1, "gold", new[] { "5" }, Me, null, true, true)),
        }));
        Assert.IsNotType<ConsoleCommandRecord>(tape.Records[0]);
        Assert.Null(tape.Records[0].Kind);
    }
}
