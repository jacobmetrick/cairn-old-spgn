using MegaCrit.Sts2.Core.Multiplayer.Messages.Game.Sync;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using Spgn;
using Xunit;
using Xunit.Abstractions;

/// <summary>
/// Checks co-op tapes this recorder wrote in the game, copied into <c>tapes/</c>. Tapes contain Steam64 IDs, so the
/// output names players only as host and teammate. Each test passes without checking anything when its tape is absent.
/// </summary>
public class RealCoopTapeTests
{
    private readonly ITestOutputHelper _out;

    public RealCoopTapeTests(ITestOutputHelper output) => _out = output;

    private static IEnumerable<(string Name, SpgnTape Tape)> OwnCoopTapes() =>
        TestTapes.All()
            .Select(p => (Path.GetFileName(p), SpgnTape.Load(p)))
            .Where(t => SpgnWriter.Recorder.IsOwnName(t.Item2.Header.Raw.List(6)?.FirstOrDefault() as string)
                        && t.Item2.Header.RunParams.PlayerCount > 1);

    /// <summary>
    /// The local player: the one whose entry in the per-player states (boundary key 12) equals the local anchor
    /// (key 9), at every boundary where exactly one entry does.
    /// </summary>
    private static ulong LocalPlayer(SpgnTape tape)
    {
        var found = new HashSet<ulong>();
        foreach (var b in tape.Records.OfType<BoundaryRecord>())
        {
            if (b.State == null || b.PlayerStates == null) continue;
            var same = b.PlayerStates.Where(p => SameState(p.Value, b.State)).Select(p => p.Key).ToList();
            if (same.Count == 1) found.Add(same[0]);
        }
        return Assert.Single(found);
    }

    private static bool SameState(StateAnchor a, StateAnchor b) =>
        a.Hp == b.Hp && a.MaxHp == b.MaxHp && a.Gold == b.Gold && a.DeckCrc == b.DeckCrc &&
        (a.Potions ?? Array.Empty<string>()).SequenceEqual(b.Potions ?? Array.Empty<string>()) && a.RelicCount == b.RelicCount;

    /// <summary>Deserializes a kind-13 payload with the installed game's own message type of that name.</summary>
    private static INetMessage Decode(NetMessageRecord record)
    {
        var type = typeof(PacketReader).Assembly.GetTypes().Single(t => t.Name == record.TypeName && typeof(INetMessage).IsAssignableFrom(t));
        var message = (INetMessage)Activator.CreateInstance(type)!;
        var reader = new PacketReader();
        reader.Reset(record.Payload);
        message.Deserialize(reader);
        Assert.InRange(reader.BitPosition, 0, record.Payload.Length * 8);
        return message;
    }

    /// <summary>
    /// What every co-op tape must hold: both players' state at each boundary that has a local anchor, an owner from
    /// the run on every reward claim, purchase and rest option, game action IDs on all actions, and teammate
    /// messages only from the teammate, each decodable by the game.
    /// </summary>
    [Fact]
    public void CoopTapesCarryBothPlayers()
    {
        foreach (var (name, tape) in OwnCoopTapes())
        {
            Assert.True(tape.CrcValid, name);
            Assert.True(tape.Header.Multiplayer, name);
            int players = tape.Header.RunParams.PlayerCount;
            ulong local = LocalPlayer(tape);

            var ids = new HashSet<ulong>();
            foreach (var b in tape.Records.OfType<BoundaryRecord>().Where(b => b.State != null))
            {
                Assert.NotNull(b.PlayerStates);
                Assert.Equal(players, b.PlayerStates!.Count);
                Assert.True(SameState(b.PlayerStates[local], b.State!), $"{name} record #{b.Index}: local anchor differs from key 12.");
                ids.UnionWith(b.PlayerStates.Keys);
            }
            Assert.Equal(players, ids.Count);

            foreach (var r in tape.Records)
            {
                ulong? owner = r switch
                {
                    RewardClaimRecord c => c.Owner ?? throw new Xunit.Sdk.XunitException($"{name} #{r.Index}: reward claim without owner"),
                    ShopBuyRecord s => s.Owner ?? throw new Xunit.Sdk.XunitException($"{name} #{r.Index}: shop buy without owner"),
                    RestOptionRecord o => o.Owner ?? throw new Xunit.Sdk.XunitException($"{name} #{r.Index}: rest option without owner"),
                    ActionRecord a => a.Owner,
                    ChoiceRecord c => c.Owner,
                    _ => null,
                };
                if (owner != null) Assert.Contains(owner.Value, ids);
            }
            Assert.All(tape.Records.OfType<ActionRecord>(), a => Assert.NotNull(a.GameActionId));

            var messages = tape.Records.OfType<NetMessageRecord>().ToList();
            Assert.All(messages, m => Assert.True(m.Sender != local && ids.Contains(m.Sender), $"{name} #{m.Index}: message sender"));
            Assert.All(messages, m => Decode(m));
            _out.WriteLine($"{name}: {players} players, {tape.Records.Count} records, {messages.Count} teammate messages; " +
                           $"claims host/teammate {tape.Records.OfType<RewardClaimRecord>().Count(c => c.Owner == local)}/" +
                           $"{tape.Records.OfType<RewardClaimRecord>().Count(c => c.Owner != local)}.");
        }
    }

