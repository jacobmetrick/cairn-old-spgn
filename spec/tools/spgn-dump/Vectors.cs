// SPDX-License-Identifier: MIT
using System.Text;

namespace SpgnDump;

/// <summary>
/// Golden test vectors. Every value is synthetic: seeds, net IDs (1, 2), times and payload bytes are placeholders.
/// Action, choice and kind-13 payloads are opaque byte strings here, not real game serializations.
/// </summary>
public static class Vectors
{
    const long T0 = 1_800_000_000; // placeholder Unix time
    const long P1 = 1, P2 = 2;     // placeholder player net IDs

    static readonly string[] DeckLines =
    {
        "CARD.STRIKE_IRONCLAD:0:-:0", "CARD.STRIKE_IRONCLAD:0:-:0", "CARD.DEFEND_IRONCLAD:0:-:0", "CARD.BASH:1:-:0",
    };

    public static uint DeckCrc(IEnumerable<string> lines)
    {
        var sorted = lines.ToList();
        sorted.Sort(string.CompareOrdinal);
        return Crc32C.Compute(Encoding.UTF8.GetBytes(string.Join("\n", sorted)));
    }

    public static void WriteAll(string dir)
    {
        if (Crc32C.Compute("123456789"u8) != 0xE3069283) throw new Exception("CRC-32C self-test failed");
        Directory.CreateDirectory(dir);
        Write(dir, "core-minimal", CoreMinimal());
        Write(dir, "cairn-coop-inprogress", CairnCoopInProgress());
        Write(dir, "unknown-extensions", UnknownExtensions());
        Write(dir, "cairn-custom-branch", CairnCustomBranch());
        Write(dir, "cairn-timing", CairnTiming());
        Write(dir, "cairn-console", CairnConsole());
        Write(dir, "cairn-console-result", CairnConsoleResult());
        Write(dir, "cairn-mod-netmessage", CairnModNetMessage());
        Write(dir, "cairn-attention", CairnAttention());
        Write(dir, "cairn-linux-build", CairnLinuxBuild());
        var bad = CoreMinimal();
        bad[^1] ^= 0xFF;
        Write(dir, "bad-crc", bad);
        Console.WriteLine($"deck CRC of the vector deck: {DeckCrc(DeckLines)} (0x{DeckCrc(DeckLines):x8})");
    }

    static void Write(string dir, string name, byte[] bytes)
    {
        File.WriteAllBytes(Path.Combine(dir, name + ".spgn"), bytes);
        var tape = Tape.Parse(bytes);
        File.WriteAllText(Path.Combine(dir, name + ".json"), tape.ToJson(0));
        Console.WriteLine($"{name}.spgn: {bytes.Length} bytes, {tape.Records.Count} records, crc_valid={tape.CrcValid}");
    }

    // ---------------------------------------------------------------- record builders

    static CMap Rec(int kind, long anchor) => new() { { 0, kind }, { 1, anchor } };

    static CMap RunParams(int players, bool? custom)
    {
        var m = new CMap
        {
            { 1, players == 1 ? new[] { "CHARACTER.IRONCLAD" } : new[] { "CHARACTER.IRONCLAD", "CHARACTER.SILENT" } },
            { 2, 0 }, { 3, 1 }, { 4, Array.Empty<string>() }, { 5, false }, { 6, players },
        };
        if (custom is { } c) m.Add(7, c);
        return m;
    }

    static CMap Preamble(string recorder, string version, int players, bool? custom) => new()
    {
        { 0, 0 }, { 1, "TESTSEED0001" }, { 2, "v0.114.0" }, { 3, "0000abcd" },
        { 4, new[] { new[] { recorder, version } } }, { 5, RunParams(players, custom) },
        { 6, new[] { recorder, version } }, { 7, 305419896u }, { 8, T0 }, { 9, false }, { 10, players > 1 }, { 11, false },
    };

    const string NetIdText =
        "# game_version=v0.114.0 hash=0x12345678 entry_id_bits=10 category_id_bits=4 epoch_id_bits=6\n" +
        "CATEGORIES\n0 : CARD\n1 : RELIC\nENTRIES\n0 : BASH\n1 : DEFEND_IRONCLAD\n2 : STRIKE_IRONCLAD\nEPOCHS\n";

