using System.Collections;
using System.Reflection;
using CairnPlayback;
using Spgn;
using Spgn.Codex;
using Xunit;

/// <summary>
/// Spire Codex v10 co-op journals translated into tapes (<see cref="CodexCoopTape"/>), compared with the Cairn
/// Recorder tapes of the same runs (2026-11-30 and 2026-12-01 test runs, v0.114.0, --fastmp test lobby, so the
/// recorded net IDs are the 1 and 1000 the translation gives). The journals are copied into
/// <c>tapes/codex-coop/{host,joiner}/SEED-*.jsonl</c> and the tapes into
/// <c>tapes/codex-coop/spgn/SEED_side_{cairn,inprogress}.spgn</c>. Players are named by slot, never by net ID.
/// </summary>
[Collection("ModelIdCache")]
public class CodexCoopTapeTests
{
    public static IEnumerable<object[]> Runs => new[] { "GF3JAA623YPV", "0HMKWXD21573", "743C77T9VBXN", "UKZK8EKNGQ67" }
        .SelectMany(s => new[] { "host", "joiner" }.Select(side => new object[] { s, side }));

    internal static string? Journal(string seed, string side)
    {
        if (TestTapes.Directory.Length == 0) return null;
        string dir = Path.Combine(TestTapes.Directory, "codex-coop", side);
        return Directory.Exists(dir) ? Directory.GetFiles(dir, seed + "-*.jsonl").FirstOrDefault() : null;
    }

    internal static string? Tape(string seed, string side)
    {
        if (TestTapes.Directory.Length == 0) return null;
        return new[] { "cairn", "inprogress" }.Select(r => Path.Combine(TestTapes.Directory, "codex-coop", "spgn", $"{seed}_{side}_{r}.spgn"))
            .FirstOrDefault(File.Exists);
    }

    private static SpgnTape Translate(string seed, string side) => Recording.Load(Journal(seed, side)!).Tape!;

    /// <summary>A record as a comparable line: kind, owner slot and what it does. Null for records not compared.</summary>
    internal static string? Signature(SpgnTape tape, TapeRecord r)
    {
        string Slot(ulong? id) => id is { } v ? tape.SlotOf(v).ToString() : "-";
        return r switch
        {
            ActionRecord a => $"action {Slot(a.Owner)} {a.TypeName} #{a.GameActionId}",
            ChoiceRecord c => $"choice {Slot(c.Owner)} #{c.ChoiceId}",
            NetMessageRecord m => $"msg {Slot(m.Sender)} {m.TypeName}",
            AuxRecord { AuxType: AuxRecord.ActionResumed } x => $"resume {Slot(x.Owner)} #{x.GameActionId}",
            // A non-Blitz shop_purchase aux record is information that repeats its ShopBuy record; the journal has none.
            AuxRecord x when x.AuxType is AuxRecord.EventOption or AuxRecord.RestOption or AuxRecord.HookAction || ReplayScript.IsBlitzPurchase(x) =>
                $"aux {Slot(x.Owner)} {x.AuxType} {x.OptionIndex}",
            RewardClaimRecord rc => $"claim {Slot(rc.Owner)} {rc.Type}{(rc.Skipped ? " skipped" : "")} {rc.Model}",
            ShopBuyRecord sb => $"buy {Slot(sb.Owner)} {sb.Model ?? sb.EntryKind.ToString()} {sb.Price}",
            RestOptionRecord ro => $"rest {Slot(ro.Owner)} {ro.Option}",
            // Checksums are matched among themselves (ChecksumCheck), not against other records: compared apart.
            SessionRecord => "session",
            BoundaryRecord b =>
                $"boundary {b.Type} {b.TotalFloor} {b.Room}",
            _ => null,
        };
    }

    /// <summary>
    /// The journal does not say when a shared event vote was cast (its outcome row is written when the event resolves),
    /// and the translation puts the local player's vote before the other players' (CodexCoopTape). The game decides only
    /// once every vote is in, so the order of adjacent votes is not compared: each run of them is sorted.
    /// </summary>
    private static List<string> InTapeVoteOrder(List<string> lines)
    {
        static bool Vote(string l) => l.Contains("VotedForSharedEventOptionMessage") || l.StartsWith("aux ") && l.Contains(AuxRecord.EventOption);
        var result = new List<string>(lines.Count);
        for (int i = 0; i < lines.Count;)
        {
            int end = i;
            while (end < lines.Count && Vote(lines[end])) end++;
            if (end == i) { result.Add(lines[i++]); continue; }
            result.AddRange(lines.GetRange(i, end - i).Order(StringComparer.Ordinal));
            i = end;
        }
        return result;
    }