    /// <summary>
    /// The first in-game co-op test (seed XR89EH8MLT1J, v0.114.0, 2026-11-27): host Ironclad with the recorder,
    /// teammate Silent without mods; save and quit on floor 9, abandoned on floor 11. The expected teammate messages
    /// come from Spire Codex's journal of the same run, an independent recorder, so this checks the payloads, not
    /// only that they decode.
    /// </summary>
#if STS2_0113_OR_LATER // MerchantEntryPurchasedMessage is new in v0.113; the tape is a v0.114 run.
    [Fact]
#else
    [Fact(Skip = "Not a bug: a v0.114 co-op tape, decoded with v0.111's game types; runs on v0.113 and later (sts2-envs TESTING.md, T0)")]
#endif
    public void FirstCoopRunMatchesSpireCodexJournal()
    {
#if STS2_0113_OR_LATER
        var match = OwnCoopTapes().Where(t => t.Tape.Header.Seed == "XR89EH8MLT1J").ToList();
        if (match.Count == 0)
        {
            _out.WriteLine("The XR89EH8MLT1J co-op tape is not in tapes/; nothing to check.");
            return;
        }
        var tape = match[0].Tape;
        ulong local = LocalPlayer(tape);

        Assert.Equal("v0.114.0", tape.Header.GameVersion);
        Assert.Equal(new[] { "CHARACTER.IRONCLAD", "CHARACTER.SILENT" }, tape.Header.RunParams.Characters);
        Assert.Equal((TapeResult.Abandoned, 11, 2, 1), (tape.Header.Result!.Value, tape.Header.ClaimedFloor!.Value, tape.Header.Sessions, tape.Header.Rollbacks));
        Assert.Equal(0, tape.Header.Faults);

        // Spire Codex peer_msg events, in order: (type, set or entry id, reward or option index).
        var expected = new (string Type, int A, int B)[]
        {
            ("OptionIndexChosenMessage", -1, 1),   // floor 1, Neow: event option 1
            ("RewardSelectedMessage", 0, 0), ("RewardSelectedMessage", 0, 1),                                   // floor 2
            ("RewardSelectedMessage", 1, 0), ("RewardSelectedMessage", 1, 1), ("RewardSelectedMessage", 1, 2), // floor 3
            ("MerchantEntryPurchasedMessage", 3, -1), ("MerchantEntryPurchasedMessage", 4, -1),                 // floor 4
            ("OptionIndexChosenMessage", -1, 1),   // floor 5, event
            ("OptionIndexChosenMessage", -1, 2),   // floor 6, event
            ("OptionIndexChosenMessage", -1, 0),   // floor 7, rest site option 0
            ("RewardSetSkippedMessage", 3, -1),    // floor 8
            ("TreasureChestOpenedMessage", -1, -1), ("TreasureChestOpenedMessage", -1, -1), // floor 9, before and after the resume
            ("RewardSelectedMessage", 1, 0), ("RewardSelectedMessage", 1, 1), ("RewardSelectedMessage", 1, 2), // floor 10
        };
        var actual = tape.Records.OfType<NetMessageRecord>().Select(m => Decode(m) switch
        {
            OptionIndexChosenMessage o => (m.TypeName, -1, (int)o.optionIndex),
            RewardSelectedMessage r => (m.TypeName, r.setId, r.rewardIndex),
            RewardSetSkippedMessage s => (m.TypeName, s.setId, -1),
            MerchantEntryPurchasedMessage p => (m.TypeName, (int)p.id, -1),
            _ => (m.TypeName, -1, -1),
        }).ToArray();
        Assert.Equal(expected, actual);
        Assert.All(tape.Records.OfType<NetMessageRecord>(), m => Assert.False(m.Deferred));

        // Teammate decisions as typed records, owned by the teammate.
        var mate = tape.Records.Where(r => r switch
        {
            RewardClaimRecord c => c.Owner != local,
            ShopBuyRecord s => s.Owner != local,
            RestOptionRecord o => o.Owner != local,
            _ => false,
        }).ToList();
        Assert.Equal(new[] { "CARD.BLADE_DANCE", "CARD.LEADING_STRIKE", "CARD.BLUR" },
            mate.OfType<RewardClaimRecord>().Where(c => c.Type == RewardType.Card && !c.Skipped).Select(c => c.Model));
        Assert.Equal(new[] { RewardType.Gold, RewardType.Card },
            mate.OfType<RewardClaimRecord>().Where(c => c.Skipped).Select(c => c.Type));
        Assert.Equal(new[] { (3, "CARD.PIERCING_WAIL", 25), (4, "CARD.NOXIOUS_FUMES", 75) },
            mate.OfType<ShopBuyRecord>().Select(s => (s.Slot, s.Model!, s.Price!.Value)));
        var rest = Assert.Single(mate.OfType<RestOptionRecord>());
        Assert.Equal(("HEAL", true), (rest.Option, rest.Success!.Value));

        // The host's own records stay the host's.
        var hostRest = Assert.Single(tape.Records.OfType<RestOptionRecord>(), o => o.Owner == local);
        Assert.Equal("SMITH", hostRest.Option);
        Assert.Equal(new[] { "CARD.DEMONIC_SHIELD", "CARD.ARMAMENTS" },
            tape.Records.OfType<ShopBuyRecord>().Where(s => s.Owner == local).Select(s => s.Model));

        // The teammate's gold follows the purchases: 128 on entering the shop, 28 on leaving it.
        var shop = tape.Records.OfType<BoundaryRecord>().Where(b => b.TotalFloor == 4 && b.PlayerStates != null).ToList();
        ulong teammate = shop[0].PlayerStates!.Keys.Single(k => k != local);
        Assert.Equal((128, 28), (shop.First().PlayerStates![teammate].Gold!.Value, shop.Last().PlayerStates![teammate].Gold!.Value));
#endif
    }
}