    static CMap Rng(params long[] counters)
    {
        var m = new CMap();
        for (int i = 0; i < counters.Length; i++) m.Add(i, counters[i]);
        return m;
    }

    static CMap PlayerRng(params long[] ids)
    {
        var m = new CMap();
        foreach (var id in ids) m.Add(id, Rng(0, 0));
        return m;
    }

    static CMap State(int hp, int gold, bool relics = false)
    {
        var m = new CMap { { 1, hp }, { 2, 80 }, { 3, gold }, { 4, DeckCrc(DeckLines) }, { 5, Array.Empty<string>() }, { 6, 1 } };
        if (relics) m.Add(7, new[] { "RELIC.BURNING_BLOOD" });
        return m;
    }

    static CMap Boundary(long anchor, int type, bool rng, int floor, string room, long[] players,
        CMap? state = null, string? data = null, string? eventId = null, string[]? rest = null, CMap? perPlayer = null)
    {
        var m = Rec(3, anchor);
        m.Add(2, type);
        if (rng) { m.Add(3, Rng(4, 2, 0)); m.Add(4, PlayerRng(players)); }
        m.Add(5, floor); m.Add(6, 0); m.Add(7, room);
        if (data != null) m.Add(8, data);
        if (state != null) m.Add(9, state);
        if (eventId != null) m.Add(10, eventId);
        if (rest != null) m.Add(11, rest);
        if (perPlayer != null) m.Add(12, perPlayer);
        return m;
    }

    static byte[] Container(CMap header, IEnumerable<CMap> records)
    {
        var recs = records.Select(r => CborWriter.Encode(r)).ToList();
        byte[] hdr = CborWriter.Encode(header);
        var body = new CborWriter();
        body.WriteArrayHead(recs.Count);
        foreach (var r in recs) body.WriteRaw(r);
        byte[] b = body.ToArray();
        using var ms = new MemoryStream();
        ms.Write("SPGN"u8); ms.WriteByte(0); ms.WriteByte(2);
        ms.Write(BitConverter.GetBytes((uint)hdr.Length)); ms.Write(hdr);
        ms.WriteByte((byte)'V');
        ms.Write(BitConverter.GetBytes((uint)b.Length)); ms.Write(b);
        ms.Write(BitConverter.GetBytes(Crc32C.Compute(ms.ToArray())));
        return ms.ToArray();
    }

    static CMap Header(string recorder, string version, int players, int result, int floor, int sessions, CMap? integrityExtra = null, bool? custom = null)
    {
        var integrity = new CMap { { 1, sessions }, { 2, 0 }, { 3, 0 }, { 4, players > 1 }, { 5, 0 }, { 6, false }, { 7, false } };
        if (integrityExtra != null) foreach (var kv in integrityExtra) integrity.Add(kv);
        return new CMap
        {
            { 1, "TESTSEED0001" }, { 2, "v0.114.0" }, { 3, new[] { new[] { recorder, version } } }, { 4, 0 },
            { 5, RunParams(players, custom) }, { 6, new[] { recorder, version } },
            { 7, new CMap { { 1, result }, { 2, floor }, { 3, 0 }, { 4, 0 } } }, { 9, integrity },
            { 100, 305419896u }, { 101, "0000abcd" }, { 102, 0 }, { 103, "net:v0.114.0" },
        };
    }

    // ---------------------------------------------------------------- vectors