    [CodexCoopTheory]
    [MemberData(nameof(Runs))]
    public void TheTranslationHasTheTapesRecords(string seed, string side)
    {
        var tape = SpgnTape.Load(Tape(seed, side)!);
        var translated = Translate(seed, side);
        Assert.Equal(tape.PlayerIds, translated.PlayerIds);
        Assert.Equal(tape.LocalPlayerId, translated.LocalPlayerId);
        Assert.Equal(tape.Header.Result, translated.Header.Result);
        Assert.Equal(tape.Header.Sessions, translated.Header.Sessions);
        Assert.Equal(tape.Header.RunParams.Characters, translated.Header.RunParams.Characters);
        var expected = InTapeVoteOrder(tape.Records.Select(r => Signature(tape, r)).OfType<string>().ToList());
        var actual = InTapeVoteOrder(translated.Records.Select(r => Signature(translated, r)).OfType<string>().ToList());
        // Set CAIRN_TEST_DUMP to a folder to diff the two lists by hand.
        if (Environment.GetEnvironmentVariable("CAIRN_TEST_DUMP") is { Length: > 0 } dump)
        {
            File.WriteAllLines(Path.Combine(dump, $"{seed}_{side}_tape.txt"), expected);
            File.WriteAllLines(Path.Combine(dump, $"{seed}_{side}_journal.txt"), actual);
        }
        Assert.Equal(expected, actual);
        Assert.Equal(tape.Records.OfType<ChecksumRecord>().Select(c => (c.ChecksumId, c.Value, c.Context)),
            translated.Records.OfType<ChecksumRecord>().Select(c => (c.ChecksumId, c.Value, c.Context)));
        Assert.Equal(tape.Header.PlayerUnlocks.Keys.Order(), translated.Header.PlayerUnlocks.Keys.Order());
    }

    /// <summary>The scripts give every compared record the same role, from each player's seat.</summary>
    [CodexCoopTheory]
    [MemberData(nameof(Runs))]
    public void EverySeatReplaysTheSameSteps(string seed, string side)
    {
        var tape = SpgnTape.Load(Tape(seed, side)!);
        var translated = Translate(seed, side);
        foreach (ulong view in tape.PlayerIds)
        {
            List<string> Steps(SpgnTape t) => ReplayScript.Build(t, view).Steps
                .Select(s => Signature(t, s.Record) is { } sig ? $"{sig} {s.Role}" : null).OfType<string>().ToList();
            var expected = InTapeVoteOrder(Steps(tape));
            var actual = InTapeVoteOrder(Steps(translated));
            Assert.Equal(expected, actual);
        }
    }

    /// <summary>Every action, choice and message builds from the journal's JSON into what the tape's payload decodes to.</summary>
    [CodexCoopTheory]
    [MemberData(nameof(Runs))]
    public void JournalPayloadsBuildTheTapesObjects(string seed, string side)
    {
        var tape = SpgnTape.Load(Tape(seed, side)!);
        var translated = Translate(seed, side);
        var (actions, choices) = TapeDecoder.DecodeAll(tape);
        var (jActions, jChoices) = TapeDecoder.DecodeAll(translated);
        Assert.All(jActions, a => Assert.True(a.Ok, $"#{a.Record.Index} {a.Record.TypeName}: {a.Error}"));
        Assert.All(jChoices, c => Assert.True(c.Ok, $"#{c.Record.Index}: {c.Error}"));
        Assert.Equal(actions.Select(a => Dump(a.Action)), jActions.Select(a => Dump(a.Action)));
        Assert.Equal(choices.Select(c => Dump(c.Result)), jChoices.Select(c => Dump(c.Result)));

        // The host decides shared events (SharedEventOptionChosenMessage on a joiner's journal): never delivered.
        // The tapes come from a newer game: an older build (v0.111) lacks some message types (MerchantEntryPurchasedMessage),
        // and those are left out on both sides.
        var messages = TapeDecoder.DecodeMessages(tape).Where(m => TapeDecoder.MessageType(m.Record) != null).ToList();
        var jMessages = TapeDecoder.DecodeMessages(translated).Where(m => TapeDecoder.MessageType(m.Record) != null).ToList();
        Assert.All(jMessages, m => Assert.True(m.Ok, $"#{m.Record.Index} {m.Record.TypeName}: {m.Error}"));
        Assert.Equal(messages.Select(m => Dump(m.Message)), jMessages.Select(m => Dump(m.Message)));
    }

