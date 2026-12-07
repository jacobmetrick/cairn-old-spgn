namespace Spgn;

/// <summary>
/// Cairn extension E14 (kind 15): a dev console command, written when the game runs it
/// (<c>DevConsole.ProcessCommand(Player, string, string[])</c>), before the command's own effects. In a co-op run a
/// run-changing command travels as a <c>ConsoleCmdGameAction</c>; then the action record (kind 1) is the input and
/// <see cref="GameActionId"/> names it.
/// </summary>
public sealed class ConsoleCommandRecord : TapeRecord
{
    internal ConsoleCommandRecord(int index, int offset, CborMap raw) : base(index, offset, raw)
    {
        Command = raw.String(2) ?? "";
        Args = raw.Strings(3);
        Issuer = raw.Long(4) is { } issuer ? (ulong)issuer : null;
        GameActionId = raw.Long(5);
        Networked = raw.Bool(6);
        DebugOnly = raw.Bool(7);
    }

    /// <summary>The command name as typed (the game matches it case-insensitively).</summary>
    public string Command { get; }
    /// <summary>The arguments as the command received them, blanks removed.</summary>
    public List<string> Args { get; }
    /// <summary>The issuing player's net ID; null when the game passed no player.</summary>
    public ulong? Issuer { get; }
    /// <summary>The game action ID of the <c>ConsoleCmdGameAction</c> that ran the command (co-op); null when it ran directly.</summary>
    public long? GameActionId { get; }
    /// <summary>The command's <c>IsNetworked</c>: true for the commands that change the run. Null when the game has no command of that name.</summary>
    public bool? Networked { get; }
    /// <summary>The command's <c>DebugOnly</c>: running one sets the run's own "used a debug command" flag.</summary>
    public bool? DebugOnly { get; }
    /// <summary>False when the game has no command of that name (a typo, or <c>help</c>): the command did nothing.</summary>
    public bool Known => Networked != null;
    /// <summary>True for a command that changes the run: a known, networked command.</summary>
    public bool ChangesRun => Networked == true;

    /// <summary>The line to hand back to the game's console: the name and arguments joined by spaces.</summary>
    public string Line => Args.Count == 0 ? Command : Command + " " + string.Join(" ", Args);

    public override string Describe() => $"Console `{Line}`" + (Known ? "" : " (no such command)");
}

/// <summary>
/// Cairn extension E14: the console facts of a run, from header key 132 (or preamble/session key 32, which carry
/// keys 1 and 2 only).
/// </summary>
public sealed record ConsoleUse(bool? FullConsole, bool? DebugFlag, int Commands, int RunChanging)
{
    /// <summary>True when the tape shows the console was used: a command recorded, or the game's own debug flag set.</summary>
    public bool Used => Commands > 0 || DebugFlag == true;

    /// <summary>Header key 132; null on tapes without it (another producer, or Cairn before 0.4.0).</summary>
    public static ConsoleUse? FromHeader(TapeHeader header) =>
        header.Producer == TapeProducer.Ours && header.Raw.Map(132) is { } map ? Read(map) : null;

    public static ConsoleUse Read(CborMap map) => new(map.Bool(1), map.Bool(2), map.Int(3) ?? 0, map.Int(4) ?? 0);
}