    /// <summary>Core format only, single player: one combat room, a save and quit, then an abandon.</summary>
    static byte[] CoreMinimal()
    {
        long[] p = { P1 };
        var recs = new List<CMap>
        {
            Preamble("spgn-spec-vectors", "1", 1, null),
            new() { { 0, 11 }, { 1, 1 }, { 2, NetIdText } },
            Boundary(2, 0, true, 0, "", p, State(80, 99)),
            Boundary(3, 1, true, 1, "CombatRoom", p, State(80, 99)),
            Boundary(4, 4, true, 1, "CombatRoom", p, State(80, 99), data: "ENCOUNTER.TEST_WEAK"),
            Boundary(5, 6, false, 1, "CombatRoom", p),
            new() { { 0, 1 }, { 1, 6 }, { 2, 5 }, { 3, P1 }, { 4, new byte[] { 0x01, 0x02, 0x03 } }, { 5, "NetPlayCardAction" } },
            new() { { 0, 7 }, { 1, 6 }, { 2, 1u }, { 3, 3735928559u }, { 4, "after action" } },
            Boundary(7, 5, true, 1, "CombatRoom", p, State(74, 99)),
            new() { { 0, 2 }, { 1, 8 }, { 2, 1u }, { 3, P1 }, { 4, new byte[] { 0x05 } }, { 5, 0 } },
            new() { { 0, 8 }, { 1, 9 }, { 2, 5 }, { 3, 1 }, { 4, "CARD.ANGER" }, { 5, false } },
            new() { { 0, 8 }, { 1, 10 }, { 2, 1 }, { 3, 2 }, { 7, 12 } },
            Boundary(11, 2, false, 1, "CombatRoom", p, State(74, 111)),
            Boundary(12, 1, true, 2, "EventRoom", p, State(74, 111), eventId: "EVENT.TEST"),
            new() { { 0, 5 }, { 1, 13 }, { 2, "event_option" }, { 3, P1 }, { 4, "EVENT.TEST" }, { 6, "INITIAL" }, { 5, 0 } },
            // Save and quit, resume: anchors restart at 1; the room-entry boundaries after it are reload echoes.
            new() { { 0, 4 }, { 1, 1 }, { 2, T0 + 600 }, { 3, Rng(4, 2, 0) }, { 4, PlayerRng(P1) } },
            Boundary(2, 0, true, 2, "EventRoom", p, State(74, 111)),
            Boundary(3, 1, true, 2, "EventRoom", p, State(74, 111), eventId: "EVENT.TEST"),
            Boundary(4, 7, true, 2, "EventRoom", p, State(74, 111, relics: true)),
        };
        return Container(Header("spgn-spec-vectors", "1", 1, 2, 2, 2), recs);
    }

    /// <summary>Cairn extensions: two players, a teammate message and claims with owners, an in-progress header.</summary>
    static byte[] CairnCoopInProgress()
    {
        long[] p = { P1, P2 };
        CMap Both(int hp1, int g1, int hp2, int g2) => new() { { P1, State(hp1, g1) }, { P2, State(hp2, g2) } };
        var recs = new List<CMap>
        {
            Preamble("cairn-recorder", "0.1.0", 2, false),
            new() { { 0, 11 }, { 1, 1 }, { 2, NetIdText } },
            Boundary(2, 0, true, 0, "", p, State(80, 99), perPlayer: Both(80, 99, 70, 99)),
            Boundary(3, 1, true, 1, "CombatRoom", p, State(80, 99), perPlayer: Both(80, 99, 70, 99)),
            Boundary(4, 4, true, 1, "CombatRoom", p, State(80, 99), data: "ENCOUNTER.TEST_WEAK", perPlayer: Both(80, 99, 70, 99)),
            new() { { 0, 1 }, { 1, 5 }, { 2, 5 }, { 3, P2 }, { 4, new byte[] { 0x0A, 0x0B } }, { 5, "NetPlayCardAction" }, { 6, 7u } },
            new() { { 0, 5 }, { 1, 6 }, { 2, "action_resumed" }, { 3, P2 }, { 8, 7u } },
            Boundary(7, 5, true, 1, "CombatRoom", p, State(80, 99), perPlayer: Both(80, 99, 65, 99)),
            new() { { 0, 8 }, { 1, 8 }, { 2, 1 }, { 3, 2 }, { 7, 12 }, { 9, P1 } },
            // The teammate's pick arrives as their own network message first, then the claim it causes.
            new() { { 0, 13 }, { 1, 9 }, { 2, P2 }, { 3, "RewardSelectedMessage" }, { 4, new byte[] { 0x21, 0x00 } }, { 5, 40 } },
            new() { { 0, 8 }, { 1, 10 }, { 2, 1 }, { 3, 2 }, { 7, 11 }, { 9, P2 } },
            new() { { 0, 8 }, { 1, 11 }, { 2, 8 }, { 3, 7 }, { 8, new[] { 3 } }, { 9, P2 } },
            Boundary(12, 2, false, 1, "CombatRoom", p, State(80, 111), perPlayer: Both(80, 111, 65, 110)),
            Boundary(13, 1, true, 2, "MerchantRoom", p, State(80, 111), perPlayer: Both(80, 111, 65, 110)),
            new() { { 0, 9 }, { 1, 14 }, { 2, 3 }, { 3, 0 }, { 4, "POTION.TEST" }, { 5, 50 }, { 8, P2 } },
            new() { { 0, 5 }, { 1, 15 }, { 2, "shop_purchase" }, { 3, P2 }, { 4, "POTION.TEST" }, { 6, "potion" }, { 7, 50 } },
        };
        // In progress: resume point = the floor-2 room entry (anchor 13); records after it are context only.
        var header = Header("cairn-recorder", "0.1.0", 2, 3, 2, 1, new CMap { { 8, 13L } }, custom: false);
        return Container(header, recs);
    }

