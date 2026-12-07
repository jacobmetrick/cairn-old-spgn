using MegaCrit.Sts2.Core.Multiplayer.Messages.Game.Sync;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Runs;
using Spgn;
using SpgnWriter;
using Xunit;

/// <summary>
/// The co-op extensions of this recorder: kind 13 (NetMessage), owner keys on RewardClaim (9), ShopBuy (8) and
/// RestOption (5), per-player state anchors (boundary key 12), game action IDs (Action key 6, aux keys 8-10) and
/// the <c>action_resumed</c> aux record.
/// </summary>
public class CoopTests
{
    private const ulong Me = 76561190000000001;
    private const ulong Mate = 76561190000000002;

    private static SpgnTape Build(params CMap[] records) => SpgnTape.Parse(TapeBuilder.Build(
        TapeBuilder.Header(new PreambleInfo { Seed = "COOP", Multiplayer = true }, new FinalizeInfo()),
        records.Select(r => CborEncoder.Encode(r)).ToList()));

    private static byte[] GameBytes(IPacketSerializable value)
    {
        var writer = new PacketWriter();
        value.Serialize(writer);
        return writer.Buffer.AsSpan(0, writer.BytePosition).ToArray();
    }

    [Fact]
    public void NetMessageRoundTripsAndTheGameDecodesItsPayload()
    {
        var sent = new RewardSelectedMessage { location = new RunLocation(1, null, 2), setId = 3, rewardIndex = 2 };
        var tape = Build(
            TapeRecords.NetMessage(1, Mate, nameof(RewardSelectedMessage), GameBytes(sent), 42, deferred: false),
            TapeRecords.NetMessage(2, Mate, nameof(RewardSetSkippedMessage), new byte[] { 1 }, 43, deferred: true));
        Assert.True(tape.CrcValid);

        var message = Assert.IsType<NetMessageRecord>(tape.Records[0]);
        Assert.Equal(RecordKind.NetMessage, message.Kind);
        Assert.Equal(Mate, message.Sender);
        Assert.Equal("RewardSelectedMessage", message.TypeName);
        Assert.Equal(42, message.TypeId);
        Assert.False(message.Deferred);
        Assert.False(message.Raw.Has(6));

        var reader = new PacketReader();
        reader.Reset(message.Payload);
        var received = new RewardSelectedMessage();
        received.Deserialize(reader);
        Assert.Equal((3, 2, sent.location), (received.setId, received.rewardIndex, received.location));

        Assert.True(Assert.IsType<NetMessageRecord>(tape.Records[1]).Deferred);
    }

    [Fact]
    public void OwnerKeysRoundTrip()
    {
        var tape = Build(
            TapeRecords.RewardClaim(1, 1, RewardType.Gold, gold: 20, owner: Mate),
            TapeRecords.RewardClaim(2, 5, RewardType.Card, skipped: true, owner: Me),
            TapeRecords.ShopBuy(3, ShopEntryKind.Relic, 1, "RELIC.X", 150, null, null, Mate),
            TapeRecords.RestOption(4, "SMITH", new[] { 3 }, true, Mate));
        var gold = Assert.IsType<RewardClaimRecord>(tape.Records[0]);
        Assert.Equal((Mate, 20), (gold.Owner!.Value, gold.Gold!.Value));
        Assert.Equal(Me, Assert.IsType<RewardClaimRecord>(tape.Records[1]).Owner);
        var buy = Assert.IsType<ShopBuyRecord>(tape.Records[2]);
        Assert.Equal((Mate, "RELIC.X", 150), (buy.Owner!.Value, buy.Model, buy.Price!.Value));
        var rest = Assert.IsType<RestOptionRecord>(tape.Records[3]);
        Assert.Equal((Mate, "SMITH", true), (rest.Owner!.Value, rest.Option, rest.Success!.Value));
        Assert.Equal(new[] { 3 }, rest.DeckIndices);
    }

    [Fact]
    public void RecordsWithoutTheNewArgumentsKeepTheirOldKeys()
    {
        // The Spirebird key layout, unchanged when the extensions have no value.
        static long[] Keys(CMap map) => map.Select(kv => kv.Key).ToArray();
        Assert.Equal(new long[] { 0, 1, 2, 3, 7 }, Keys(TapeRecords.RewardClaim(1, 1, RewardType.Gold, gold: 5)));
        Assert.Equal(new long[] { 0, 1, 2, 3, 4, 5 }, Keys(TapeRecords.ShopBuy(1, ShopEntryKind.Relic, 0, "R", 9, null, null)));
        Assert.Equal(new long[] { 0, 1, 2, 3, 4 }, Keys(TapeRecords.RestOption(1, "SMITH", new[] { 1 }, true)));
        Assert.Equal(new long[] { 0, 1, 2, 3, 4, 5 }, Keys(TapeRecords.Action(1, 2, 1, new byte[] { 0 }, "NetX")));
        Assert.Equal(new long[] { 0, 1, 2, 3 }, Keys(TapeRecords.Aux(1, AuxRecord.HookAction, 1)));
        Assert.Equal(new long[] { 0, 1, 2, 5, 6, 7 }, Keys(TapeRecords.Boundary(1, BoundaryType.RoomExit, null, null, 1, 0, "EventRoom")));
        // Single-player runs pass no player states; an empty map writes no key 12 either.
        Assert.DoesNotContain(12L, Keys(TapeRecords.Boundary(1, BoundaryType.RoomExit, null, null, 1, 0, "EventRoom",
            playerStates: new Dictionary<ulong, CMap>())));
    }

