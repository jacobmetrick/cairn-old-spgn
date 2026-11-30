using Spgn;

if (args.Length == 0)
{
    Console.WriteLine("Usage: spgn-info <tape.spgn> [--idtable] [--records [--checksums]] [--summary]");
    Console.WriteLine("       spgn-info <journal.jsonl> [--records]   (Spire Codex replay journal, version 8 or 9)");
    return 1;
}
if (args[0].EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase))
{
    Spgn.Codex.CodexJournal journal;
    ReplayScript script;
    try
    {
        journal = Spgn.Codex.CodexJournal.Load(args[0]);
        script = Spgn.Codex.CodexScript.Build(journal);
    }
    catch (NotSupportedException e)
    {
        Console.Error.WriteLine(e.Message);
        return 2;
    }
    var src = script.Source;
    Console.WriteLine($"Spire Codex journal v{journal.ReplayVersion}: seed {src.Seed}  {src.GameVersion} ({src.GitCommit})  {string.Join(",", src.Characters)} A{src.Ascension} {src.GameModeName}  result {src.Result}");
    Console.WriteLine($"Lines {journal.Lines.Count}, steps {script.Steps.Count}, decisions {script.DecisionCount}: " +
        string.Join(", ", script.Steps.GroupBy(s => ((Spgn.Codex.CodexRecord)s.Record).Op).Select(g => $"{g.Key} {g.Count()}")));
    if (args.Contains("--records"))
        foreach (var s in script.Steps) Console.WriteLine($"{s.Role,-11} {s.Record.Describe()}");
    return 0;
}
var tape = SpgnTape.Load(args[0]);
var h = tape.Header;
if (args.Contains("--idtable"))
{
    Console.WriteLine(tape.Records.OfType<NetIdTableRecord>().First().Text);
    return 0;
}
Console.WriteLine($"Seed {h.Seed}  {h.GameVersion} ({h.GitCommit})  result {h.Result}  floor {h.ClaimedFloor}  crc {(tape.CrcValid ? "ok" : "BAD")}" + (h.ResumeAnchor is { } ra ? $"  resume anchor {ra}" : ""));
Console.WriteLine($"Recorder {h.RecorderName ?? "(none)"} {h.RecorderVersion}  read as {h.Producer}" + (h.Result == null && h.ResultValue is { } rv ? $"  (result value {rv} not defined for this producer)" : ""));
Console.WriteLine($"Characters {string.Join(",", h.RunParams.Characters)}  A{h.RunParams.Ascension}  mode {h.RunParams.GameMode}  modifiers [{string.Join(",", h.RunParams.Modifiers)}]");
Console.WriteLine($"Mods {string.Join(", ", h.Mods.Select(m => $"{m.Id} {m.Version}"))}  model hash {h.ModelIdHash}  sessions {h.Sessions}");
Console.WriteLine($"Records {tape.Records.Count}: " + string.Join(", ", tape.Records.GroupBy(r => r.Kind?.ToString() ?? r.KindValue.ToString()).Select(g => $"{g.Key} {g.Count()}")));
if (args.Contains("--summary"))
{
    foreach (var g in tape.Records.OfType<ActionRecord>().GroupBy(a => a.TypeName)) Console.WriteLine($"  action {g.Key}: {g.Count()}");
    foreach (var g in tape.Records.OfType<AuxRecord>().GroupBy(a => a.AuxType)) Console.WriteLine($"  aux {g.Key}: {g.Count()}");
    foreach (var g in tape.Records.OfType<ChoiceRecord>().GroupBy(a => a.ChoiceType)) Console.WriteLine($"  choice type {g.Key}: {g.Count()}");
    foreach (var g in tape.Records.OfType<NetMessageRecord>().GroupBy(m => m.TypeName)) Console.WriteLine($"  message {g.Key}: {g.Count()}");
}
bool coop = tape.PlayerIds.Count > 1;
Console.WriteLine(h.PlayerUnlocks.Count == 0
    ? $"Unlocks: merged only (locked epochs {h.LockedEpochs.Count}, unseen encounters {h.UnseenEncounters.Count}{(h.FirstRunProfile ? ", first run" : "")})"
    : "Unlocks per player (E9): " + string.Join("; ", h.PlayerUnlocks.Select(p =>
        $"p{tape.SlotOf(p.Key)} {p.Value.UnlockedEpochs.Count} epochs, {p.Value.EncountersSeen.Count} encounters, {p.Value.NumberOfRuns} runs")));
if (coop)
    for (int i = 0; i < tape.PlayerIds.Count; i++)
        Console.WriteLine($"Player p{i}: {tape.PlayerIds[i]} {h.RunParams.Characters.ElementAtOrDefault(i)}" + (tape.PlayerIds[i] == tape.LocalPlayerId ? " (local, recorded this tape)" : ""));
if (args.Contains("--records"))
{
    bool checksums = args.Contains("--checksums");
    foreach (var r in tape.Records)
        if (checksums || r is not ChecksumRecord) Console.WriteLine(coop && OwnerOf(r) is { } o ? $"{r} [p{tape.SlotOf(o)}]" : r.ToString());
}
return 0;

// The player a record belongs to, on co-op tapes: actions, choices and aux by key 3; claims, purchases and rest options
// by their spgn-recorder owner keys; a teammate's message by its sender.
static ulong? OwnerOf(TapeRecord r) => r switch
{
    ActionRecord a => a.Owner,
    ChoiceRecord c => c.Owner,
    AuxRecord x => x.Owner,
    RewardClaimRecord rc => rc.Owner,
    ShopBuyRecord sb => sb.Owner,
    RestOptionRecord ro => ro.Owner,
    NetMessageRecord m => m.Sender,
    _ => null,
};