    /// <summary>
    /// A tape from an unknown producer that uses numbers nobody has defined for it. A conforming reader keeps the
    /// core records, skips kind 200 and kind 13 (kind 13 is Cairn's only when header key 6 names Cairn), ignores
    /// boundary key 40, header key 250 and integrity key 8, and treats result 3 as an unknown result.
    /// </summary>
    static byte[] UnknownExtensions()
    {
        long[] p = { P1 };
        var withUnknownKey = Boundary(3, 1, true, 1, "CombatRoom", p, State(80, 99));
        withUnknownKey.Add(40, new CMap { { 1, "future" }, { 2, new byte[] { 0xFF } } });
        var recs = new List<CMap>
        {
            Preamble("example-recorder", "9.9.9", 1, null),
            new() { { 0, 11 }, { 1, 1 }, { 2, NetIdText } },
            Boundary(2, 0, true, 0, "", p, State(80, 99)),
            withUnknownKey,
            new() { { 0, 200 }, { 1, 4 }, { 2, new CMap { { 1, new[] { 1, 2, 3 } } } }, { 3, "unknown kind: skip me" } },
            new() { { 0, 13 }, { 1, 5 }, { 2, "not a Cairn net message" } },
            Boundary(6, 7, true, 1, "CombatRoom", p, State(80, 99, relics: true)),
        };
        var header = Header("example-recorder", "9.9.9", 1, 3, 1, 1, new CMap { { 8, 3L } });
        header.Add(250, "unknown header key");
        return Container(header, recs);
    }

    static void Set(CMap m, long key, object? value)
    {
        int i = m.FindIndex(kv => kv.Key == key);
        if (i >= 0) m[i] = new KeyValuePair<long, object?>(key, value); else m.Add(key, value);
    }