    [Fact]
    public void BoundaryCarriesEveryPlayersStateAnchor()
    {
        var mine = TapeRecords.StateAnchor(60, 70, 99, 0xAAAA, new List<string> { "POTION.A" }, 2);
        var states = new Dictionary<ulong, CMap>
        {
            { Me, mine },
            { Mate, TapeRecords.StateAnchor(41, 80, 12, 0xBBBB, new List<string>(), 3, new List<string> { "RELIC.A", "RELIC.B", "RELIC.C" }) },
        };
        var tape = Build(TapeRecords.Boundary(1, BoundaryType.RunEnd, null, null, 10, 1, "CombatRoom", state: mine, playerStates: states));
        var b = Assert.IsType<BoundaryRecord>(tape.Records[0]);
        Assert.Equal(60, b.State!.Hp);
        Assert.Equal(2, b.PlayerStates!.Count);
        var me = b.PlayerStates[Me];
        Assert.Equal((60, 70, 99, 0xAAAAu), (me.Hp!.Value, me.MaxHp!.Value, me.Gold!.Value, me.DeckCrc!.Value));
        Assert.Equal(new[] { "POTION.A" }, me.Potions);
        var mate = b.PlayerStates[Mate];
        Assert.Equal((41, 80, 12, 0xBBBBu, 3), (mate.Hp!.Value, mate.MaxHp!.Value, mate.Gold!.Value, mate.DeckCrc!.Value, mate.RelicCount!.Value));
        Assert.Equal(new[] { "RELIC.A", "RELIC.B", "RELIC.C" }, mate.Relics);
    }

    [Fact]
    public void ActionIdsRoundTrip()
    {
        var tape = Build(
            TapeRecords.Action(1, 5, Mate, new byte[] { 1, 2 }, "NetPlayCardAction", 17u),
            TapeRecords.Aux(2, AuxRecord.HookAction, Me, gameActionId: 18u, hookId: 4u, actionType: "CardPlay"),
            TapeRecords.Aux(3, AuxRecord.ActionResumed, Mate, gameActionId: 17u));
        Assert.Equal(17, Assert.IsType<ActionRecord>(tape.Records[0]).GameActionId);
        var hook = Assert.IsType<AuxRecord>(tape.Records[1]);
        Assert.Equal((18L, 4L, "CardPlay"), (hook.GameActionId!.Value, hook.HookId!.Value, hook.ActionType));
        var resumed = Assert.IsType<AuxRecord>(tape.Records[2]);
        Assert.Equal((AuxRecord.ActionResumed, Mate, 17L), (resumed.AuxType, resumed.Owner, resumed.GameActionId!.Value));
    }

    [Fact]
    public void CancelledActionRoundTripsAsInformation()
    {
        // E18: a card play enqueued (ID 19) and cancelled at the combat's end.
        var tape = Build(
            TapeRecords.Action(1, 5, Me, new byte[] { 1, 2 }, "NetPlayCardAction", 18u),
            TapeRecords.Aux(2, AuxRecord.ActionCancelled, Me, data: "PlayCardAction", gameActionId: 19u, actionType: "CombatPlayPhaseOnly"));
        var cancelled = Assert.IsType<AuxRecord>(tape.Records[1]);
        Assert.Equal((AuxRecord.ActionCancelled, Me, 19L, "CombatPlayPhaseOnly", "PlayCardAction"),
            (cancelled.AuxType, cancelled.Owner, cancelled.GameActionId!.Value, cancelled.ActionType, cancelled.DataText));
        Assert.Equal(StepRole.Info, ReplayScript.Classify(cancelled));
        Assert.Equal(1, ReplayScript.Build(tape).DecisionCount);
    }

    [Fact]
    public void TeammateMessagesAndResumesAreNotDecisions()
    {
        // Neither adds a replay decision nor counts as a discarded decision before a save and resume.
        var rng = new Dictionary<int, long> { { 0, 1 } };
        var players = new Dictionary<ulong, IReadOnlyDictionary<int, long>> { { Me, rng } };
        var records = new[]
        {
            TapeRecords.Preamble(new PreambleInfo { Seed = "COOP" }),
            TapeRecords.Boundary(1, BoundaryType.RoomEnter, rng, players, 1, 0, "CombatRoom"),
            TapeRecords.NetMessage(2, Mate, "OptionIndexChosenMessage", new byte[] { 0 }, 50, deferred: true),
            TapeRecords.Aux(3, AuxRecord.ActionResumed, Me, gameActionId: 2u),
            TapeRecords.Session(1, 1, rng, players),
        };
        var tape = Build(records);
        Assert.Equal(StepRole.Info, ReplayScript.Classify(tape.Records[2]));
        Assert.Equal(StepRole.Info, ReplayScript.Classify(tape.Records[3]));
        Assert.Equal(0, ReplayScript.Build(tape).DecisionCount);
        var summary = JournalSummary.Of(JournalReader.Read(records.SelectMany(r => CborEncoder.Encode(r)).ToArray()));
        Assert.Equal(0, summary.DiscardedDecisions);
    }
}