    /// <summary>A net object's public fields and properties as text, recursively.</summary>
    private static string Dump(object? value, int depth = 0)
    {
        if (value == null) return "null";
        var type = value.GetType();
        if (type.IsPrimitive || type.IsEnum || value is string || value is decimal) return value.ToString()!;
        if (depth > 6) return type.Name;
        if (value is MegaCrit.Sts2.Core.Models.AbstractModel model) return model.Id.ToString();
        if (value is MegaCrit.Sts2.Core.Models.ModelId id) return id.ToString();
        if (value is IEnumerable list) return "[" + string.Join(",", list.Cast<object?>().Select(v => Dump(v, depth + 1))) + "]";
        var parts = type.GetFields(BindingFlags.Public | BindingFlags.Instance).Select(f => $"{f.Name}={Dump(f.GetValue(value), depth + 1)}")
            .Concat(type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.GetIndexParameters().Length == 0 && p.GetSetMethod(nonPublic: true) != null)
                .Select(p => $"{p.Name}={Dump(p.GetValue(value), depth + 1)}"));
        return $"{type.Name}{{{string.Join(" ", parts)}}}";
    }

    [CodexCoopTheory]
    [MemberData(nameof(Runs))]
    public void JournalWithoutTheActionStreamIsRefused(string seed, string side)
    {
        // Every co-op journal here has the stream; the refusal is checked on one cut down to its rows without it.
        var lines = File.ReadAllLines(Journal(seed, side)!).Where(l => !l.Contains("\"t\":\"action\"")).ToArray();
        string path = Path.Combine(Path.GetTempPath(), $"cairn-test-{Guid.NewGuid():N}.jsonl");
        File.WriteAllLines(path, lines);
        try
        {
            var ex = Assert.Throws<NotSupportedException>(() => Recording.Load(path));
            Assert.Contains("action stream", ex.Message);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void LocationsReadEveryPart()
    {
        var full = JournalDecoder.Location("1:3,0:2");
        Assert.Equal(1, full.mapLocation.actIndex);
        Assert.Equal(3, full.mapLocation.coord!.Value.col);
        Assert.Equal(0, full.mapLocation.coord!.Value.row);
        Assert.Equal(2, full.roomId);
        var none = JournalDecoder.Location("1::");
        Assert.Null(none.mapLocation.coord);
        Assert.Null(none.roomId);
    }

    [Fact]
    public void PlayerIdsAreSlotKeys()
    {
        Assert.Equal("target_player_slot", JournalDecoder.KeyOf("targetPlayerId", typeof(ulong?)));
        Assert.Equal("mutable_card_owner_slot", JournalDecoder.KeyOf("mutableCardOwner", typeof(ulong?)));
        Assert.Equal("player_slot", JournalDecoder.KeyOf("playerId", typeof(ulong?)));
        Assert.Equal("combat_card_index", JournalDecoder.KeyOf("CombatCardIndex", typeof(uint)));
        Assert.Equal("enqueued_in_combat", JournalDecoder.KeyOf("enqueuedInCombat", typeof(bool)));
    }
}

/// <summary>A theory skipped unless the co-op journals and tapes are in <c>tapes/codex-coop/</c>.</summary>
public sealed class CodexCoopTheoryAttribute : TheoryAttribute
{
    public CodexCoopTheoryAttribute()
    {
        bool missing = CodexCoopTapeTests.Runs.Any(r => CodexCoopTapeTests.Journal((string)r[0], (string)r[1]) == null
            || CodexCoopTapeTests.Tape((string)r[0], (string)r[1]) == null);
        if (missing) Skip = "Copy the co-op Spire Codex journals and Cairn tapes into tapes/codex-coop/ to run this test.";
    }
}