    /// <summary>
    /// Cairn 0.2.0 (E9-E11), single player: a custom run with two modifiers, the second with saved settings (run params
    /// key 8), the player's own unlocks, and a branch: records 0-8 copied from a replayed tape, then the player's own.
    /// </summary>
    static byte[] CairnCustomBranch()
    {
        long[] p = { P1 };
        var runParams = RunParams(1, true);
        Set(runParams, 4, new[] { "MODIFIER.SEALED_DECK", "MODIFIER.CHARACTER_CARDS" });
        Set(runParams, 8, new object?[] { null, new CMap { { 5, new TMap { { "CharacterModel", "CHARACTER.REGENT" } } } } });
        var unlocks = new CMap { { P1, new CMap { { 1, new[] { "IRONCLAD1_EPOCH" } }, { 2, new[] { "ENCOUNTER.TEST_WEAK" } }, { 3, 12 } } } };
        var branch = new CMap { { 1, "TESTSEED0001_20270115T120000Z_inprogress.spgn" }, { 2, 0x1234ABCDu }, { 3, 8 }, { 4, 8 }, { 5, "the player took over" }, { 6, T0 + 900 } };
        var preamble = Preamble("cairn-recorder", "0.2.0", 1, true);
        Set(preamble, 5, runParams);
        preamble.Add(20, unlocks);
        preamble.Add(21, branch);
        var recs = new List<CMap>
        {
            // Copied from the replayed tape (records 0-8), the preamble with key 21 added.
            preamble,
            new() { { 0, 11 }, { 1, 1 }, { 2, NetIdText } },
            Boundary(2, 0, true, 0, "", p, State(80, 99)),
            Boundary(3, 1, true, 1, "CombatRoom", p, State(80, 99)),
            Boundary(4, 4, true, 1, "CombatRoom", p, State(80, 99), data: "ENCOUNTER.TEST_WEAK"),
            new() { { 0, 1 }, { 1, 5 }, { 2, 5 }, { 3, P1 }, { 4, new byte[] { 0x0A, 0x0B } }, { 5, "NetPlayCardAction" }, { 6, 7u } },
            Boundary(6, 5, true, 1, "CombatRoom", p, State(74, 99)),
            new() { { 0, 8 }, { 1, 7 }, { 2, 1 }, { 3, 2 }, { 7, 12 }, { 9, P1 } },
            Boundary(8, 2, false, 1, "CombatRoom", p, State(74, 111)),
            // The player's own play: no boundary or session record at the hand-off; anchors go on.
            Boundary(9, 1, true, 2, "EventRoom", p, State(74, 111), eventId: "EVENT.TEST"),
            new() { { 0, 5 }, { 1, 10 }, { 2, "event_option" }, { 3, P1 }, { 4, "EVENT.TEST" }, { 6, "INITIAL" }, { 5, 0 } },
            Boundary(11, 7, true, 2, "EventRoom", p, State(74, 111, relics: true)),
        };
        var header = Header("cairn-recorder", "0.2.0", 1, 2, 2, 1, custom: true);
        Set(header, 5, runParams);
        header.Add(120, unlocks);
        header.Add(121, branch);
        return Container(header, recs);
    }
    /// <summary>
    /// Cairn 0.3.0 decision timing (E12), single player: a timed first segment (a card play after 4.2 s of thought, a
    /// second play queued while the first resolved, an end of turn after a pause and an unfocused window), a save and
    /// quit, and a resume an hour later that starts a second segment with a new game speed.
    /// </summary>
    static byte[] CairnTiming()
    {
        long[] p = { P1 };
        const long T0Ms = T0 * 1000;
        static CMap Timed(CMap m, params (long Key, object Value)[] keys)
        {
            foreach (var (k, v) in keys) m.Add(k, v);
            return m;
        }
        CMap Speed(string mode) => new() { { 1, mode }, { 2, 1000 } };
        CMap Play(long anchor, uint id) =>
            new() { { 0, 1 }, { 1, anchor }, { 2, 5 }, { 3, P1 }, { 4, new byte[] { 0x01, (byte)id } }, { 5, "NetPlayCardAction" }, { 6, id } };
        var recs = new List<CMap>
        {
            Timed(Preamble("cairn-recorder", "0.3.0", 1, false), (23, 0), (24, T0Ms), (28, Speed("Normal"))),
            Timed(new() { { 0, 11 }, { 1, 1 }, { 2, NetIdText } }, (23, 2)),
            Timed(Boundary(2, 0, true, 0, "", p, State(80, 99)), (23, 15)),
            Timed(Boundary(3, 1, true, 1, "CombatRoom", p, State(80, 99)), (23, 1800)),
            Timed(Boundary(4, 4, true, 1, "CombatRoom", p, State(80, 99), data: "ENCOUNTER.TEST_WEAK"), (23, 40)),
            Timed(Boundary(5, 6, false, 1, "CombatRoom", p), (23, 900)),
            // Played 4.2 s after the game was ready (the turn's draw had finished 100 ms after the turn start).
            Timed(Play(6, 7), (22, 4200), (23, 4300)),
            Timed(new() { { 0, 7 }, { 1, 6 }, { 2, 1u }, { 3, 3735928559u }, { 4, "after action" } }, (23, 650)),
            // Clicked 350 ms after the first play, while it still resolved; it started 720 ms later.
            Timed(Play(7, 8), (22, 350), (23, 420), (27, 720)),
            Timed(new() { { 0, 7 }, { 1, 7 }, { 2, 2u }, { 3, 4022250974u }, { 4, "after action" } }, (23, 600)),
            // End of turn: 38.1 s later, of which 30 s paused and 5 s with the window unfocused; 2.5 s of thought.
            Timed(new() { { 0, 1 }, { 1, 8 }, { 2, 9 }, { 3, P1 }, { 4, new byte[] { 0x02 } }, { 5, "NetEndPlayerTurnAction" }, { 6, 9u } },
                (22, 2500), (23, 38100), (25, 30000), (26, 5000)),
            // Save and quit; resumed an hour later with fast mode on: a new clock segment.
            Timed(new() { { 0, 4 }, { 1, 1 }, { 2, T0 + 3600 }, { 3, Rng(4, 2, 0) }, { 4, PlayerRng(P1) } },
                (23, 0), (24, T0Ms + 3_600_000), (28, Speed("Fast"))),
            Timed(Boundary(2, 0, true, 1, "CombatRoom", p, State(80, 99)), (23, 30)),
            Timed(Boundary(3, 1, true, 1, "CombatRoom", p, State(80, 99)), (23, 5)),
            Timed(Boundary(4, 7, true, 1, "CombatRoom", p, State(80, 99, relics: true)), (23, 12000)),
        };
        return Container(Header("cairn-recorder", "0.3.0", 1, 2, 1, 2, custom: false), recs);
    }

    /// <summary>
    /// Dev console commands (E14), single player: the full-console setting and the run's debug flag in preamble key
    /// 32; a run-changing command (gold, the only input among them), a command that only touches the profile (unlock),
    /// a harmless one (log) and a typo; the gold shows at the room exit; header key 132 sums it up.
    /// </summary>
    static byte[] CairnConsole()
    {
        long[] p = { P1 };
        CMap Console(long anchor, string cmd, string[] args, bool? networked, bool? debugOnly)
        {
            var m = Rec(15, anchor);
            m.Add(2, cmd);
            if (args.Length > 0) m.Add(3, args);
            m.Add(4, P1);
            if (networked is { } n) m.Add(6, n);
            if (debugOnly is { } d) m.Add(7, d);
            return m;
        }
        var preamble = Preamble("cairn-recorder", "0.4.0", 1, false);
        preamble.Add(32, new CMap { { 1, false }, { 2, false } });
        var recs = new List<CMap>
        {
            preamble,
            new() { { 0, 11 }, { 1, 1 }, { 2, NetIdText } },
            Boundary(2, 0, true, 0, "", p, State(80, 99)),
            Boundary(3, 1, true, 1, "EventRoom", p, State(80, 99)),
            Console(4, "gold", new[] { "99" }, true, true),
            Console(5, "unlock", new[] { "all" }, false, true),
            Console(6, "log", new[] { "Generic", "Debug" }, false, false),
            Console(7, "gld", new[] { "5" }, null, null),
            Boundary(8, 2, false, 1, "EventRoom", p, State(80, 198)),
        };
        var header = Header("cairn-recorder", "0.4.0", 1, 2, 1, 1, custom: false);
        header.Add(132, new CMap { { 1, false }, { 2, true }, { 3, 4 }, { 4, 1 } });
        return Container(header, recs);
    }


    /// <summary>
    /// Console command results (E14 part B), single player: after each kind-15 record a kind-17 record with the game's answer.
    /// A command that threw, one the game refused, a seedless <c>fight</c> whose seed (above 2^63) is recorded, with
    /// the room exit between the command and its result, and a command run in the fight.
    /// </summary>
    static byte[] CairnConsoleResult()
    {
        long[] p = { P1 };
        CMap Command(long anchor, string cmd, string[] args)
        {
            var m = Rec(15, anchor);
            m.Add(2, cmd);
            if (args.Length > 0) m.Add(3, args);
            m.Add(4, P1);
            m.Add(6, true);
            m.Add(7, true);
            return m;
        }
        CMap Result(long anchor, bool? success, string? message, ulong? seed = null, string? threw = null)
        {
            var m = Rec(17, anchor);
            if (success is { } s) m.Add(2, s);
            if (message != null) m.Add(3, message);
            if (seed is { } n) m.Add(4, n);
            if (threw != null) m.Add(5, threw);
            return m;
        }
        const ulong seed = 12345678901234567890UL;
        var preamble = Preamble("cairn-recorder", "0.5.9", 1, false);
        preamble.Add(32, new CMap { { 1, false }, { 2, false } });
        var recs = new List<CMap>
        {
            preamble,
            new() { { 0, 11 }, { 1, 1 }, { 2, NetIdText } },
            Boundary(2, 0, true, 0, "", p, State(80, 99)),
            Boundary(3, 1, true, 1, "EventRoom", p, State(80, 99)),
            Command(4, "card", new[] { "SURVIVOR" }),
            Result(5, null, null, threw: "System.NullReferenceException"),
            Command(6, "card", new[] { "THE_HUNT+" }),
            Result(7, false, "Card 'THE_HUNT+' not found"),
            Command(8, "fight", new[] { "SLIMES_WEAK" }),
            Boundary(9, 2, false, 1, "EventRoom", p, State(80, 99)),
            Result(10, true, $"Jumped to encounter: 'SLIMES_WEAK' (rng seed {seed})", seed),
            Boundary(11, 1, true, 2, "CombatRoom", p, State(80, 99), data: "ENCOUNTER.SLIMES_WEAK"),
            Command(12, "energy", new[] { "3" }),
            Result(13, true, "Added '3' energy."),
        };
        var header = Header("cairn-recorder", "0.5.9", 1, 2, 2, 1, custom: false);
        header.Add(132, new CMap { { 1, false }, { 2, true }, { 3, 4 }, { 4, 4 } });
        return Container(header, recs);
    }
    /// <summary>
    /// A mod's own network messages (E1 keys 7 and 8), two players, recorded on player 1's machine: one the game
    /// handled before the run started (key 8), a game message (no key 7), one from a loaded mod and one whose type no
    /// loaded mod owned (key 7 = ""). Header and preamble key 4 list the mod.
    /// </summary>
    static byte[] CairnModNetMessage()
    {
        long[] p = { P1, P2 };
        CMap Both(int g) => new() { { P1, State(80, g) }, { P2, State(70, g) } };
        CMap Message(long anchor, string type, byte[] payload, int id, string? mod = null, bool beforeRun = false)
        {
            var m = Rec(13, anchor);
            m.Add(2, P2); m.Add(3, type); m.Add(4, payload); m.Add(5, id);
            if (mod != null) m.Add(7, mod);
            if (beforeRun) m.Add(8, true);
            return m;
        }
        var mods = new[] { new[] { "cairn-recorder", "0.4.2" }, new[] { "ExampleMod", "1.0.0" } };
        var preamble = Preamble("cairn-recorder", "0.4.2", 2, false);
        preamble[preamble.FindIndex(kv => kv.Key == 4)] = new(4, mods);
        var recs = new List<CMap>
        {
            preamble,
            new() { { 0, 11 }, { 1, 1 }, { 2, NetIdText } },
            Boundary(2, 0, true, 0, "", p, State(80, 99), perPlayer: Both(99)),
            Message(3, "ExampleConfigMessage", new byte[] { 0x02, 0x00, 0x01 }, 120, "ExampleMod", beforeRun: true),
            Boundary(4, 1, true, 1, "EventRoom", p, State(80, 99), perPlayer: Both(99)),
            Message(5, "OptionIndexChosenMessage", new byte[] { 0x21, 0x00 }, 60),
            Message(6, "ExampleConfigMessage", new byte[] { 0x02, 0x00, 0x02 }, 120, "ExampleMod"),
            Message(7, "OrphanMessage", new byte[] { 0x07 }, 121, ""),
            Boundary(8, 2, false, 1, "EventRoom", p, State(80, 99), perPlayer: Both(99)),
        };
        var header = Header("cairn-recorder", "0.4.2", 2, 2, 1, 1, custom: false);
        header[header.FindIndex(kv => kv.Key == 3)] = new(3, mods);
        return Container(header, recs);
    }

    /// <summary>
    /// Attention and offers (E17), two players, recorded on player 1's machine: entries on the next record (key 33),
    /// offers (key 34) with models from the net-ID table, an entry name as text and an upgraded card.
    /// </summary>
    static byte[] CairnAttention()
    {
        long[] p = { P1, P2 };
        static object?[] A(params object?[] items) => items;
        var play = new CMap { { 0, 1 }, { 1, 6 }, { 2, 5 }, { 3, P1 }, { 4, new byte[] { 0x01, 0x07 } }, { 5, "NetPlayCardAction" }, { 6, 7u } };
        // The discard pile open 2 s, a hover of BASH for 500 ms, then player 2's thumbs up.
        play.Add(33, A(A(1, 3000, 2000, null, 6, 3), A(2, 800, 500, null, 1, 0), A(3, 200, 1, 7, 120, -450)));
        var end = Boundary(7, 5, true, 1, "CombatRoom", p, State(80, 99));
        end.Add(33, new object?[] { A(4, 400, 1) });
        // The rewards screen (17 gold, a card reward), then the card reward's cards.
        end.Add(34, A(A(5, A(2, 17), A(1)), A(1, 2, A(0, 1), "MOD_CARD")));
        var choice = new CMap { { 0, 2 }, { 1, 8 }, { 2, 1u }, { 3, P1 }, { 4, new byte[] { 0x00 } }, { 5, 1 } };
        // Player 2 looked at their deck for 5.2 s, still open when the pick was made.
        choice.Add(33, new object?[] { A(1, 5200, 5200, 1, 5) });
        var recs = new List<CMap>
        {
            Preamble("cairn-recorder", "0.5.1", 2, false),
            new() { { 0, 11 }, { 1, 1 }, { 2, NetIdText } },
            Boundary(2, 0, true, 0, "", p, State(80, 99)),
            Boundary(3, 1, true, 1, "CombatRoom", p, State(80, 99)),
            Boundary(4, 4, true, 1, "CombatRoom", p, State(80, 99), data: "ENCOUNTER.TEST_WEAK"),
            Boundary(5, 6, false, 1, "CombatRoom", p),
            play,
            end,
            choice,
            Boundary(9, 2, false, 1, "CombatRoom", p, State(80, 116)),
        };
        return Container(Header("cairn-recorder", "0.5.0", 2, 2, 1, 1, custom: false), recs);
    }

    /// <summary>
    /// The game's build (E20), single player: preamble key 36 and header key 122 say the run was recorded on the
    /// native Linux build of v0.114.0, whose main_assembly_hash (-18123171) differs from the Windows build's
    /// (-1918903744). Keys 2 and 101 are the same on both builds.
    /// </summary>
    static byte[] CairnLinuxBuild()
    {
        long[] p = { P1 };
        var build = new CMap { { 1, "Linux" }, { 2, -18123171 } };
        var preamble = Preamble("cairn-recorder", "0.5.8", 1, false);
        preamble.Add(36, build);
        var recs = new List<CMap>
        {
            preamble,
            new() { { 0, 11 }, { 1, 1 }, { 2, NetIdText } },
            Boundary(2, 0, true, 0, "", p, State(80, 99)),
            Boundary(3, 1, true, 1, "EventRoom", p, State(80, 99)),
            Boundary(4, 2, false, 1, "EventRoom", p, State(80, 99)),
        };
        var header = Header("cairn-recorder", "0.5.8", 1, 2, 1, 1, custom: false);
        header.Add(122, build);
        return Container(header, recs);
    }
}
